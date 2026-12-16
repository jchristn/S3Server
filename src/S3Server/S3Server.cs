namespace S3ServerLibrary
{
    using S3ServerLibrary.Callbacks;
    using S3ServerLibrary.S3Objects;
    using System;
    using System.Collections.Specialized;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Globalization;
    using System.Net.NetworkInformation;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using AWSSignatureGenerator;
    using WatsonWebserver;
    using WatsonWebserver.Core;

    /// <summary>
    /// S3 server.  
    /// Bucket names must not be in the hostname; they must be in the URL path. 
    /// </summary>
    public class S3Server : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Determine if the server is listening.
        /// </summary>
        public bool IsListening
        {
            get
            {
                return _Webserver.IsListening;
            }
        }

        /// <summary>
        /// Settings.
        /// </summary>
        public S3ServerSettings Settings
        {
            get
            {
                return _Settings;
            }
            set
            {
                if (value == null) _Settings = new S3ServerSettings();
                else _Settings = value;
            }
        }

        /// <summary>
        /// Callback methods for requests received for service operations.
        /// </summary>
        public ServiceCallbacks Service = new ServiceCallbacks();

        /// <summary>
        /// Callback methods for requests received for bucket operations.
        /// </summary>
        public BucketCallbacks Bucket = new BucketCallbacks();

        /// <summary>
        /// Callback methods for requests received for object operations.
        /// </summary>
        public ObjectCallbacks Object = new ObjectCallbacks();

        /// <summary>
        /// Access the underlying webserver.
        /// </summary>
        public WebserverBase Webserver
        {
            get
            {
                return _Webserver;
            }
        }

        #endregion

        #region Private-Members

        private static readonly HashSet<string> _RequestOnlyDefaultHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Host",
            "Accept",
            "Accept-Language",
            "Accept-Charset",
            "Cache-Control"
        };

        // The x-amz-content-sha256 values Amazon S3 accepts besides a SHA-256 of the body.
        private static readonly HashSet<string> _PayloadHashLiterals = new HashSet<string>(StringComparer.Ordinal)
        {
            "UNSIGNED-PAYLOAD",
            "STREAMING-UNSIGNED-PAYLOAD-TRAILER",
            "STREAMING-AWS4-HMAC-SHA256-PAYLOAD",
            "STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER",
            "STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD",
            "STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD-TRAILER"
        };

        private const string _InvalidPayloadHashMessage =
            "x-amz-content-sha256 must be UNSIGNED-PAYLOAD, STREAMING-UNSIGNED-PAYLOAD-TRAILER, STREAMING-AWS4-HMAC-SHA256-PAYLOAD, "
            + "STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER, STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD, "
            + "STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD-TRAILER or a valid sha256 value.";

        private const string _NoPartsMessage = "You must specify at least one part";

        private Dictionary<string, string> _CorsHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private string _Header = "[S3Server] ";
        private bool _Disposed = false;

        private WebserverBase _Webserver = null;
        private S3ServerSettings _Settings = new S3ServerSettings();
        private S3ServerTelemetry _Telemetry = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="settings">Settings.</param>
        public S3Server(S3ServerSettings settings)
        {
            if (settings == null) settings = new S3ServerSettings();
            if (settings.Webserver == null) throw new ArgumentNullException(nameof(settings.Webserver));

            _Settings = settings;
            _Telemetry = new S3ServerTelemetry(_Settings.Telemetry, () => _Settings, () => _Webserver != null && _Webserver.IsListening);

            if (_Settings.Webserver.Headers != null && _Settings.Webserver.Headers.DefaultHeaders != null)
            {
                Dictionary<string, string> updatedHeaders = new Dictionary<string, string>(StringComparer.InvariantCultureIgnoreCase);

                foreach (KeyValuePair<string, string> header in _Settings.Webserver.Headers.DefaultHeaders)
                {
                    string key = header.Key;
                    if (String.IsNullOrEmpty(key)) continue;

                    if (_Settings.PreserveWebserverDefaultHeaders)
                    {
                        if (key.ToLower().Equals("accept-charset")) updatedHeaders.Add("Accept-Charset", "utf8");
                        else updatedHeaders.Add(header.Key, header.Value);
                        continue;
                    }

                    // Amazon S3 only sends CORS headers for cross-origin requests; keep them for EmitCorsHeaders.
                    if (key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase))
                    {
                        _CorsHeaders[key] = header.Value;
                        continue;
                    }

                    if (IsNonS3DefaultHeader(key)) continue;

                    updatedHeaders.Add(header.Key, header.Value);
                }

                _Settings.Webserver.Headers.DefaultHeaders = updatedHeaders;
            }

            _Webserver = new Webserver(_Settings.Webserver, RequestHandler);
            if (_Webserver.Events != null) _Webserver.Events.ExceptionEncountered += WebserverExceptionEncountered;

            // The webserver adds a Host default header during construction, so filter again afterward.
            if (!_Settings.PreserveWebserverDefaultHeaders)
            {
                RemoveNonS3DefaultHeaders(_Settings.Webserver);
                RemoveNonS3DefaultHeaders(_Webserver.Settings);
            }
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Tear down the client and dispose of background workers.
        /// Do not use the object after disposal.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>
        /// Start accepting new connections.
        /// </summary>
        /// <exception cref="InvalidOperationException">Thrown if EnableSignatures is true but Service.GetSecretKey is not set.</exception>
        public void Start()
        {
            if (_Settings.EnableSignatures && Service.GetSecretKey == null)
                throw new InvalidOperationException(
                    "EnableSignatures is true but Service.GetSecretKey callback is not set. "
                    + "Requests would bypass signature validation. "
                    + "Please set Service.GetSecretKey before starting the server.");

            _Webserver.Start();
            _Telemetry.RecordLifecycle(S3ServerTelemetryNames.LifecycleStart);
        }

        /// <summary>
        /// Stop accepting new connections.
        /// </summary>
        public void Stop()
        {
            _Webserver.Stop();
            _Telemetry.RecordLifecycle(S3ServerTelemetryNames.LifecycleStop);
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Dispose of the server.
        /// </summary>
        /// <param name="disposing">Disposing.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (_Disposed)
            {
                return;
            }

            if (disposing)
            {
                _Settings.Logger?.Invoke(_Header + "dispose requested");

                if (_Webserver != null) _Webserver.Dispose();

                if (_Telemetry != null)
                {
                    _Telemetry.RecordLifecycle(S3ServerTelemetryNames.LifecycleDispose);
                    _Telemetry.Dispose();
                }
            }

            _Webserver = null;
            _Disposed = true;
        }

        private async Task RequestHandler(HttpContextBase ctx)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));

            bool success = false;
            bool exists = false;
            S3Object s3obj = null;
            ObjectMetadata md = null;
            AccessControlPolicy acp = null;
            LegalHold legalHold = null;
            Retention retention = null;
            Tagging tagging = null;
            ListAllMyBucketsResult buckets = null;
            ListBucketResult listBucketResult = null;
            ListVersionsResult listVersionResult = null;
            LocationConstraint location = null;
            BucketLoggingStatus bucketLogging = null;
            VersioningConfiguration versionConfig = null;
            WebsiteConfiguration wc = null;
            OwnershipControls ownership = null;
            DeleteMultiple delMultiple = null;
            DeleteResult delResult = null;
            Error error = null;
            InitiateMultipartUploadResult initiateMultipart = null;
            ListMultipartUploadsResult listMultipartUploads = null;
            ListPartsResult listParts = null;
            CompleteMultipartUpload completeMultipartRequest = null;
            CompleteMultipartUploadResult completeMultipartResult = null;
            SelectObjectContentRequest selectRequest = null;
            RestoreRequest restoreRequest = null;
            RestoreObjectResult restoreResult = null;

            S3Context s3ctx = null;
            RequestTelemetry rt = _Telemetry?.BeginRequest();
            RequestTelemetry.Current = rt;

            try
            {
                using (TelemetryStage parseStage = rt?.StartStage(S3ServerTelemetryNames.StageParse))
                {
                    try
                    {
                        if (_Settings.ApplyPresignedQueryHeaders)
                            PresignedQueryHeaders.Apply(ctx.Request?.Query?.Querystring, ctx.Request?.Headers);

                        s3ctx = new S3Context(ctx, Service.FindMatchingBaseDomain, null, (_Settings.Logging.S3Requests ? _Settings.Logger : null));
                    }
                    catch (Exception e) when (TelemetryStage.Fail(parseStage, e))
                    {
                        throw;
                    }
                }

                rt?.Describe(s3ctx);

                s3ctx.Response.UnreadBodyDrainMaxBytes = _Settings.OperationLimits.UnreadBodyDrainMaxBytes;
                s3ctx.Response.UnreadBodyDrainTimeoutMs = _Settings.OperationLimits.UnreadBodyDrainTimeoutMs;

                using (s3ctx)
                {
                    s3ctx.Response.Headers.Add(Constants.HeaderRequestId, s3ctx.Request.RequestId);
                    s3ctx.Response.Headers.Add(Constants.HeaderTraceId, s3ctx.Request.TraceId);
                    if (!IsKeepAliveEnabled()) s3ctx.Response.Headers.Add(Constants.HeaderConnection, "close");

                    if (_Settings.EmitCorsHeaders && s3ctx.Request.HeaderExists("origin"))
                    {
                        foreach (KeyValuePair<string, string> cors in _CorsHeaders)
                        {
                            if (s3ctx.Response.Headers.Get(cors.Key) == null) s3ctx.Response.Headers.Add(cors.Key, cors.Value);
                        }
                    }

                    if (_Settings.Logging.HttpRequests && _Settings.Logger != null)
                        _Settings.Logger(_Header + "HTTP request: " + Environment.NewLine + SerializationHelper.SerializeJson(s3ctx.Http, true));

                    if (_Settings.Logging.S3Requests && _Settings.Logger != null)
                        _Settings.Logger(_Header + "S3 request: " + Environment.NewLine + SerializationHelper.SerializeJson(s3ctx.Request, true));

                    if (s3ctx.Request.ValidationError != null)
                    {
                        _Settings.Logger?.Invoke(_Header + "request failed validation: " + s3ctx.Request.ValidationError.Error?.Message);
                        rt?.MarkException(s3ctx.Request.ValidationError, S3ServerTelemetryNames.StageParse);
                        throw s3ctx.Request.ValidationError;
                    }

                    if (_Settings.RejectChunkedTransferEncoding && IsPlainChunkedUpload(s3ctx.Request))
                    {
                        // Amazon S3 does not accept a body framed only by HTTP chunking.  The body is left unread, so the
                        // webserver closes the connection after the response.
                        _Settings.Logger?.Invoke(_Header + "Transfer-Encoding: chunked upload without aws-chunked refused");
                        Error notImplemented = new Error(ErrorCode.NotImplemented);
                        notImplemented.Message = "A header you provided implies functionality that is not implemented";
                        notImplemented.Header = "Transfer-Encoding";
                        S3Exception refused = new S3Exception(notImplemented);
                        rt?.MarkException(refused, S3ServerTelemetryNames.StageParse);
                        throw refused;
                    }

                    if (!_Settings.RouteSuffixRangesToReadRange)
                        s3ctx.Request.RouteSuffixRangeAsObjectRead();

                    if (s3ctx.Request.RequestType == S3RequestType.ObjectPost)
                    {
                        // A form upload's credentials and key are in the form, so the fields are read before anything
                        // that needs them.  The file part is left in the body for the callback to stream.
                        await s3ctx.Request.ParsePostFormAsync(
                            _Settings.OperationLimits.MaxPostFormFieldsSize,
                            _Settings.OperationLimits.MaxPutObjectSize,
                            CancellationToken.None).ConfigureAwait(false);

                        if (!_Settings.EnableSignatures && !String.IsNullOrEmpty(s3ctx.Request.PostFields["policy"]))
                            s3ctx.Request.PostPolicy = PostPolicy.Parse(s3ctx.Request.PostFields["policy"]);
                    }

                    if (_Settings.ValidateSignaturesBeforePreRequestHandler)
                        await ValidateSignatureInstrumentedAsync(s3ctx, rt).ConfigureAwait(false);

                    if (_Settings.PreRequestHandler != null)
                    {
                        success = await InvokeHookAsync(rt, S3ServerTelemetryNames.StagePreRequestHandler, _Settings.PreRequestHandler, s3ctx).ConfigureAwait(false);
                        if (success)
                        {
                            if (rt != null) rt.Handler = S3ServerTelemetryNames.HandlerPreRequest;
                            await s3ctx.Response.Send().ConfigureAwait(false);
                            return;
                        }
                    }

                    if (!_Settings.ValidateSignaturesBeforePreRequestHandler)
                        await ValidateSignatureInstrumentedAsync(s3ctx, rt).ConfigureAwait(false);

                    if (_Settings.AuthenticatedRequestHandler != null)
                    {
                        success = await InvokeHookAsync(rt, S3ServerTelemetryNames.StageAuthenticatedRequestHandler, _Settings.AuthenticatedRequestHandler, s3ctx).ConfigureAwait(false);
                        if (success)
                        {
                            if (rt != null) rt.Handler = S3ServerTelemetryNames.HandlerAuthenticatedRequest;
                            await s3ctx.Response.Send().ConfigureAwait(false);
                            return;
                        }
                    }

                    switch (s3ctx.Request.RequestType)
                    {
                        #region Service

                        case S3RequestType.ServiceExists:
                            if (Service.ServiceExists != null)
                            {
                                string region = await InvokeCallbackAsync(s3ctx, "Service.ServiceExists", () => Service.ServiceExists(s3ctx)).ConfigureAwait(false);
                                if (!String.IsNullOrEmpty(region)) s3ctx.Response.Headers.Add(Constants.HeaderBucketRegion, region);

                                s3ctx.Response.StatusCode = 200;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ListBuckets:
                            if (Service.ListBuckets != null)
                            {
                                buckets = await InvokeCallbackAsync(s3ctx, "Service.ListBuckets", () => Service.ListBuckets(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(buckets)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        #endregion

                        #region Bucket

                        case S3RequestType.BucketDelete:
                            if (Bucket.Delete != null)
                            {
                                await InvokeCallbackAsync(s3ctx, "Bucket.Delete", () => Bucket.Delete(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 204;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketDeleteAcl:
                            if (Bucket.DeleteAcl != null)
                            {
                                await InvokeCallbackAsync(s3ctx, "Bucket.DeleteAcl", () => Bucket.DeleteAcl(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 204;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketDeleteTags:
                            if (Bucket.DeleteTagging != null)
                            {
                                await InvokeCallbackAsync(s3ctx, "Bucket.DeleteTagging", () => Bucket.DeleteTagging(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 204;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketDeleteWebsite:
                            if (Bucket.DeleteWebsite != null)
                            {
                                await InvokeCallbackAsync(s3ctx, "Bucket.DeleteWebsite", () => Bucket.DeleteWebsite(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 204;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketExists:
                            if (Bucket.Exists != null)
                            {
                                exists = await InvokeCallbackAsync(s3ctx, "Bucket.Exists", () => Bucket.Exists(s3ctx)).ConfigureAwait(false);
                                if (exists)
                                {
                                    s3ctx.Response.StatusCode = 200;
                                    s3ctx.Response.ContentType = Constants.ContentTypeText;
                                    await s3ctx.Response.Send().ConfigureAwait(false);
                                }
                                else
                                {
                                    error = new Error(ErrorCode.NoSuchBucket);
                                    await s3ctx.Response.Send(error).ConfigureAwait(false);
                                }
                                return;
                            }
                            break;

                        case S3RequestType.BucketRead:
                            if (Bucket.Read != null)
                            {
                                listBucketResult = await InvokeCallbackAsync(s3ctx, "Bucket.Read", () => Bucket.Read(s3ctx)).ConfigureAwait(false);
                                if (listBucketResult == null) throw new S3Exception(new Error(ErrorCode.NoSuchBucket));

                                if (!String.IsNullOrEmpty(listBucketResult.BucketRegion))
                                    s3ctx.Response.Headers.Add("x-amz-bucket-region", listBucketResult.BucketRegion);

                                int listType = String.Equals(s3ctx.Request.RetrieveQueryValue("list-type"), "2", StringComparison.Ordinal) ? 2 : 1;
                                bool suppressOwner = listType == 2 && !s3ctx.Request.FetchOwner;
                                bool encodeList = s3ctx.Request.EncodingType == "url" && String.IsNullOrEmpty(listBucketResult.EncodingType);
                                string priorEncoding = listBucketResult.EncodingType;
                                string listXml;

                                try
                                {
                                    if (encodeList) listBucketResult.EncodingType = "url";
                                    listXml = ResponseSerializationContext.Run(listType, suppressOwner, false, () => SerializationHelper.SerializeXml(listBucketResult, false, encodeList));
                                }
                                finally
                                {
                                    listBucketResult.EncodingType = priorEncoding;
                                }

                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(listXml).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketReadAcl:
                            if (Bucket.ReadAcl != null)
                            {
                                acp = await InvokeCallbackAsync(s3ctx, "Bucket.ReadAcl", () => Bucket.ReadAcl(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(acp)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketReadLocation:
                            if (Bucket.ReadLocation != null)
                            {
                                location = await InvokeCallbackAsync(s3ctx, "Bucket.ReadLocation", () => Bucket.ReadLocation(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(location)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketReadLogging:
                            if (Bucket.ReadLogging != null)
                            {
                                bucketLogging = await InvokeCallbackAsync(s3ctx, "Bucket.ReadLogging", () => Bucket.ReadLogging(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(bucketLogging)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketReadMultipartUploads:
                            if (Bucket.ReadMultipartUploads != null)
                            {
                                listMultipartUploads = await InvokeCallbackAsync(s3ctx, "Bucket.ReadMultipartUploads", () => Bucket.ReadMultipartUploads(s3ctx)).ConfigureAwait(false);
                                if (listMultipartUploads == null) throw new S3Exception(new Error(ErrorCode.NoSuchBucket));

                                bool encodeUploads = s3ctx.Request.EncodingType == "url" && String.IsNullOrEmpty(listMultipartUploads.EncodingType);
                                string priorUploadsEncoding = listMultipartUploads.EncodingType;
                                string uploadsXml;

                                try
                                {
                                    if (encodeUploads) listMultipartUploads.EncodingType = "url";
                                    uploadsXml = SerializationHelper.SerializeXml(listMultipartUploads, false, encodeUploads);
                                }
                                finally
                                {
                                    listMultipartUploads.EncodingType = priorUploadsEncoding;
                                }

                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(uploadsXml).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketReadTags:
                            if (Bucket.ReadTagging != null)
                            {
                                tagging = await InvokeCallbackAsync(s3ctx, "Bucket.ReadTagging", () => Bucket.ReadTagging(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(tagging)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketReadVersioning:
                            if (Bucket.ReadVersioning != null)
                            {
                                versionConfig = await InvokeCallbackAsync(s3ctx, "Bucket.ReadVersioning", () => Bucket.ReadVersioning(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(versionConfig)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketReadVersions:
                            if (Bucket.ReadVersions != null)
                            {
                                listVersionResult = await InvokeCallbackAsync(s3ctx, "Bucket.ReadVersions", () => Bucket.ReadVersions(s3ctx)).ConfigureAwait(false);
                                if (listVersionResult == null) throw new S3Exception(new Error(ErrorCode.NoSuchBucket));

                                bool encodeVersions = s3ctx.Request.EncodingType == "url" && String.IsNullOrEmpty(listVersionResult.EncodingType);
                                string priorVersionsEncoding = listVersionResult.EncodingType;
                                string versionsXml;

                                try
                                {
                                    if (encodeVersions) listVersionResult.EncodingType = "url";
                                    versionsXml = SerializationHelper.SerializeXml(listVersionResult, false, encodeVersions);
                                }
                                finally
                                {
                                    listVersionResult.EncodingType = priorVersionsEncoding;
                                }

                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(versionsXml).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketReadOwnershipControls:
                            if (Bucket.ReadOwnershipControls != null)
                            {
                                ownership = await InvokeCallbackAsync(s3ctx, "Bucket.ReadOwnershipControls", () => Bucket.ReadOwnershipControls(s3ctx)).ConfigureAwait(false);
                                if (ownership == null) throw new S3Exception(new Error(ErrorCode.OwnershipControlsNotFoundError));
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(ownership)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketWriteOwnershipControls:
                            if (Bucket.WriteOwnershipControls != null)
                            {
                                string ownershipBody = s3ctx.Request.DataAsString;
                                if (String.IsNullOrWhiteSpace(ownershipBody))
                                    throw new S3Exception(new Error(ErrorCode.MissingRequestBodyError));

                                try
                                {
                                    ownership = SerializationHelper.DeserializeXml<OwnershipControls>(ownershipBody);
                                }
                                catch (InvalidOperationException ioe)
                                {
                                    _Settings.Logger?.Invoke(_Header + "XML exception: " + Environment.NewLine + ioe.ToString());
                                    await s3ctx.Response.Send(S3Objects.ErrorCode.MalformedXML).ConfigureAwait(false);
                                    return;
                                }

                                if (ownership == null || ownership.Rules.Count != 1)
                                {
                                    await s3ctx.Response.Send(S3Objects.ErrorCode.MalformedXML).ConfigureAwait(false);
                                    return;
                                }

                                await InvokeCallbackAsync(s3ctx, "Bucket.WriteOwnershipControls", () => Bucket.WriteOwnershipControls(s3ctx, ownership)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketDeleteOwnershipControls:
                            if (Bucket.DeleteOwnershipControls != null)
                            {
                                await InvokeCallbackAsync(s3ctx, "Bucket.DeleteOwnershipControls", () => Bucket.DeleteOwnershipControls(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 204;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketReadLifecycle:
                            if (Bucket.ReadLifecycle != null)
                            {
                                LifecycleConfiguration lifecycle = await InvokeCallbackAsync(s3ctx, "Bucket.ReadLifecycle", () => Bucket.ReadLifecycle(s3ctx)).ConfigureAwait(false);
                                if (lifecycle == null) throw new S3Exception(new Error(ErrorCode.NoSuchLifecycleConfiguration));
                                if (!String.IsNullOrEmpty(lifecycle.TransitionDefaultMinimumObjectSize))
                                    s3ctx.Response.Headers.Add(Constants.HeaderTransitionDefaultMinimumObjectSize, lifecycle.TransitionDefaultMinimumObjectSize);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(lifecycle)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketWriteLifecycle:
                            if (Bucket.WriteLifecycle != null)
                            {
                                LifecycleConfiguration lifecycle = ReadLifecycleConfiguration(s3ctx);
                                await InvokeCallbackAsync(s3ctx, "Bucket.WriteLifecycle", () => Bucket.WriteLifecycle(s3ctx, lifecycle)).ConfigureAwait(false);
                                s3ctx.Response.Headers.Add(
                                    Constants.HeaderTransitionDefaultMinimumObjectSize,
                                    lifecycle.TransitionDefaultMinimumObjectSize ?? LifecycleConfiguration.DefaultTransitionMinimumObjectSize);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketDeleteLifecycle:
                            if (Bucket.DeleteLifecycle != null)
                            {
                                await InvokeCallbackAsync(s3ctx, "Bucket.DeleteLifecycle", () => Bucket.DeleteLifecycle(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 204;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketReadWebsite:
                            if (Bucket.ReadWebsite != null)
                            {
                                wc = await InvokeCallbackAsync(s3ctx, "Bucket.ReadWebsite", () => Bucket.ReadWebsite(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(wc)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketWrite:
                            if (Bucket.Write != null)
                            {
                                await InvokeCallbackAsync(s3ctx, "Bucket.Write", () => Bucket.Write(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketWriteAcl:
                            if (Bucket.WriteAcl != null)
                            {
                                acp = ReadAccessControlPolicy(s3ctx);
                                await InvokeCallbackAsync(s3ctx, "Bucket.WriteAcl", () => Bucket.WriteAcl(s3ctx, acp)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketWriteLogging:
                            if (Bucket.WriteLogging != null)
                            {
                                try
                                {
                                    bucketLogging = SerializationHelper.DeserializeXml<BucketLoggingStatus>(RequireXmlBody(s3ctx));
                                }
                                catch (InvalidOperationException ioe)
                                {
                                    ioe.Data.Add("Context", s3ctx);
                                    ioe.Data.Add("RequestBody", s3ctx.Request.DataAsString);
                                    _Settings.Logger?.Invoke(_Header + "XML exception: " + Environment.NewLine + ioe.ToString());
                                    await s3ctx.Response.Send(S3Objects.ErrorCode.MalformedXML).ConfigureAwait(false);
                                    return;
                                }

                                await InvokeCallbackAsync(s3ctx, "Bucket.WriteLogging", () => Bucket.WriteLogging(s3ctx, bucketLogging)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketWriteTags:
                            if (Bucket.WriteTagging != null)
                            {
                                try
                                {
                                    tagging = SerializationHelper.DeserializeXml<Tagging>(RequireXmlBody(s3ctx));
                                }
                                catch (InvalidOperationException ioe)
                                {
                                    ioe.Data.Add("Context", s3ctx);
                                    ioe.Data.Add("RequestBody", s3ctx.Request.DataAsString);
                                    _Settings.Logger?.Invoke(_Header + "XML exception: " + Environment.NewLine + ioe.ToString());
                                    await s3ctx.Response.Send(S3Objects.ErrorCode.MalformedXML).ConfigureAwait(false);
                                    return;
                                }

                                await InvokeCallbackAsync(s3ctx, "Bucket.WriteTagging", () => Bucket.WriteTagging(s3ctx, tagging)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketWriteVersioning:
                            if (Bucket.WriteVersioning != null)
                            {
                                try
                                {
                                    // Amazon S3 answers a well-formed configuration with no Status with
                                    // IllegalVersioningConfigurationException, and a Status or MfaDelete value other than
                                    // Enabled or Suspended (Enabled or Disabled for MfaDelete) with MalformedXML.
                                    if (!HasVersioningStatus(s3ctx.Request.DataAsString))
                                    {
                                        Error noStatus = new Error(ErrorCode.IllegalVersioningConfigurationException);
                                        noStatus.Message = "The Versioning element must be specified";
                                        throw new S3Exception(noStatus);
                                    }

                                    versionConfig = SerializationHelper.DeserializeXml<VersioningConfiguration>(RequireXmlBody(s3ctx));
                                }
                                catch (InvalidOperationException ioe)
                                {
                                    ioe.Data.Add("Context", s3ctx);
                                    ioe.Data.Add("RequestBody", s3ctx.Request.DataAsString);
                                    _Settings.Logger?.Invoke(_Header + "XML exception: " + Environment.NewLine + ioe.ToString());
                                    await s3ctx.Response.Send(S3Objects.ErrorCode.MalformedXML).ConfigureAwait(false);
                                    return;
                                }

                                await InvokeCallbackAsync(s3ctx, "Bucket.WriteVersioning", () => Bucket.WriteVersioning(s3ctx, versionConfig)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.BucketWriteWebsite:
                            if (Bucket.WriteWebsite != null)
                            {
                                try
                                {
                                    wc = SerializationHelper.DeserializeXml<WebsiteConfiguration>(RequireXmlBody(s3ctx));
                                }
                                catch (InvalidOperationException ioe)
                                {
                                    ioe.Data.Add("Context", s3ctx);
                                    ioe.Data.Add("RequestBody", s3ctx.Request.DataAsString);
                                    _Settings.Logger?.Invoke(_Header + "XML exception: " + Environment.NewLine + ioe.ToString());
                                    await s3ctx.Response.Send(S3Objects.ErrorCode.MalformedXML).ConfigureAwait(false);
                                    return;
                                }

                                await InvokeCallbackAsync(s3ctx, "Bucket.WriteWebsite", () => Bucket.WriteWebsite(s3ctx, wc)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        #endregion

                        #region Object

                        case S3RequestType.ObjectAbortMultipartUpload:
                            if (Object.AbortMultipartUpload != null)
                            {
                                await InvokeCallbackAsync(s3ctx, "Object.AbortMultipartUpload", () => Object.AbortMultipartUpload(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 204;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectCompleteMultipartUpload:
                            if (Object.CompleteMultipartUpload != null)
                            {
                                try
                                {
                                    completeMultipartRequest = SerializationHelper.DeserializeXml<CompleteMultipartUpload>(RequireXmlBody(s3ctx, _NoPartsMessage));
                                }
                                catch (InvalidOperationException ioe)
                                {
                                    ioe.Data.Add("Context", s3ctx);
                                    ioe.Data.Add("RequestBody", s3ctx.Request.DataAsString);
                                    _Settings.Logger?.Invoke(_Header + "XML exception: " + Environment.NewLine + ioe.ToString());
                                    await s3ctx.Response.Send(S3Objects.ErrorCode.MalformedXML).ConfigureAwait(false);
                                    return;
                                }

                                completeMultipartResult = await InvokeCallbackAsync(s3ctx, "Object.CompleteMultipartUpload", () => Object.CompleteMultipartUpload(s3ctx, completeMultipartRequest)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(completeMultipartResult)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectCreateMultipartUpload:
                            if (Object.CreateMultipartUpload != null)
                            {
                                initiateMultipart = await InvokeCallbackAsync(s3ctx, "Object.CreateMultipartUpload", () => Object.CreateMultipartUpload(s3ctx)).ConfigureAwait(false);
                                if (initiateMultipart != null && !String.IsNullOrEmpty(initiateMultipart.ChecksumAlgorithm))
                                    s3ctx.Response.Headers.Add(Constants.HeaderChecksumAlgorithm, initiateMultipart.ChecksumAlgorithm);
                                if (initiateMultipart != null && !String.IsNullOrEmpty(initiateMultipart.ChecksumType))
                                    s3ctx.Response.Headers.Add(Constants.HeaderChecksumType, initiateMultipart.ChecksumType);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(initiateMultipart)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectDelete:
                            if (Object.Delete != null)
                            {
                                await InvokeCallbackAsync(s3ctx, "Object.Delete", () => Object.Delete(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 204;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectDeleteAcl:
                            if (Object.DeleteAcl != null)
                            {
                                await InvokeCallbackAsync(s3ctx, "Object.DeleteAcl", () => Object.DeleteAcl(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 204;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectDeleteMultiple:
                            if (Object.DeleteMultiple != null)
                            {
                                try
                                {
                                    delMultiple = SerializationHelper.DeserializeXml<DeleteMultiple>(RequireXmlBody(s3ctx));
                                }
                                catch (InvalidOperationException ioe)
                                {
                                    ioe.Data.Add("Context", s3ctx);
                                    ioe.Data.Add("RequestBody", s3ctx.Request.DataAsString);
                                    _Settings.Logger?.Invoke(_Header + "XML exception: " + Environment.NewLine + ioe.ToString());
                                    await s3ctx.Response.Send(S3Objects.ErrorCode.MalformedXML).ConfigureAwait(false);
                                    return;
                                }

                                delResult = await InvokeCallbackAsync(s3ctx, "Object.DeleteMultiple", () => Object.DeleteMultiple(s3ctx, delMultiple)).ConfigureAwait(false);
                                if (delResult == null) delResult = new DeleteResult();

                                bool quiet = delMultiple != null && delMultiple.Quiet;
                                string deleteXml = ResponseSerializationContext.Run(0, false, quiet, () => SerializationHelper.SerializeXml(delResult));

                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(deleteXml).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectDeleteTags:
                            if (Object.DeleteTagging != null)
                            {
                                await InvokeCallbackAsync(s3ctx, "Object.DeleteTagging", () => Object.DeleteTagging(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 204;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectExists:
                            if (Object.Exists != null)
                            {
                                md = await InvokeCallbackAsync(s3ctx, "Object.Exists", () => Object.Exists(s3ctx)).ConfigureAwait(false);
                                if (md != null)
                                {
                                    // Amazon S3 honors a Range header on HEAD: 206 with the Content-Range and the length of the
                                    // range, or 416 when the range cannot be satisfied.  A suffix range on an empty object is a 200.
                                    long headStart = 0;
                                    long headEnd = 0;
                                    bool headRange = (s3ctx.Request.RangeStart != null || s3ctx.Request.RangeSuffixLength != null)
                                        && !(s3ctx.Request.RangeSuffixLength != null && md.Size == 0);

                                    if (headRange && !TryResolveRange(s3ctx.Request, md.Size, out headStart, out headEnd))
                                    {
                                        Error rangeError = new Error(ErrorCode.InvalidRange);
                                        rangeError.ActualObjectSize = md.Size;
                                        throw new S3Exception(rangeError);
                                    }

                                    if (!String.IsNullOrEmpty(md.ETag)) s3ctx.Response.Headers.Add(Constants.HeaderETag, md.ETag);

                                    s3ctx.Response.Headers.Add(Constants.HeaderLastModified, md.LastModified.ToString(Constants.AmazonTimestampFormatVerbose, CultureInfo.InvariantCulture));
                                    s3ctx.Response.Headers.Add(Constants.HeaderStorageClass, md.StorageClass.ToString());
                                    s3ctx.Response.Headers.Add(Constants.HeaderAcceptRanges, "bytes");
                                    AddRestoreHeader(s3ctx.Response.Headers, md.RestoreStatus);

                                    if (md.PartsCount != null)
                                        s3ctx.Response.Headers.Add(Constants.HeaderMpPartsCount, md.PartsCount.Value.ToString(CultureInfo.InvariantCulture));

                                    if (IsPartResponse(s3ctx.Request, md.ContentRangeStart, md.TotalSize, md.Size))
                                    {
                                        s3ctx.Response.Headers.Add("Content-Range", PartContentRange(md.ContentRangeStart.Value, md.Size, md.TotalSize.Value));
                                        s3ctx.Response.StatusCode = 206;
                                        s3ctx.Response.ContentLength = md.Size;
                                    }
                                    else if (headRange)
                                    {
                                        s3ctx.Response.Headers.Add("Content-Range", "bytes " + headStart + "-" + headEnd + "/" + md.Size);
                                        s3ctx.Response.StatusCode = 206;
                                        s3ctx.Response.ContentLength = headEnd - headStart + 1;
                                    }
                                    else
                                    {
                                        s3ctx.Response.StatusCode = 200;
                                        s3ctx.Response.ContentLength = md.Size;
                                    }

                                    s3ctx.Response.ContentType = md.ContentType;
                                    await s3ctx.Response.Send().ConfigureAwait(false);
                                }
                                else
                                {
                                    error = new Error(ErrorCode.NoSuchKey);
                                    await s3ctx.Response.Send(error).ConfigureAwait(false);
                                }
                                return;
                            }
                            break;

                        case S3RequestType.ObjectRead:
                            if (Object.Read != null)
                            {
                                s3obj = await InvokeCallbackAsync(s3ctx, "Object.Read", () => Object.Read(s3ctx)).ConfigureAwait(false);

                                if (s3obj != null)
                                {
                                    if (!String.IsNullOrEmpty(s3obj.ETag)) s3ctx.Response.Headers.Add(Constants.HeaderETag, s3obj.ETag);

                                    s3ctx.Response.Headers.Add(Constants.HeaderLastModified, s3obj.LastModified.ToString(Constants.AmazonTimestampFormatVerbose, CultureInfo.InvariantCulture));
                                    s3ctx.Response.Headers.Add(Constants.HeaderStorageClass, s3obj.StorageClass.ToString());
                                    s3ctx.Response.Headers.Add(Constants.HeaderAcceptRanges, "bytes");
                                    AddRestoreHeader(s3ctx.Response.Headers, s3obj.RestoreStatus);

                                    if (s3obj.PartsCount != null)
                                        s3ctx.Response.Headers.Add(Constants.HeaderMpPartsCount, s3obj.PartsCount.Value.ToString(CultureInfo.InvariantCulture));

                                    if (IsPartResponse(s3ctx.Request, s3obj.ContentRangeStart, s3obj.TotalSize, s3obj.Size))
                                    {
                                        s3ctx.Response.Headers.Add("Content-Range", PartContentRange(s3obj.ContentRangeStart.Value, s3obj.Size, s3obj.TotalSize.Value));
                                        s3ctx.Response.StatusCode = 206;
                                    }
                                    else
                                    {
                                        s3ctx.Response.StatusCode = 200;
                                    }

                                    s3ctx.Response.ContentType = s3obj.ContentType;
                                    s3ctx.Response.ContentLength = s3obj.Size;

                                    rt?.RecordObjectSize(s3obj.Size);
                                    await s3ctx.Response.Send(s3obj.Size, s3obj.Data).ConfigureAwait(false);
                                }
                                else
                                {
                                    error = new Error(ErrorCode.NoSuchKey);
                                    await s3ctx.Response.Send(error).ConfigureAwait(false);
                                }
                                return;
                            }
                            break;

                        case S3RequestType.ObjectReadAcl:
                            if (Object.ReadAcl != null)
                            {
                                acp = await InvokeCallbackAsync(s3ctx, "Object.ReadAcl", () => Object.ReadAcl(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(acp)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectReadLegalHold:
                            if (Object.ReadLegalHold != null)
                            {
                                legalHold = await InvokeCallbackAsync(s3ctx, "Object.ReadLegalHold", () => Object.ReadLegalHold(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(legalHold)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectReadParts:
                            if (Object.ReadParts != null)
                            {
                                listParts = await InvokeCallbackAsync(s3ctx, "Object.ReadParts", () => Object.ReadParts(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(listParts)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectReadRange:
                            if (Object.ReadRange != null)
                            {
                                s3obj = await InvokeCallbackAsync(s3ctx, "Object.ReadRange", () => Object.ReadRange(s3ctx)).ConfigureAwait(false);

                                if (s3obj != null)
                                {
                                    bool isSuffixRange = s3ctx.Request.RangeStart == null && s3ctx.Request.RangeSuffixLength != null;
                                    bool servePartial = true;

                                    if (isSuffixRange && s3obj.TotalSize == null)
                                    {
                                        _Settings.Logger?.Invoke(_Header + "Object.ReadRange did not set S3Object.TotalSize for suffix range; unable to compute Content-Range");
                                        s3obj.Dispose();
                                        throw new S3Exception(new Error(ErrorCode.InternalError));
                                    }

                                    if (s3obj.TotalSize != null)
                                    {
                                        if (isSuffixRange && s3obj.TotalSize.Value == 0)
                                        {
                                            // Amazon S3 answers a suffix range on an empty object with 200 and an empty body.
                                            servePartial = false;
                                        }
                                        else if (!TryResolveRange(s3ctx.Request, s3obj.TotalSize.Value, out _, out _))
                                        {
                                            Error rangeError = new Error(ErrorCode.InvalidRange);
                                            rangeError.ActualObjectSize = s3obj.TotalSize.Value;
                                            s3obj.Dispose();
                                            throw new S3Exception(rangeError);
                                        }
                                    }

                                    if (!String.IsNullOrEmpty(s3obj.ETag)) s3ctx.Response.Headers.Add(Constants.HeaderETag, s3obj.ETag);

                                    s3ctx.Response.Headers.Add(Constants.HeaderLastModified, s3obj.LastModified.ToString(Constants.AmazonTimestampFormatVerbose, CultureInfo.InvariantCulture));
                                    s3ctx.Response.Headers.Add(Constants.HeaderStorageClass, s3obj.StorageClass.ToString());
                                    s3ctx.Response.Headers.Add(Constants.HeaderAcceptRanges, "bytes");
                                    AddRestoreHeader(s3ctx.Response.Headers, s3obj.RestoreStatus);

                                    if (!servePartial)
                                    {
                                        s3ctx.Response.StatusCode = 200;
                                    }
                                    else if (isSuffixRange)
                                    {
                                        long totalSize = s3obj.TotalSize.Value;
                                        long suffixStart = totalSize - s3obj.Size;
                                        long suffixEnd = totalSize - 1;
                                        s3ctx.Response.Headers.Add("Content-Range", "bytes " + suffixStart + "-" + suffixEnd + "/" + totalSize);
                                        s3ctx.Response.StatusCode = 206;
                                    }
                                    else
                                    {
                                        // Describe the bytes actually returned; the requested end may exceed the object, as in bytes=0-100
                                        // on a 10-byte object, which Amazon S3 answers with bytes 0-9/10.  Emit the full object size as
                                        // the total when the callback supplies S3Object.TotalSize, otherwise '*' (unknown).
                                        long rangeEnd = s3ctx.Request.RangeStart.Value + s3obj.Size - 1;
                                        string total = s3obj.TotalSize != null ? s3obj.TotalSize.Value.ToString(CultureInfo.InvariantCulture) : "*";
                                        s3ctx.Response.Headers.Add("Content-Range", "bytes " + s3ctx.Request.RangeStart.Value + "-" + rangeEnd + "/" + total);
                                        s3ctx.Response.StatusCode = 206;
                                    }

                                    s3ctx.Response.ContentType = s3obj.ContentType;
                                    s3ctx.Response.ContentLength = s3obj.Size;

                                    rt?.RecordObjectSize(s3obj.Size);
                                    await s3ctx.Response.Send(s3obj.Size, s3obj.Data).ConfigureAwait(false);
                                }
                                else
                                {
                                    error = new Error(ErrorCode.NoSuchKey);
                                    await s3ctx.Response.Send(error).ConfigureAwait(false);
                                }
                                return;
                            }
                            break;

                        case S3RequestType.ObjectReadRetention:
                            if (Object.ReadRetention != null)
                            {
                                retention = await InvokeCallbackAsync(s3ctx, "Object.ReadRetention", () => Object.ReadRetention(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(retention)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectReadTags:
                            if (Object.ReadTagging != null)
                            {
                                tagging = await InvokeCallbackAsync(s3ctx, "Object.ReadTagging", () => Object.ReadTagging(s3ctx)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(tagging)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectPost:
                            if (Object.Post != null)
                            {
                                PostObjectResult postResult = await InvokeCallbackAsync(s3ctx, "Object.Post", () => Object.Post(s3ctx)).ConfigureAwait(false);
                                if (s3ctx.Request.PostFile != null) rt?.RecordObjectSize(s3ctx.Request.PostFile.Position);
                                await SendPostResponse(s3ctx, postResult ?? new PostObjectResult()).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectRestore:
                            if (Object.Restore != null)
                            {
                                if (String.IsNullOrWhiteSpace(s3ctx.Request.DataAsString))
                                    throw new S3Exception(new Error(ErrorCode.MissingRequestBodyError));

                                try
                                {
                                    restoreRequest = SerializationHelper.DeserializeXml<RestoreRequest>(s3ctx.Request.DataAsString);
                                }
                                catch (ArgumentOutOfRangeException aoore)
                                {
                                    aoore.Data.Add("Context", s3ctx);
                                    aoore.Data.Add("RequestBody", s3ctx.Request.DataAsString);
                                    _Settings.Logger?.Invoke(_Header + "restore request validation exception: " + Environment.NewLine + aoore.ToString());
                                    throw new S3Exception(new Error(ErrorCode.InvalidArgument), aoore);
                                }
                                catch (InvalidOperationException ioe)
                                {
                                    ioe.Data.Add("Context", s3ctx);
                                    ioe.Data.Add("RequestBody", s3ctx.Request.DataAsString);
                                    _Settings.Logger?.Invoke(_Header + "XML exception: " + Environment.NewLine + ioe.ToString());
                                    throw new S3Exception(new Error(ErrorCode.MalformedXML), ioe);
                                }

                                if (restoreRequest == null)
                                    throw new S3Exception(new Error(ErrorCode.MalformedXML));

                                if (restoreRequest.HasUnsupportedRestoreSelectFields)
                                    throw new S3Exception(new Error(ErrorCode.NotImplemented));

                                if (restoreRequest.Days == null)
                                    throw new S3Exception(new Error(ErrorCode.InvalidRequest));

                                restoreResult = await InvokeCallbackAsync(s3ctx, "Object.Restore", () => Object.Restore(s3ctx, restoreRequest)).ConfigureAwait(false);
                                if (restoreResult == null) restoreResult = new RestoreObjectResult();

                                if (!String.IsNullOrEmpty(restoreResult.RestoreOutputPath))
                                    s3ctx.Response.Headers.Add(Constants.HeaderRestoreOutputPath, restoreResult.RestoreOutputPath);

                                s3ctx.Response.StatusCode = (restoreResult.AlreadyRestored ? 200 : 202);
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectSelectContent:
                            if (Object.SelectContent != null)
                            {
                                try
                                {
                                    selectRequest = SerializationHelper.DeserializeXml<SelectObjectContentRequest>(RequireXmlBody(s3ctx));
                                }
                                catch (InvalidOperationException ioe)
                                {
                                    ioe.Data.Add("Context", s3ctx);
                                    ioe.Data.Add("RequestBody", s3ctx.Request.DataAsString);
                                    _Settings.Logger?.Invoke(_Header + "XML exception: " + Environment.NewLine + ioe.ToString());
                                    await s3ctx.Response.Send(S3Objects.ErrorCode.MalformedXML).ConfigureAwait(false);
                                    return;
                                }

                                await InvokeCallbackAsync(s3ctx, "Object.SelectContent", () => Object.SelectContent(s3ctx, selectRequest)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectCopy:
                            if (Object.Copy != null)
                            {
                                CopyObjectResult copyResult = await InvokeCallbackAsync(s3ctx, "Object.Copy", () => Object.Copy(s3ctx)).ConfigureAwait(false);
                                if (copyResult == null) copyResult = new CopyObjectResult();

                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(copyResult)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectUploadPartCopy:
                            if (Object.UploadPartCopy != null)
                            {
                                CopyPartResult copyPartResult = await InvokeCallbackAsync(s3ctx, "Object.UploadPartCopy", () => Object.UploadPartCopy(s3ctx)).ConfigureAwait(false);
                                if (copyPartResult == null) copyPartResult = new CopyPartResult();

                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                                await s3ctx.Response.Send(SerializationHelper.SerializeXml(copyPartResult)).ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectUploadPart:
                            if (Object.UploadPart != null)
                            {
                                await InvokeCallbackAsync(s3ctx, "Object.UploadPart", () => Object.UploadPart(s3ctx)).ConfigureAwait(false);
                                rt?.RecordObjectSize(s3ctx.Request.ContentLength);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectWrite:
                            if (Object.Write != null)
                            {
                                long effectiveContentLength = s3ctx.Request.DecodedContentLength ?? s3ctx.Request.ContentLength;

                                if (effectiveContentLength > _Settings.OperationLimits.MaxPutObjectSize)
                                {
                                    error = new Error(ErrorCode.EntityTooLarge);
                                    error.ProposedSize = effectiveContentLength;
                                    error.MaxSizeAllowed = _Settings.OperationLimits.MaxPutObjectSize;
                                    await s3ctx.Response.Send(error).ConfigureAwait(false);
                                    return;
                                }

                                // A Transfer-Encoding: chunked body without x-amz-decoded-content-length declares no length,
                                // so the limit is enforced while the application reads it.
                                if (s3ctx.Request.DecodedContentLength == null)
                                    s3ctx.Request.LimitChunkedBody(_Settings.OperationLimits.MaxPutObjectSize);

                                await InvokeCallbackAsync(s3ctx, "Object.Write", () => Object.Write(s3ctx)).ConfigureAwait(false);
                                if (s3ctx.Request.DecodedContentLength == null && s3ctx.Request.ChunkedBytesRead != null)
                                    effectiveContentLength = s3ctx.Request.ChunkedBytesRead.Value;

                                rt?.RecordObjectSize(effectiveContentLength);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectWriteAcl:
                            if (Object.WriteAcl != null)
                            {
                                acp = ReadAccessControlPolicy(s3ctx);
                                await InvokeCallbackAsync(s3ctx, "Object.WriteAcl", () => Object.WriteAcl(s3ctx, acp)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectWriteLegalHold:
                            if (Object.WriteLegalHold != null)
                            {
                                try
                                {
                                    legalHold = SerializationHelper.DeserializeXml<LegalHold>(RequireXmlBody(s3ctx));
                                }
                                catch (InvalidOperationException ioe)
                                {
                                    ioe.Data.Add("Context", s3ctx);
                                    ioe.Data.Add("RequestBody", s3ctx.Request.DataAsString);
                                    _Settings.Logger?.Invoke(_Header + "XML exception: " + Environment.NewLine + ioe.ToString());
                                    await s3ctx.Response.Send(S3Objects.ErrorCode.MalformedXML).ConfigureAwait(false);
                                    return;
                                }

                                await InvokeCallbackAsync(s3ctx, "Object.WriteLegalHold", () => Object.WriteLegalHold(s3ctx, legalHold)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectWriteRetention:
                            if (Object.WriteRetention != null)
                            {
                                try
                                {
                                    retention = SerializationHelper.DeserializeXml<Retention>(RequireXmlBody(s3ctx));
                                }
                                catch (InvalidOperationException ioe)
                                {
                                    ioe.Data.Add("Context", s3ctx);
                                    ioe.Data.Add("RequestBody", s3ctx.Request.DataAsString);
                                    _Settings.Logger?.Invoke(_Header + "XML exception: " + Environment.NewLine + ioe.ToString());
                                    await s3ctx.Response.Send(S3Objects.ErrorCode.MalformedXML).ConfigureAwait(false);
                                    return;
                                }

                                await InvokeCallbackAsync(s3ctx, "Object.WriteRetention", () => Object.WriteRetention(s3ctx, retention)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                        case S3RequestType.ObjectWriteTags:
                            if (Object.WriteTagging != null)
                            {
                                try
                                {
                                    tagging = SerializationHelper.DeserializeXml<Tagging>(RequireXmlBody(s3ctx));
                                }
                                catch (InvalidOperationException ioe)
                                {
                                    ioe.Data.Add("Context", s3ctx);
                                    ioe.Data.Add("RequestBody", s3ctx.Request.DataAsString);
                                    _Settings.Logger?.Invoke(_Header + "XML exception: " + Environment.NewLine + ioe.ToString());
                                    await s3ctx.Response.Send(S3Objects.ErrorCode.MalformedXML).ConfigureAwait(false);
                                    return;
                                }

                                await InvokeCallbackAsync(s3ctx, "Object.WriteTagging", () => Object.WriteTagging(s3ctx, tagging)).ConfigureAwait(false);
                                s3ctx.Response.StatusCode = 200;
                                s3ctx.Response.ContentType = Constants.ContentTypeText;
                                await s3ctx.Response.Send().ConfigureAwait(false);
                                return;
                            }
                            break;

                            #endregion
                    }

                    if (_Settings.DefaultRequestHandler != null)
                    {
                        if (rt != null) rt.Handler = S3ServerTelemetryNames.HandlerDefault;

                        using (TelemetryStage defaultStage = rt?.StartStage(S3ServerTelemetryNames.StageDefaultRequestHandler))
                        {
                            try
                            {
                                await _Settings.DefaultRequestHandler(s3ctx).ConfigureAwait(false);
                            }
                            catch (Exception e) when (TelemetryStage.Fail(defaultStage, e))
                            {
                                throw;
                            }
                        }

                        return;
                    }

                    if (rt != null) rt.Handler = S3ServerTelemetryNames.HandlerUnhandled;

                    if (s3ctx.Request.RequestType == S3RequestType.Unsupported && !s3ctx.Request.UnsupportedMethodAccepted)
                    {
                        // Amazon S3 does not accept this method on the subresource.
                        Error notAllowed = new Error(ErrorCode.MethodNotAllowed);
                        notAllowed.Method = s3ctx.Http.Request.Method.ToString().ToUpperInvariant();
                        if (S3Subresources.ResourceTypes.TryGetValue(s3ctx.Request.UnsupportedSubresource, out string resourceType))
                            notAllowed.ResourceType = resourceType;
                        await s3ctx.Response.Send(notAllowed).ConfigureAwait(false);
                    }
                    else if (s3ctx.Request.RequestType != S3RequestType.Unknown)
                    {
                        _Settings.Logger?.Invoke(_Header + "no callback registered for request type " + s3ctx.Request.RequestType.ToString());
                        await s3ctx.Response.Send(S3Objects.ErrorCode.NotImplemented).ConfigureAwait(false);
                    }
                    else
                    {
                        await s3ctx.Response.Send(S3Objects.ErrorCode.InvalidRequest).ConfigureAwait(false);
                    }
                    return;
                }
            }
            catch (S3Exception s3e)
            {
                rt?.MarkException(s3e, S3ServerTelemetryNames.StageInternal);

                try
                {
                    if (s3ctx != null)
                    {
                        Error s3Error = s3e.Error ?? new Error(ErrorCode.InternalError);
                        if (s3Error.Code == ErrorCode.InternalError && s3ctx.Request.BodyError != null)
                            s3Error = s3ctx.Request.BodyError.Error;

                        LogError(s3ctx, s3Error, s3e);

                        s3ctx.Response.StatusCode = s3Error.HttpStatusCode;
                        s3ctx.Response.ContentType = Constants.ContentTypeXml;
                        await s3ctx.Response.Send(s3Error).ConfigureAwait(false);
                    }
                    else
                    {
                        // The request could not be parsed into an S3Context (for example, an invalid querystring value).
                        // Answer with an S3 XML error directly so the client never sees the webserver's default HTML error page.
                        Error rawError = s3e.Error ?? new Error(ErrorCode.InternalError);
                        LogError(null, rawError, s3e);
                        await SendRawError(ctx, rawError).ConfigureAwait(false);
                    }
                }
                catch (Exception sendException)
                {
                    _Settings.Logger?.Invoke(_Header + "unable to send the error response:" + Environment.NewLine + sendException.ToString());
                }

                return;
            }
            catch (Exception e)
            {
                rt?.MarkException(e, S3ServerTelemetryNames.StageInternal);

                try
                {
                    if (s3ctx != null && s3ctx.Request.BodyError != null)
                    {
                        // Reading the request body failed (truncated or malformed chunked framing, over a size limit, or a
                        // signed payload hash mismatch): a client error, not a server one.
                        Error bodyError = s3ctx.Request.BodyError.Error;
                        LogError(s3ctx, bodyError, e);
                        s3ctx.Response.StatusCode = bodyError.HttpStatusCode;
                        s3ctx.Response.ContentType = Constants.ContentTypeXml;
                        await s3ctx.Response.Send(bodyError).ConfigureAwait(false);
                    }
                    else if (s3ctx != null)
                    {
                        LogError(s3ctx, new Error(ErrorCode.InternalError), e);
                        s3ctx.Response.StatusCode = 500;
                        s3ctx.Response.ContentType = Constants.ContentTypeXml;
                        await s3ctx.Response.Send(S3Objects.ErrorCode.InternalError).ConfigureAwait(false);
                    }
                    else
                    {
                        LogError(null, new Error(ErrorCode.InternalError), e);
                        await SendRawError(ctx, new Error(ErrorCode.InternalError)).ConfigureAwait(false);
                    }
                }
                catch (Exception sendException)
                {
                    _Settings.Logger?.Invoke(_Header + "unable to send the error response:" + Environment.NewLine + sendException.ToString());
                }

                return;
            }
            finally
            {
                if (s3ctx != null)
                {
                    s3ctx.Timestamp.End = DateTime.UtcNow;

                    if (_Settings.PostRequestHandler != null)
                    {
                        using (TelemetryStage postStage = rt?.StartStage(S3ServerTelemetryNames.StagePostRequestHandler))
                        {
                            try
                            {
                                await _Settings.PostRequestHandler(s3ctx).ConfigureAwait(false);
                            }
                            catch (Exception e)
                            {
                                _Settings.Logger?.Invoke(_Header + "post-request handler exception:" + Environment.NewLine + e.ToString());
                                TelemetryStage.Fail(postStage, e);
                                _Telemetry?.RecordError(S3ServerTelemetry.ErrorTypeOf(e), S3ServerTelemetryNames.StagePostRequestHandler);
                            }
                        }
                    }
                }

                if (rt != null)
                {
                    rt.Complete(ctx.Response != null ? ctx.Response.StatusCode : 0);
                    RequestTelemetry.Current = null;
                }
            }
        }

        private async Task InvokeCallbackAsync(S3Context s3ctx, string callback, Func<Task> invoke)
        {
            RequestTelemetry rt = RequestTelemetry.Current;
            if (rt != null) rt.Handler = S3ServerTelemetryNames.HandlerCallback;

            using (TelemetryStage stage = rt?.StartCallback(callback))
            {
                try
                {
                    await invoke().ConfigureAwait(false);
                }
                catch (Exception e) when (TelemetryStage.Fail(stage, e))
                {
                    throw;
                }
            }

            ThrowIfBodyFailed(s3ctx);
        }

        private async Task<T> InvokeCallbackAsync<T>(S3Context s3ctx, string callback, Func<Task<T>> invoke)
        {
            RequestTelemetry rt = RequestTelemetry.Current;
            if (rt != null) rt.Handler = S3ServerTelemetryNames.HandlerCallback;

            T result;
            using (TelemetryStage stage = rt?.StartCallback(callback))
            {
                try
                {
                    result = await invoke().ConfigureAwait(false);
                }
                catch (Exception e) when (TelemetryStage.Fail(stage, e))
                {
                    throw;
                }
            }

            ThrowIfBodyFailed(s3ctx);
            return result;
        }

        private void ThrowIfBodyFailed(S3Context s3ctx)
        {
            // A callback that caught a body failure (a signed payload hash mismatch, a truncated or oversized body) and
            // returned must not be answered with success: the client's body was not what it signed or declared.
            if (s3ctx == null || s3ctx.Request == null) return;
            S3Exception failure = s3ctx.Request.BodyError;
            if (failure == null) return;
            if (s3ctx.Http != null && s3ctx.Http.Response != null && s3ctx.Http.Response.ResponseSent) return;
            _Settings.Logger?.Invoke(_Header + "callback returned after the request body failed: " + failure.Error?.Message);
            throw failure;
        }

        private void LogError(S3Context s3ctx, Error error, Exception e)
        {
            Action<string> logger = _Settings.Logger;
            if (logger == null) return;

            string request = "";
            if (s3ctx != null && s3ctx.Request != null)
                request = " for request " + s3ctx.Request.RequestId + " (" + s3ctx.Http?.Request?.Method + " " + s3ctx.Http?.Request?.Url?.RawWithoutQuery + ")";

            int status = error != null ? error.HttpStatusCode : 500;
            if (status >= 500)
            {
                // A 500 means an unhandled exception in S3Server or a callback; always log the whole exception.
                logger(_Header + "answering " + status + " " + (error?.WireCode ?? "InternalError") + request + ", unhandled exception:"
                    + Environment.NewLine + e.ToString());
            }
            else
            {
                logger(_Header + "answering " + status + " " + error.WireCode + request + ": " + error.Message
                    + (e is S3Exception ? "" : Environment.NewLine + e.ToString()));
            }
        }

        private void WebserverExceptionEncountered(object sender, ExceptionEventArgs args)
        {
            // Exceptions the webserver caught outside S3Server's request handler (for example while reading the request or
            // sending the response); with no request handler to answer, the webserver may answer 500 or close the connection.
            if (args == null || _Settings.Logger == null) return;
            _Settings.Logger(_Header + "webserver exception" + (String.IsNullOrEmpty(args.Url) ? "" : " for " + args.Method + " " + args.Url) + ":"
                + Environment.NewLine + (args.Exception != null ? args.Exception.ToString() : "(no exception)"));
        }

        private async Task<bool> InvokeHookAsync(RequestTelemetry rt, string stageName, Func<S3Context, Task<bool>> hook, S3Context s3ctx)
        {
            using (TelemetryStage stage = rt?.StartStage(stageName))
            {
                try
                {
                    return await hook(s3ctx).ConfigureAwait(false);
                }
                catch (Exception e) when (TelemetryStage.Fail(stage, e))
                {
                    throw;
                }
            }
        }

        private async Task ValidateSignatureInstrumentedAsync(S3Context s3ctx, RequestTelemetry rt)
        {
            if (!_Settings.EnableSignatures) return;

            if (rt == null)
            {
                await ValidateSignatureAsync(s3ctx).ConfigureAwait(false);
                return;
            }

            long start = Stopwatch.GetTimestamp();
            string version = RequestTelemetry.SignatureVersionOf(s3ctx.Request);
            bool failed = false;

            try
            {
                using (TelemetryStage stage = rt.StartStage(S3ServerTelemetryNames.StageSignatureValidation))
                {
                    try
                    {
                        await ValidateSignatureAsync(s3ctx).ConfigureAwait(false);
                    }
                    catch (Exception e) when (TelemetryStage.Fail(stage, e))
                    {
                        throw;
                    }
                }
            }
            catch (Exception)
            {
                failed = true;
                throw;
            }
            finally
            {
                string outcome = rt.SignatureOutcome;
                if (outcome == null) outcome = failed ? S3ServerTelemetryNames.OutcomeError : S3ServerTelemetryNames.OutcomeValid;
                rt.Telemetry.RecordSignature(version, outcome, S3ServerTelemetry.ElapsedSeconds(start));
                rt.Activity?.SetTag(S3ServerTelemetryNames.AttributeSignatureVersion, version);
                rt.Activity?.SetTag(S3ServerTelemetryNames.AttributeSignatureOutcome, outcome);
            }
        }

        private static void MarkSignatureOutcome(string outcome)
        {
            RequestTelemetry rt = RequestTelemetry.Current;
            if (rt != null) rt.SignatureOutcome = outcome;
        }

        private bool IsNonS3DefaultHeader(string key)
        {
            if (String.IsNullOrEmpty(key)) return false;
            if (_RequestOnlyDefaultHeaders.Contains(key)) return true;
            if (key.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase)) return true;
            if (key.Equals("Connection", StringComparison.OrdinalIgnoreCase) && IsKeepAliveEnabled()) return true;
            return false;
        }

        private void RemoveNonS3DefaultHeaders(WebserverSettings settings)
        {
            if (settings == null || settings.Headers == null || settings.Headers.DefaultHeaders == null) return;

            List<string> remove = new List<string>();
            foreach (string key in settings.Headers.DefaultHeaders.Keys)
            {
                if (IsNonS3DefaultHeader(key)) remove.Add(key);
            }

            foreach (string key in remove) settings.Headers.DefaultHeaders.Remove(key);
        }

        private bool IsKeepAliveEnabled()
        {
            return _Settings.Webserver != null
                && _Settings.Webserver.IO != null
                && _Settings.Webserver.IO.EnableKeepAlive;
        }

        /// <summary>
        /// A GetObject or HeadObject that named a partNumber is answered with 206 and Content-Range when the callback
        /// described where the part lies; an empty object (no bytes to describe) is a plain 200, as on Amazon S3.
        /// </summary>
        private static bool IsPartResponse(S3Request request, long? contentRangeStart, long? totalSize, long size)
        {
            return request.RequestedPartNumber != null
                && contentRangeStart != null
                && totalSize != null
                && size > 0;
        }

        private static string PartContentRange(long start, long size, long totalSize)
        {
            return "bytes " + start.ToString(CultureInfo.InvariantCulture)
                + "-" + (start + size - 1).ToString(CultureInfo.InvariantCulture)
                + "/" + totalSize.ToString(CultureInfo.InvariantCulture);
        }

        private static bool TryResolveRange(S3Request request, long totalSize, out long start, out long end)
        {
            start = 0;
            end = 0;

            if (request.RangeSuffixLength != null)
            {
                if (request.RangeSuffixLength.Value < 1 || totalSize < 1) return false;
                long length = Math.Min(request.RangeSuffixLength.Value, totalSize);
                start = totalSize - length;
                end = totalSize - 1;
                return true;
            }

            if (request.RangeStart != null)
            {
                if (request.RangeStart.Value >= totalSize) return false;
                start = request.RangeStart.Value;
                end = Math.Min(request.RangeEnd ?? (totalSize - 1), totalSize - 1);
                return true;
            }

            return false;
        }

        /// <summary>
        /// The request's XML body.  An empty body is refused before it is parsed, as Amazon S3 refuses it: with 400
        /// MissingRequestBodyError ("Request Body is empty"), or with 400 InvalidRequest and the given message.
        /// </summary>
        private static string RequireXmlBody(S3Context s3ctx, string invalidRequestMessage = null)
        {
            string body = s3ctx.Request.DataAsString;
            if (!String.IsNullOrWhiteSpace(body)) return body;

            if (invalidRequestMessage == null) throw new S3Exception(new Error(ErrorCode.MissingRequestBodyError));
            Error invalid = new Error(ErrorCode.InvalidRequest);
            invalid.Message = invalidRequestMessage;
            throw new S3Exception(invalid);
        }

        /// <summary>
        /// Whether a value is a SHA-256 in hexadecimal (64 digits, either case, as Amazon S3 accepts).
        /// </summary>
        internal static bool IsSha256Hex(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value)
            {
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }

            return true;
        }

        /// <summary>
        /// The Signature Version 4 signature of a canonical request, with the signing key and scope of result.
        /// </summary>
        private static string SignCanonicalRequest(V4SignatureResult result, string canonicalRequest)
        {
            string stringToSign = "AWS4-HMAC-SHA256\n"
                + result.Timestamp + "\n"
                + result.Timestamp.Substring(0, 8) + "/" + result.Region + "/" + result.Service + "/aws4_request\n"
                + ToHex(Sha256(Encoding.UTF8.GetBytes(canonicalRequest)));
            return ToHex(HmacSha256(result.SigningKeyBytes, stringToSign));
        }

        private static byte[] Sha256(byte[] data)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return sha.ComputeHash(data);
            }
        }

        private static string ToHex(byte[] bytes)
        {
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        private async Task SendRawError(HttpContextBase ctx, Error error)
        {
            try
            {
                if (ctx == null || ctx.Response == null || ctx.Response.ResponseSent) return;

                // Amazon S3 identifies every error; generate identifiers since no S3Request exists for this request.
                S3Request ids = new S3Request();
                if (String.IsNullOrEmpty(error.RequestId)) error.RequestId = ids.RequestId;
                if (String.IsNullOrEmpty(error.HostId)) error.HostId = ids.TraceId;

                byte[] bytes = Encoding.UTF8.GetBytes(SerializationHelper.SerializeXml(error));

                // Nothing has read the body; read it so the client receives this error instead of a connection reset.
                await S3Request.DrainUnreadBodyAsync(
                    ctx.Request,
                    _Settings.OperationLimits.UnreadBodyDrainMaxBytes,
                    _Settings.OperationLimits.UnreadBodyDrainTimeoutMs,
                    _Settings.Logger).ConfigureAwait(false);

                ctx.Response.ChunkedTransfer = false;
                ctx.Response.StatusCode = error.HttpStatusCode;
                ctx.Response.ContentType = Constants.ContentTypeXml;
                ctx.Response.ContentLength = bytes.Length;
                if (ctx.Response.Headers != null)
                {
                    if (ctx.Response.Headers.Get("Server") == null) ctx.Response.Headers.Add("Server", "AmazonS3");
                    ctx.Response.Headers.Add(Constants.HeaderRequestId, error.RequestId);
                    ctx.Response.Headers.Add(Constants.HeaderTraceId, error.HostId);
                }

                await ctx.Response.Send(bytes).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                _Settings.Logger?.Invoke(_Header + "unable to send error response:" + Environment.NewLine + e.ToString());
            }
        }

        private async Task ValidateSignatureAsync(S3Context s3ctx)
        {
            if (!_Settings.EnableSignatures) return;

            if (Service.GetSecretKey == null)
            {
                _Settings.Logger?.Invoke(_Header + "signature validation enabled but Service.GetSecretKey is not set; request rejected");
                MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMisconfigured);
                throw new S3Exception(new Error(ErrorCode.AccessDenied));
            }

            if (s3ctx.Request.RequestType == S3RequestType.ObjectPost)
            {
                await ValidatePostSignatureAsync(s3ctx).ConfigureAwait(false);
                return;
            }

            RefuseMixedAuthentication(s3ctx.Request);

            if (s3ctx.Request.AuthorizationError != null)
            {
                _Settings.Logger?.Invoke(_Header + "malformed Authorization header");
                MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsupported);
                throw s3ctx.Request.AuthorizationError;
            }

            if (!HasAuthenticationMaterial(s3ctx))
            {
                if (Service.IsAnonymousRequestAllowed != null
                    && await Service.IsAnonymousRequestAllowed(s3ctx).ConfigureAwait(false))
                {
                    _Settings.Logger?.Invoke(_Header + "anonymous request allowed without signature validation");
                    MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeAnonymous);
                }
                else
                {
                    _Settings.Logger?.Invoke(_Header + "unsigned request rejected");
                    MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsigned);
                    throw new S3Exception(new Error(ErrorCode.AccessDenied));
                }
            }
            else
            {
                string presignedTimestamp = null;
                if (s3ctx.Request.SignatureVersion == S3SignatureVersion.Version4 && IsV4Presigned(s3ctx.Request))
                    presignedTimestamp = ValidateV4PresignedParameters(s3ctx.Request, DateTime.UtcNow);

                string secretKey = Service.GetSecretKey(s3ctx);
                if (String.IsNullOrEmpty(secretKey))
                {
                    _Settings.Logger?.Invoke(_Header + "unable to retrieve secret key for signature " + s3ctx.Request.Signature);
                    MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnknownKey);
                    throw new S3Exception(new Error(ErrorCode.AccessDenied));
                }

                if (s3ctx.Request.SignatureVersion == S3SignatureVersion.Version2)
                {
                    ValidateV2Signature(s3ctx, secretKey);
                }
                else if (s3ctx.Request.SignatureVersion == S3SignatureVersion.Version4)
                {
                    string contentSha256 = null;
                    if (s3ctx.Http.Request.Headers != null)
                        contentSha256 = s3ctx.Http.Request.Headers["x-amz-content-sha256"];
                    V4PayloadHashEnum payloadHashMode = V4PayloadHashEnum.Signed;
                    bool signsBodyHash = false;

                    if (!String.IsNullOrEmpty(contentSha256))
                    {
                        // The last line of the canonical request is the x-amz-content-sha256 value itself, so the signature
                        // is checked without reading the body; a body hash is verified as the body is read (S3Request.Data).
                        signsBodyHash = IsSha256Hex(contentSha256);
                        if (!signsBodyHash && !_PayloadHashLiterals.Contains(contentSha256))
                        {
                            _Settings.Logger?.Invoke(_Header + "invalid x-amz-content-sha256 '" + contentSha256 + "'");
                            MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsupported);
                            Error invalidHash = new Error(ErrorCode.InvalidArgument);
                            invalidHash.Message = _InvalidPayloadHashMessage;
                            invalidHash.ArgumentName = "x-amz-content-sha256";
                            invalidHash.ArgumentValue = contentSha256;
                            throw new S3Exception(invalidHash);
                        }

                        payloadHashMode = V4PayloadHashEnum.Unsigned;
                    }

                    // A presigned URL is signed over UNSIGNED-PAYLOAD unless the client sent and signed x-amz-content-sha256.
                    if (presignedTimestamp != null && String.IsNullOrEmpty(contentSha256))
                        payloadHashMode = V4PayloadHashEnum.Unsigned;

                    string timestamp = presignedTimestamp;
                    if (String.IsNullOrEmpty(timestamp) && s3ctx.Http.Request.Headers != null)
                        timestamp = s3ctx.Http.Request.Headers["x-amz-date"];
                    if (String.IsNullOrEmpty(timestamp))
                        timestamp = DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatCompact);

                    // Without x-amz-content-sha256 (which Amazon S3 requires, but some SigV4 signers omit), the signature
                    // covers the body's hash, so the body is read into memory to compute it.
                    object requestBody = null;
                    if (payloadHashMode == V4PayloadHashEnum.Signed)
                        requestBody = s3ctx.Request.DataAsBytes ?? Array.Empty<byte>();

                    string sigFullUrl = GetSignatureFullUrl(s3ctx);

                    // The canonical query of a presigned URL is every parameter except X-Amz-Signature itself.
                    if (presignedTimestamp != null)
                        sigFullUrl = RemoveQueryParameters(sigFullUrl, "X-Amz-Signature");

                    V4SignatureResult result = new V4SignatureResult(
                        timestamp,
                        s3ctx.Http.Request.Method.ToString().ToUpper(),
                        sigFullUrl,
                        s3ctx.Request.AccessKey,
                        secretKey,
                        s3ctx.Request.Region,
                        "s3",
                        s3ctx.Http.Request.Headers,
                        s3ctx.Request.SignedHeaders,
                        requestBody,
                        payloadHashMode);

                    string canonicalRequest = result.CanonicalRequest;
                    string expectedSignature = result.Signature;
                    if (!String.IsNullOrEmpty(contentSha256))
                    {
                        canonicalRequest = canonicalRequest.Substring(0, canonicalRequest.Length - result.HashedPayload.Length) + contentSha256;
                        expectedSignature = SignCanonicalRequest(result, canonicalRequest);
                    }

                    if (_Settings.Logging.SignatureV4Validation && _Settings.Logger != null)
                    {
                        _Settings.Logger(_Header + Environment.NewLine + result);
                        _Settings.Logger(_Header + "canonical request:" + Environment.NewLine + canonicalRequest);
                        _Settings.Logger(_Header + "signature validation:"
                            + " provided=" + s3ctx.Request.Signature
                            + " expected=" + expectedSignature
                            + " match=" + expectedSignature.Equals(s3ctx.Request.Signature));
                    }

                    if (!expectedSignature.Equals(s3ctx.Request.Signature))
                    {
                        _Settings.Logger?.Invoke(_Header + "invalid v4 signature '" + s3ctx.Request.Signature + "'");
                        MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
                        throw new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch));
                    }

                    if (signsBodyHash) s3ctx.Request.VerifyPayloadHash(contentSha256);
                }
                else
                {
                    _Settings.Logger?.Invoke(_Header + "unknown signature version");
                    MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsupported);
                    throw new S3Exception(new Error(ErrorCode.AccessDenied));
                }
            }
        }

        /// <summary>
        /// A browser-based POST upload is signed over its base64 policy, carried in the form: SigV4 (x-amz-algorithm,
        /// x-amz-credential, x-amz-signature) or, with EnableSignatureV2, SigV2 (AWSAccessKeyId, signature).
        /// The signature is checked before the policy is decoded, as on Amazon S3.
        /// </summary>
        private async Task ValidatePostSignatureAsync(S3Context s3ctx)
        {
            NameValueCollection fields = s3ctx.Request.PostFields;
            string policy = fields["policy"];
            string v4Signature = fields["x-amz-signature"];
            string algorithm = fields["x-amz-algorithm"];
            string credential = fields["x-amz-credential"];
            string v2Signature = fields["signature"];
            string v2AccessKey = fields["AWSAccessKeyId"];

            bool signed = !String.IsNullOrEmpty(v4Signature)
                || !String.IsNullOrEmpty(algorithm)
                || !String.IsNullOrEmpty(credential)
                || !String.IsNullOrEmpty(v2Signature)
                || !String.IsNullOrEmpty(v2AccessKey);

            if (!signed)
            {
                if (Service.IsAnonymousRequestAllowed != null
                    && await Service.IsAnonymousRequestAllowed(s3ctx).ConfigureAwait(false))
                {
                    _Settings.Logger?.Invoke(_Header + "anonymous POST upload allowed without signature validation");
                    MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeAnonymous);
                    if (!String.IsNullOrEmpty(policy)) s3ctx.Request.PostPolicy = PostPolicy.Parse(policy);
                    return;
                }

                _Settings.Logger?.Invoke(_Header + "unsigned POST upload rejected");
                MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsigned);
                throw new S3Exception(new Error(ErrorCode.AccessDenied));
            }

            if (String.IsNullOrEmpty(policy))
            {
                // Amazon S3 answers a signature without a policy with 500 InternalError; S3Server refuses it.
                _Settings.Logger?.Invoke(_Header + "POST upload carries a signature but no policy");
                MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsigned);
                throw new S3Exception(new Error(ErrorCode.AccessDenied));
            }

            string expected;
            string provided;

            if (!String.IsNullOrEmpty(v4Signature) || !String.IsNullOrEmpty(algorithm) || !String.IsNullOrEmpty(credential))
            {
                string[] scope = (credential ?? "").Split('/');
                if (!String.Equals(algorithm, "AWS4-HMAC-SHA256", StringComparison.Ordinal)
                    || String.IsNullOrEmpty(v4Signature))
                {
                    _Settings.Logger?.Invoke(_Header + "POST upload has incomplete or unsupported SigV4 fields");
                    MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsupported);
                    throw new S3Exception(new Error(ErrorCode.AccessDenied));
                }

                if (scope.Length != 5 || String.IsNullOrEmpty(scope[0]))
                {
                    _Settings.Logger?.Invoke(_Header + "POST upload has a malformed x-amz-credential");
                    MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsupported);
                    Error malformed = new Error(ErrorCode.InvalidArgument);
                    malformed.Message = "the Credential is mal-formed; expecting \"<YOUR-AKID>/YYYYMMDD/REGION/SERVICE/aws4_request\".";
                    malformed.ArgumentName = "x-amz-credential";
                    malformed.ArgumentValue = credential ?? "";
                    throw new S3Exception(malformed);
                }

                // The credential scope is checked as Amazon S3 checks a form's (400 InvalidArgument); x-amz-date need not
                // fall on the scope date.
                try
                {
                    ValidateCredentialScope(scope[1], scope[2], scope[3], scope[4], fields["x-amz-date"], true, credential);
                }
                catch (S3Exception)
                {
                    _Settings.Logger?.Invoke(_Header + "POST upload has an invalid credential scope or x-amz-date");
                    MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsupported);
                    throw;
                }

                s3ctx.Request.SignatureVersion = S3SignatureVersion.Version4;
                s3ctx.Request.AccessKey = scope[0];
                s3ctx.Request.Region = scope[2];
                s3ctx.Request.Signature = v4Signature;

                string secretKey = PostSecretKey(s3ctx);
                byte[] signingKey = HmacSha256(Encoding.UTF8.GetBytes("AWS4" + secretKey), scope[1]);
                signingKey = HmacSha256(signingKey, scope[2]);
                signingKey = HmacSha256(signingKey, scope[3]);
                signingKey = HmacSha256(signingKey, scope[4]);
                expected = BitConverter.ToString(HmacSha256(signingKey, policy)).Replace("-", "").ToLowerInvariant();
                provided = v4Signature.ToLowerInvariant();
            }
            else
            {
                if (!_Settings.EnableSignatureV2)
                {
                    _Settings.Logger?.Invoke(_Header + "v2 POST upload signature rejected because EnableSignatureV2 is false");
                    MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsupported);
                    throw new S3Exception(new Error(ErrorCode.AccessDenied));
                }

                s3ctx.Request.SignatureVersion = S3SignatureVersion.Version2;
                s3ctx.Request.AccessKey = v2AccessKey;
                s3ctx.Request.Signature = v2Signature;

                string secretKey = PostSecretKey(s3ctx);
                using (HMACSHA1 hmac = new HMACSHA1(Encoding.UTF8.GetBytes(secretKey)))
                {
                    expected = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(policy)));
                }

                provided = v2Signature ?? "";
            }

            if (!SignaturesMatch(expected, provided))
            {
                _Settings.Logger?.Invoke(_Header + "invalid POST upload policy signature");
                MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
                throw new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch));
            }

            s3ctx.Request.PostPolicy = PostPolicy.Parse(policy);
        }

        private string PostSecretKey(S3Context s3ctx)
        {
            string secretKey = String.IsNullOrEmpty(s3ctx.Request.AccessKey) ? null : Service.GetSecretKey(s3ctx);
            if (String.IsNullOrEmpty(secretKey))
            {
                _Settings.Logger?.Invoke(_Header + "unable to retrieve secret key for POST upload");
                MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnknownKey);
                throw new S3Exception(new Error(ErrorCode.AccessDenied));
            }

            return secretKey;
        }

        private static byte[] HmacSha256(byte[] key, string data)
        {
            using (HMACSHA256 hmac = new HMACSHA256(key))
            {
                return hmac.ComputeHash(Encoding.UTF8.GetBytes(data));
            }
        }

        private async Task SendPostResponse(S3Context s3ctx, PostObjectResult result)
        {
            string bucket = s3ctx.Request.Bucket;
            string key = s3ctx.Request.Key;
            string location = result.Location ?? DefaultPostLocation(s3ctx);

            if (!String.IsNullOrEmpty(result.ETag)) s3ctx.Response.Headers.Add(Constants.HeaderETag, result.ETag);
            if (!String.IsNullOrEmpty(result.VersionId)) s3ctx.Response.Headers.Add("x-amz-version-id", result.VersionId);

            string redirect = s3ctx.Request.PostFieldsResolved["success_action_redirect"];
            if (!String.IsNullOrEmpty(redirect))
            {
                string target = redirect
                    + (redirect.IndexOf('?') >= 0 ? "&" : "?")
                    + "bucket=" + FormEncode(bucket)
                    + "&key=" + FormEncode(key)
                    + "&etag=" + FormEncode(result.ETag);
                s3ctx.Response.Headers.Add("Location", target);
                s3ctx.Response.StatusCode = 303;
                await s3ctx.Response.Send().ConfigureAwait(false);
                return;
            }

            s3ctx.Response.Headers.Add("Location", location);
            string status = s3ctx.Request.PostFieldsResolved["success_action_status"];

            if (status == "201")
            {
                PostResponse body = new PostResponse();
                body.Location = location;
                body.Bucket = bucket;
                body.Key = key;
                body.ETag = result.ETag;
                s3ctx.Response.StatusCode = 201;
                s3ctx.Response.ContentType = Constants.ContentTypeXml;
                await s3ctx.Response.Send(SerializationHelper.SerializeXml(body)).ConfigureAwait(false);
            }
            else
            {
                s3ctx.Response.StatusCode = status == "200" ? 200 : 204;
                await s3ctx.Response.Send().ConfigureAwait(false);
            }
        }

        private string DefaultPostLocation(S3Context s3ctx)
        {
            string scheme = _Settings.Webserver.Ssl.Enable ? "https" : "http";
            string host = s3ctx.Request.Host;
            if (String.IsNullOrEmpty(host)) host = s3ctx.Request.Hostname;

            string path = "/";
            if (s3ctx.Request.RequestStyle != S3RequestStyle.VirtualHostedStyle) path += s3ctx.Request.Bucket + "/";
            return scheme + "://" + host + path + FormEncode(s3ctx.Request.Key);
        }

        /// <summary>
        /// Encode a value the way Amazon S3 encodes the key in a POST upload's Location and redirect: form encoding, so a
        /// space is '+' and '/' is %2F; letters, digits, and "-_.*" are kept.
        /// </summary>
        internal static string FormEncode(string value)
        {
            if (String.IsNullOrEmpty(value)) return "";

            StringBuilder sb = new StringBuilder();
            foreach (byte b in Encoding.UTF8.GetBytes(value))
            {
                char c = (char)b;
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.' || c == '*')
                    sb.Append(c);
                else if (c == ' ')
                    sb.Append('+');
                else
                    sb.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }

            return sb.ToString();
        }

        private static void AddRestoreHeader(NameValueCollection headers, RestoreStatus status)
        {
            if (headers == null || status == null) return;

            string headerValue = status.HeaderValue;
            if (!String.IsNullOrEmpty(headerValue))
                headers.Add(Constants.HeaderRestore, headerValue);
        }

        private void ValidateV2Signature(S3Context s3ctx, string secretKey)
        {
            if (!_Settings.EnableSignatureV2)
            {
                _Settings.Logger?.Invoke(_Header + "v2 signature rejected because EnableSignatureV2 is false");
                MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsupported);
                throw new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch));
            }

            if (String.IsNullOrEmpty(s3ctx.Request.Signature))
            {
                _Settings.Logger?.Invoke(_Header + "v2 signature missing");
                MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
                throw new S3Exception(new Error(ErrorCode.AccessDenied));
            }

            try
            {
                if (String.IsNullOrEmpty(s3ctx.Request.Authorization))
                    ValidateV2SignedUrl(s3ctx, secretKey);
                else
                    ValidateV2HeaderSignature(s3ctx, secretKey);
            }
            catch (S3Exception)
            {
                throw;
            }
            catch (Exception e)
            {
                _Settings.Logger?.Invoke(_Header + "v2 signature validation exception:" + Environment.NewLine + e.ToString());
                MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeError);
                throw new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch), e);
            }
        }

        /// <summary>
        /// Longest X-Amz-Expires a Signature Version 4 presigned URL may carry, in seconds (seven days), as on Amazon S3.
        /// </summary>
        internal const int MaxPresignedExpirySeconds = 604800;

        /// <summary>
        /// How far in the future a presigned URL's X-Amz-Date may be, in seconds, before the URL is refused as not yet valid.
        /// </summary>
        internal const int PresignedClockSkewSeconds = 900;

        /// <summary>
        /// Whether the request carries Signature Version 4 query-string authentication (a presigned URL) rather than an
        /// Authorization header.
        /// </summary>
        internal static bool IsV4Presigned(S3Request request)
        {
            if (request == null) return false;
            if (!String.IsNullOrEmpty(request.Authorization)) return false;
            return HasQuerystringAny(request, "X-Amz-Algorithm", "x-amz-algorithm", "X-Amz-Credential", "x-amz-credential");
        }

        /// <summary>
        /// Check the query-string authentication parameters of a Signature Version 4 presigned URL as Amazon S3 does,
        /// before the secret key is looked up: every parameter present and well formed (400
        /// AuthorizationQueryParametersError), X-Amz-Expires at most seven days, and the URL neither expired nor dated
        /// in the future (403 AccessDenied).  Returns X-Amz-Date, the timestamp the signature is computed over.
        /// </summary>
        internal static string ValidateV4PresignedParameters(S3Request request, DateTime nowUtc)
        {
            string algorithm = QueryValue(request, "X-Amz-Algorithm", "x-amz-algorithm");
            string credential = QueryValue(request, "X-Amz-Credential", "x-amz-credential");
            string signedHeaders = QueryValue(request, "X-Amz-SignedHeaders", "x-amz-signedheaders");
            string signature = QueryValue(request, "X-Amz-Signature", "x-amz-signature");
            string amzDate = QueryValue(request, "X-Amz-Date", "x-amz-date");
            string expires = QueryValue(request, "X-Amz-Expires", "x-amz-expires");

            if (!String.Equals(algorithm, "AWS4-HMAC-SHA256", StringComparison.Ordinal))
                throw PresignedParameterError("X-Amz-Algorithm only supports \"AWS4-HMAC-SHA256\".");

            if (String.IsNullOrEmpty(credential)
                || String.IsNullOrEmpty(signedHeaders)
                || String.IsNullOrEmpty(signature)
                || String.IsNullOrEmpty(amzDate)
                || String.IsNullOrEmpty(expires))
            {
                throw PresignedParameterError("Query-string authentication requires the X-Amz-Algorithm, X-Amz-Credential, X-Amz-Signature, X-Amz-Date, X-Amz-SignedHeaders, and X-Amz-Expires parameters.");
            }

            string[] scope = credential.Split('/');
            if (scope.Length < 5 || String.IsNullOrEmpty(request.AccessKey) || String.IsNullOrEmpty(request.Region))
                throw PresignedParameterError("Error parsing the X-Amz-Credential parameter; expecting \"<access key>/<date>/<region>/<service>/aws4_request\".");

            // The credential scope is <date>/<region>/<service>/aws4_request, as on Amazon S3.
            DateTime signedUtc = ValidateCredentialScope(
                scope[scope.Length - 4], scope[scope.Length - 3], scope[scope.Length - 2], scope[scope.Length - 1], amzDate, false, credential);

            // X-Amz-Expires=0 is a URL that has already expired, which Amazon S3 answers 403 AccessDenied (below).
            if (!Int32.TryParse(expires, NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) || seconds < 0)
                throw PresignedParameterError("X-Amz-Expires must be non-negative.");

            if (seconds > MaxPresignedExpirySeconds)
                throw PresignedParameterError("X-Amz-Expires must be less than a week (in seconds) that is; the given X-Amz-Expires must be less than " + MaxPresignedExpirySeconds.ToString(CultureInfo.InvariantCulture) + " seconds.");

            if (seconds > 0 && (signedUtc - nowUtc).TotalSeconds > PresignedClockSkewSeconds)
            {
                MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeExpired);
                Error notYetValid = new Error(ErrorCode.AccessDenied);
                notYetValid.Message = "Request is not valid yet";
                throw new S3Exception(notYetValid);
            }

            if (seconds == 0 || nowUtc > signedUtc.AddSeconds(seconds))
            {
                MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeExpired);
                Error expired = new Error(ErrorCode.AccessDenied);
                expired.Message = "Request has expired";
                expired.AmzExpires = seconds.ToString(CultureInfo.InvariantCulture);
                expired.Expires = signedUtc.AddSeconds(seconds).ToString(_ExpiryTimeFormat, CultureInfo.InvariantCulture);
                expired.ServerTime = nowUtc.ToString(_ExpiryTimeFormat, CultureInfo.InvariantCulture);
                throw new S3Exception(expired);
            }

            return amzDate;
        }

        /// <summary>
        /// Check a Signature Version 4 credential scope (date/region/service/terminal) and the request date as Amazon S3
        /// does: a yyyyMMdd date, a region of letters, digits, and hyphens, the s3 service, the aws4_request terminal, and a
        /// well-formed date.  A presigned URL's X-Amz-Date must fall on the scope date and a violation is 400
        /// AuthorizationQueryParametersError; a POST form's x-amz-date need not (Amazon S3 accepts another day) and a
        /// violation is 400 InvalidArgument naming the field.  Returns the request date.
        /// </summary>
        /// <exception cref="S3Exception">400 AuthorizationQueryParametersError or InvalidArgument, with Amazon S3's message.</exception>
        internal static DateTime ValidateCredentialScope(string scopeDate, string region, string service, string terminal, string amzDate, bool post, string credential)
        {
            string dateName = post ? "x-amz-date" : "X-Amz-Date";
            Func<string, S3Exception> fail = (message) =>
            {
                if (!post) return PresignedParameterError(message);
                Error error = new Error(ErrorCode.InvalidArgument);
                error.Message = message;
                error.ArgumentName = "x-amz-credential";
                error.ArgumentValue = credential;
                return new S3Exception(error);
            };

            if (!DateTime.TryParseExact(scopeDate, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw fail("Error parsing the X-Amz-Credential parameter; incorrect date format \"" + scopeDate + "\". This date in the credential must be in the format \"yyyyMMdd\".");

            if (!IsValidRegionName(region))
                throw fail("Error parsing the X-Amz-Credential parameter; the region \"" + region + "\" is not a valid region name.");

            // Amazon S3 words a POST form's wrong service without the "Error parsing the X-Amz-Credential parameter;"
            // prefix it gives a presigned URL's.
            if (!String.Equals(service, "s3", StringComparison.Ordinal))
                throw fail((post ? "" : "Error parsing the X-Amz-Credential parameter; ") + "incorrect service \"" + service + "\". This endpoint belongs to \"s3\".");

            if (!String.Equals(terminal, "aws4_request", StringComparison.Ordinal))
                throw fail("Error parsing the X-Amz-Credential parameter; incorrect terminal \"" + terminal + "\". This endpoint uses \"aws4_request\".");

            Func<string, S3Exception> dateFail = (message) =>
            {
                if (!post) return PresignedParameterError(message);
                Error error = new Error(ErrorCode.InvalidArgument);
                error.Message = message;
                error.ArgumentName = "x-amz-date";
                error.ArgumentValue = amzDate ?? "";
                return new S3Exception(error);
            };

            if (String.IsNullOrEmpty(amzDate))
                throw dateFail(dateName + " is required when signing with Signature Version 4.");

            if (!DateTime.TryParseExact(amzDate, Constants.AmazonTimestampFormatCompact, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime signedUtc))
            {
                throw dateFail(dateName + " must be in the ISO8601 Long Format \"yyyyMMdd'T'HHmmss'Z'\".");
            }

            if (!post && !String.Equals(scopeDate, amzDate.Substring(0, 8), StringComparison.Ordinal))
                throw PresignedParameterError("Invalid credential date \"" + scopeDate + "\". This date is not the same as " + dateName + ": \"" + amzDate.Substring(0, 8) + "\".");

            return signedUtc;
        }

        /// <summary>
        /// Whether a well-formed VersioningConfiguration body has a Status element.  True for a body that is not
        /// well-formed XML or has another root element, so deserializing it reports MalformedXML.
        /// </summary>
        internal static bool HasVersioningStatus(string xml)
        {
            if (String.IsNullOrWhiteSpace(xml)) return true;

            try
            {
                System.Xml.XmlReaderSettings settings = new System.Xml.XmlReaderSettings();
                settings.DtdProcessing = System.Xml.DtdProcessing.Prohibit;
                settings.XmlResolver = null;

                using (System.IO.StringReader sr = new System.IO.StringReader(xml.TrimStart('\uFEFF')))
                using (System.Xml.XmlReader reader = System.Xml.XmlReader.Create(sr, settings))
                {
                    System.Xml.Linq.XDocument doc = System.Xml.Linq.XDocument.Load(reader);
                    if (doc.Root == null || doc.Root.Name.LocalName != "VersioningConfiguration") return true;
                    foreach (System.Xml.Linq.XElement child in doc.Root.Elements())
                    {
                        if (child.Name.LocalName == "Status") return true;
                    }

                    return false;
                }
            }
            catch (System.Xml.XmlException)
            {
                return true;
            }
        }

        private static bool IsValidRegionName(string region)
        {
            if (String.IsNullOrEmpty(region) || region.Length > 64) return false;
            foreach (char c in region)
            {
                if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-')) return false;
            }

            return region[0] != '-' && region[region.Length - 1] != '-';
        }

        private static string QueryValue(S3Request request, params string[] keys)
        {
            foreach (string key in keys)
            {
                if (request.QuerystringExists(key)) return request.RetrieveQueryValue(key);
            }

            return null;
        }

        private const string _ExpiryTimeFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

        /// <summary>
        /// Amazon S3 allows one authentication mechanism per request: a presigned URL (Signature Version 4 X-Amz-Algorithm,
        /// X-Amz-Credential or X-Amz-Signature, or Signature Version 2 Signature) that also carries an Authorization header
        /// is refused with 400 InvalidArgument, naming the Authorization header, before any key is looked up.
        /// </summary>
        internal static void RefuseMixedAuthentication(S3Request request)
        {
            if (request == null || String.IsNullOrEmpty(request.Authorization)) return;
            if (!HasQuerystringAny(request,
                "X-Amz-Algorithm", "x-amz-algorithm",
                "X-Amz-Credential", "x-amz-credential",
                "X-Amz-Signature", "x-amz-signature",
                "Signature", "signature"))
            {
                return;
            }

            MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeUnsupported);
            Error error = new Error(ErrorCode.InvalidArgument);
            error.Message = MixedAuthenticationMessage;
            error.ArgumentName = "Authorization";
            error.ArgumentValue = request.Authorization;
            throw new S3Exception(error);
        }

        /// <summary>
        /// The message Amazon S3 sends with 400 InvalidArgument for a request authenticated two ways.
        /// </summary>
        internal const string MixedAuthenticationMessage = "Only one auth mechanism allowed; only the X-Amz-Algorithm query parameter, Signature query string parameter or the Authorization header should be specified";

        private static S3Exception PresignedParameterError(string message)
        {
            MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
            Error error = new Error(ErrorCode.AuthorizationQueryParametersError);
            error.Message = message;
            return new S3Exception(error);
        }

        /// <summary>
        /// Whether the request is a PutObject or UploadPart whose body is framed only by HTTP chunking (not aws-chunked).
        /// </summary>
        internal static bool IsPlainChunkedUpload(S3Request request)
        {
            if (request == null) return false;
            if (!request.TransferChunked || request.AwsChunked) return false;
            return request.RequestType == S3RequestType.ObjectWrite || request.RequestType == S3RequestType.ObjectUploadPart;
        }

        private static readonly string[] _GrantHeaders = new[]
        {
            "x-amz-grant-full-control",
            "x-amz-grant-read",
            "x-amz-grant-read-acp",
            "x-amz-grant-write",
            "x-amz-grant-write-acp"
        };

        /// <summary>
        /// Read the AccessControlPolicy of PutBucketAcl or PutObjectAcl from the decoded body (aws-chunked bodies included),
        /// with Amazon S3's answers for the ways the body and the x-amz-acl and x-amz-grant-* headers combine.
        /// Returns null when the ACL is given by headers.
        /// </summary>
        private AccessControlPolicy ReadAccessControlPolicy(S3Context s3ctx)
        {
            string body = s3ctx.Request.DataAsString;
            bool hasBody = !String.IsNullOrWhiteSpace(body);
            bool canned = s3ctx.Request.HeaderExists("x-amz-acl");
            bool grants = false;
            foreach (string header in _GrantHeaders)
            {
                if (s3ctx.Request.HeaderExists(header))
                {
                    grants = true;
                    break;
                }
            }

            if (!hasBody && !canned && !grants)
            {
                Error missing = new Error(ErrorCode.MissingSecurityHeader);
                missing.Message = "Your request was missing a required header";
                missing.MissingHeaderName = "x-amz-acl";
                throw new S3Exception(missing);
            }

            if (canned && grants)
            {
                Error both = new Error(ErrorCode.InvalidRequest);
                both.Message = "Specifying both Canned ACLs and Header Grants is not allowed";
                throw new S3Exception(both);
            }

            if (hasBody && (canned || grants))
            {
                Error unexpected = new Error(ErrorCode.UnexpectedContent);
                unexpected.Message = "This request does not support content";
                throw new S3Exception(unexpected);
            }

            if (!hasBody) return null;

            AccessControlPolicy policy;
            try
            {
                policy = SerializationHelper.DeserializeXml<AccessControlPolicy>(body);
            }
            catch (InvalidOperationException ioe)
            {
                _Settings.Logger?.Invoke(_Header + "XML exception: " + Environment.NewLine + ioe.ToString());
                throw new S3Exception(new Error(ErrorCode.MalformedACLError), ioe);
            }

            // Amazon S3 requires the Owner element.
            if (policy == null || policy.Owner == null) throw new S3Exception(new Error(ErrorCode.MalformedACLError));
            return policy;
        }

        /// <summary>
        /// Read and check the LifecycleConfiguration of PutBucketLifecycleConfiguration from the decoded body.
        /// </summary>
        private LifecycleConfiguration ReadLifecycleConfiguration(S3Context s3ctx)
        {
            string minimumSize = s3ctx.Request.HeaderExists(Constants.HeaderTransitionDefaultMinimumObjectSize)
                ? (s3ctx.Request.RetrieveHeaderValue(Constants.HeaderTransitionDefaultMinimumObjectSize) ?? "")
                : null;

            if (minimumSize != null && minimumSize != "all_storage_classes_128K" && minimumSize != "varies_by_storage_class")
            {
                Error invalid = new Error(ErrorCode.InvalidRequest);
                invalid.Message = "Invalid TransitionDefaultMinimumObjectSize found: " + minimumSize;
                throw new S3Exception(invalid);
            }

            string body = s3ctx.Request.DataAsString;
            if (String.IsNullOrWhiteSpace(body)) throw new S3Exception(new Error(ErrorCode.MissingRequestBodyError));

            LifecycleConfiguration lifecycle;
            try
            {
                lifecycle = SerializationHelper.DeserializeXml<LifecycleConfiguration>(body);
            }
            catch (InvalidOperationException ioe)
            {
                _Settings.Logger?.Invoke(_Header + "XML exception: " + Environment.NewLine + ioe.ToString());
                throw new S3Exception(new Error(ErrorCode.MalformedXML), ioe);
            }

            if (lifecycle == null) throw new S3Exception(new Error(ErrorCode.MalformedXML));
            lifecycle.Validate();
            lifecycle.TransitionDefaultMinimumObjectSize = minimumSize;
            return lifecycle;
        }

        private static bool HasAuthenticationMaterial(S3Context s3ctx)
        {
            if (s3ctx == null || s3ctx.Request == null) return false;

            S3Request request = s3ctx.Request;
            if (!String.IsNullOrEmpty(request.Authorization)) return true;
            if (!String.IsNullOrEmpty(request.AccessKey)) return true;
            if (!String.IsNullOrEmpty(request.Signature)) return true;
            if (!String.IsNullOrEmpty(request.Expires)) return true;

            if (HasQuerystringAny(request,
                "X-Amz-Algorithm",
                "X-Amz-Credential",
                "X-Amz-Date",
                "X-Amz-Expires",
                "X-Amz-Security-Token",
                "X-Amz-Signature",
                "X-Amz-SignedHeaders"))
            {
                return true;
            }

            if (HasQuerystringAny(request,
                "x-amz-algorithm",
                "x-amz-credential",
                "x-amz-date",
                "x-amz-expires",
                "x-amz-security-token",
                "x-amz-signature",
                "x-amz-signedheaders"))
            {
                return true;
            }

            return false;
        }

        private static bool HasQuerystringAny(S3Request request, params string[] keys)
        {
            if (request == null || keys == null) return false;

            foreach (string key in keys)
            {
                if (String.IsNullOrEmpty(key)) continue;
                if (request.QuerystringExists(key)) return true;
            }

            return false;
        }

        private void ValidateV2HeaderSignature(S3Context s3ctx, string secretKey)
        {
            string sigFullUrl = GetSignatureFullUrl(s3ctx);
            string bucketName = GetExplicitBucketName(s3ctx);

            using (V2SignatureResult result = new V2SignatureResult(
                s3ctx.Http.Request.Method.ToString().ToUpper(),
                sigFullUrl,
                s3ctx.Request.AccessKey,
                secretKey,
                s3ctx.Http.Request.Headers,
                bucketName))
            {
                string expected = V2SignatureOverDecodedSubresources(result.StringToSign, result.CanonicalizedResource, secretKey) ?? result.Signature;
                if (!SignaturesMatch(expected, s3ctx.Request.Signature)
                    && !SignaturesMatch(V2BucketSignatureWithSlash(result.StringToSign, result.CanonicalizedResource, secretKey), s3ctx.Request.Signature))
                {
                    _Settings.Logger?.Invoke(_Header + "invalid v2 signature '" + s3ctx.Request.Signature + "'");
                    MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
                    throw new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch));
                }
            }
        }

        private void ValidateV2SignedUrl(S3Context s3ctx, string secretKey)
        {
            if (!Int64.TryParse(s3ctx.Request.Expires, out long expires))
            {
                _Settings.Logger?.Invoke(_Header + "invalid v2 signed URL expiration '" + s3ctx.Request.Expires + "'");
                MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeExpired);
                throw new S3Exception(new Error(ErrorCode.AccessDenied));
            }

            DateTimeOffset nowV2 = DateTimeOffset.UtcNow;
            if (expires < nowV2.ToUnixTimeSeconds())
            {
                _Settings.Logger?.Invoke(_Header + "expired v2 signed URL expiration '" + s3ctx.Request.Expires + "'");
                MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeExpired);
                Error expired = new Error(ErrorCode.AccessDenied);
                expired.Message = "Request has expired";
                if (expires >= -62135596800L && expires <= 253402300799L)
                    expired.Expires = DateTimeOffset.FromUnixTimeSeconds(expires).UtcDateTime.ToString(_ExpiryTimeFormat, CultureInfo.InvariantCulture);
                expired.ServerTime = nowV2.UtcDateTime.ToString(_ExpiryTimeFormat, CultureInfo.InvariantCulture);
                throw new S3Exception(expired);
            }

            string sigFullUrl = GetSignatureFullUrl(s3ctx);
            string unsignedUrl = RemoveQueryParameters(sigFullUrl, "AWSAccessKeyId", "awsaccesskeyid", "Expires", "expires", "Signature", "signature");
            string bucketName = GetExplicitBucketName(s3ctx);

            using (V2SignedUrlResult result = new V2SignedUrlResult(
                s3ctx.Http.Request.Method.ToString().ToUpper(),
                unsignedUrl,
                s3ctx.Request.AccessKey,
                secretKey,
                expires,
                s3ctx.Http.Request.Headers,
                bucketName))
            {
                string expected = V2SignatureOverDecodedSubresources(result.StringToSign, result.CanonicalizedResource, secretKey) ?? result.Signature;
                if (!SignaturesMatch(expected, s3ctx.Request.Signature)
                    && !SignaturesMatch(V2BucketSignatureWithSlash(result.StringToSign, result.CanonicalizedResource, secretKey), s3ctx.Request.Signature))
                {
                    _Settings.Logger?.Invoke(_Header + "invalid v2 signed URL signature '" + s3ctx.Request.Signature + "'");
                    MarkSignatureOutcome(S3ServerTelemetryNames.OutcomeMismatch);
                    throw new S3Exception(new Error(ErrorCode.SignatureDoesNotMatch));
                }
            }
        }

        /// <summary>
        /// Amazon S3 signs the values of the subresources in a Signature Version 2 canonical resource (for example
        /// response-content-disposition) URL-decoded, as clients send them before encoding; a signature over the encoded
        /// values is rejected.  The signature generator keeps the values as they appear in the URL, so the resource is
        /// rebuilt with decoded values and signed here.  Returns null when there is nothing to change.
        /// </summary>
        internal static string V2SignatureOverDecodedSubresources(string stringToSign, string canonicalizedResource, string secretKey)
        {
            if (String.IsNullOrEmpty(stringToSign) || String.IsNullOrEmpty(canonicalizedResource) || secretKey == null) return null;
            if (!stringToSign.EndsWith(canonicalizedResource, StringComparison.Ordinal)) return null;

            int queryStart = canonicalizedResource.IndexOf('?');
            if (queryStart < 0) return null;

            string decodedResource = canonicalizedResource.Substring(0, queryStart + 1) + DecodeSubresourceValues(canonicalizedResource.Substring(queryStart + 1));
            if (String.Equals(decodedResource, canonicalizedResource, StringComparison.Ordinal)) return null;

            string decodedStringToSign = stringToSign.Substring(0, stringToSign.Length - canonicalizedResource.Length) + decodedResource;
            using (HMACSHA1 hmac = new HMACSHA1(Encoding.UTF8.GetBytes(secretKey)))
            {
                return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(decodedStringToSign)));
            }
        }

        /// <summary>
        /// The Signature Version 2 signature of a request for a bucket (path-style, "/bucket") with the canonical resource
        /// "/bucket/".  Some clients, botocore (boto3 and the AWS CLI) among them, request "/bucket" and sign "/bucket/", the
        /// canonical form of a bucket in Amazon S3's documentation.  Both name the same bucket, so either signature is
        /// accepted.  Returns null when the resource is not a bucket without a trailing slash.
        /// </summary>
        internal static string V2BucketSignatureWithSlash(string stringToSign, string canonicalizedResource, string secretKey)
        {
            if (String.IsNullOrEmpty(stringToSign) || String.IsNullOrEmpty(canonicalizedResource) || secretKey == null) return null;
            if (!stringToSign.EndsWith(canonicalizedResource, StringComparison.Ordinal)) return null;

            int queryStart = canonicalizedResource.IndexOf('?');
            string path = queryStart < 0 ? canonicalizedResource : canonicalizedResource.Substring(0, queryStart);
            if (path.Length < 2 || path[0] != '/' || path.IndexOf('/', 1) >= 0) return null;

            string query = queryStart < 0 ? "" : "?" + DecodeSubresourceValues(canonicalizedResource.Substring(queryStart + 1));
            string withSlash = stringToSign.Substring(0, stringToSign.Length - canonicalizedResource.Length) + path + "/" + query;
            using (HMACSHA1 hmac = new HMACSHA1(Encoding.UTF8.GetBytes(secretKey)))
            {
                return Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(withSlash)));
            }
        }

        private static string DecodeSubresourceValues(string query)
        {
            string[] parts = query.Split('&');
            for (int i = 0; i < parts.Length; i++)
            {
                int equals = parts[i].IndexOf('=');
                if (equals < 0) continue;

                string value = parts[i].Substring(equals + 1);
                string decoded;
                try
                {
                    decoded = Uri.UnescapeDataString(value);
                }
                catch (UriFormatException)
                {
                    decoded = value;
                }

                parts[i] = parts[i].Substring(0, equals + 1) + decoded;
            }

            return String.Join("&", parts);
        }

        private static string GetSignatureFullUrl(S3Context s3ctx)
        {
            string sigFullUrl = s3ctx.Http.Request.Url.Full;
            if (!String.IsNullOrEmpty(sigFullUrl) && !Uri.TryCreate(sigFullUrl, UriKind.Absolute, out _))
            {
                string hostHeader = s3ctx.Request.Host;
                if (!String.IsNullOrEmpty(hostHeader))
                {
                    string hostValue = hostHeader.Contains(":") ? hostHeader.Split(':')[0] : hostHeader;
                    sigFullUrl = S3Request.ReplaceWildcardHostname(sigFullUrl, hostValue);
                }
            }

            return sigFullUrl;
        }

        private static string GetExplicitBucketName(S3Context s3ctx)
        {
            if (s3ctx.Request.RequestStyle == S3RequestStyle.VirtualHostedStyle)
                return s3ctx.Request.Bucket;

            return null;
        }

        private static string RemoveQueryParameters(string fullUrl, params string[] parameterNames)
        {
            if (String.IsNullOrEmpty(fullUrl)) return fullUrl;
            if (parameterNames == null || parameterNames.Length < 1) return fullUrl;

            int queryStart = fullUrl.IndexOf('?');
            if (queryStart < 0) return fullUrl;

            string prefix = fullUrl.Substring(0, queryStart);
            string queryAndFragment = fullUrl.Substring(queryStart + 1);
            string fragment = null;

            int fragmentStart = queryAndFragment.IndexOf('#');
            if (fragmentStart >= 0)
            {
                fragment = queryAndFragment.Substring(fragmentStart);
                queryAndFragment = queryAndFragment.Substring(0, fragmentStart);
            }

            List<string> retained = new List<string>();
            string[] elements = queryAndFragment.Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries);

            foreach (string element in elements)
            {
                string key = element;
                int equalsIndex = element.IndexOf('=');
                if (equalsIndex >= 0)
                    key = element.Substring(0, equalsIndex);

                string decodedKey = Uri.UnescapeDataString(key.Replace("+", "%20"));
                bool remove = false;

                foreach (string parameterName in parameterNames)
                {
                    if (String.Equals(decodedKey, parameterName, StringComparison.OrdinalIgnoreCase))
                    {
                        remove = true;
                        break;
                    }
                }

                if (!remove)
                    retained.Add(element);
            }

            string result = prefix;
            if (retained.Count > 0)
                result += "?" + String.Join("&", retained);

            if (!String.IsNullOrEmpty(fragment))
                result += fragment;

            return result;
        }

        private static bool SignaturesMatch(string expected, string provided)
        {
            if (expected == null || provided == null) return false;

            byte[] expectedBytes = Encoding.UTF8.GetBytes(expected);
            byte[] providedBytes = Encoding.UTF8.GetBytes(provided);
            return CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes);
        }

        #endregion
    }
}
