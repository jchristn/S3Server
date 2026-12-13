namespace S3ServerLibrary
{
    using S3ServerLibrary.S3Objects;
    using System;
    using System.Collections.Specialized;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Text.Json.Serialization;
    using System.Threading.Tasks;
    using WatsonWebserver.Core;

    /// <summary>
    /// S3 response.  On a request S3Server handles, every Send first reads and discards whatever part of an HTTP/1.1
    /// request body is still unread, up to OperationLimitsSettings.UnreadBodyDrainMaxBytes and UnreadBodyDrainTimeoutMs,
    /// so a client still writing its body receives the response rather than a connection reset.
    /// </summary>
    public class S3Response
    {
        #region Public-Members

        /// <summary>
        /// The HTTP status code to return to the requestor (client).
        /// </summary>
        public int StatusCode
        {
            get
            {
                return _HttpResponse.StatusCode;
            }
            set
            {
                _HttpResponse.StatusCode = value;
            }
        }

        /// <summary>
        /// User-supplied headers to include in the response.
        /// </summary>
        public NameValueCollection Headers
        {
            get
            {
                return _HttpResponse.Headers;
            }
            set
            {
                if (value == null) _HttpResponse.Headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);
                else _HttpResponse.Headers = value;
            }
        }

        /// <summary>
        /// User-supplied content-type to include in the response.
        /// </summary>
        public string ContentType
        {
            get
            {
                return _HttpResponse.ContentType;
            }
            set
            {
                _HttpResponse.ContentType = value;
            }
        }

        /// <summary>
        /// The length of the data in the response stream.  This value must be set before assigning the stream.
        /// </summary>
        public long ContentLength
        {
            get
            {
                return _HttpResponse.ContentLength;
            }
            set
            {
                if (value < 0) throw new ArgumentException("Content length must be zero or greater.");
                _HttpResponse.ContentLength = value;
            }
        }

        /// <summary>
        /// Enable or disable chunked transfer-encoding.
        /// By default this parameter is set to the value of Chunked in the S3Request object.
        /// If Chunked is false, use Send() APIs.
        /// If Chunked is true, use SendChunk() or SendFinalChunk() APIs.
        /// The Send(ErrorCode) API is valid for both conditions.
        /// </summary>
        public bool ChunkedTransfer
        {
            get
            {
                return _HttpResponse.ChunkedTransfer;
            }
            set
            {
                _HttpResponse.ChunkedTransfer = value;
            }
        }

        /// <summary>
        /// The data to return to the requestor.  Set ContentLength before assigning the stream.
        /// </summary>
        [JsonIgnore]
        public Stream Data
        {
            get
            {
                return _HttpResponse.Data;
            }
        }

        /// <summary>
        /// Data stream as a string.  Fully reads the data stream.
        /// </summary>
        [JsonIgnore]
        public string DataAsString
        {
            get
            {
                return _HttpResponse.DataAsString;
            }
        }

        /// <summary>
        /// Data stream as a byte array.  Fully reads the data stream.
        /// </summary>
        [JsonIgnore]
        public byte[] DataAsBytes
        {
            get
            {
                return _HttpResponse.DataAsBytes;
            }
        }

        #endregion

        #region Private-Members

        private HttpResponseBase _HttpResponse = null;
        private S3Request _S3Request = null;
        private Stream _RequestData = null;
        private bool _IsHead = false;
        private bool _Drained = false;

        #endregion

        #region Internal-Members

        /// <summary>
        /// Most bytes of an unread request body to discard before sending (OperationLimitsSettings.UnreadBodyDrainMaxBytes).
        /// 0 disables.  S3Server sets it; a response built outside S3Server does not drain.
        /// </summary>
        internal long UnreadBodyDrainMaxBytes { get; set; } = 0;

        /// <summary>
        /// Longest time to spend discarding an unread request body (OperationLimitsSettings.UnreadBodyDrainTimeoutMs).
        /// </summary>
        internal int UnreadBodyDrainTimeoutMs { get; set; } = 0;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public S3Response()
        {

        }

        /// <summary>
        /// Instantiate the object without supplying a stream.  Useful for HEAD responses.
        /// </summary>
        /// <param name="ctx">S3 context.</param>
        public S3Response(S3Context ctx)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));

            _HttpResponse = ctx.Http.Response;
            _S3Request = ctx.Request;
            _RequestData = ctx.Http.Request?.Data;
            _IsHead = ctx.Http != null && ctx.Http.Request != null && ctx.Http.Request.Method == HttpMethod.HEAD;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Send the response with no data to the requestor and close the connection.
        /// </summary>
        /// <returns>True if successful.</returns>
        public async Task<bool> Send()
        {
            if (ChunkedTransfer) throw new IOException("Responses with chunked transfer-encoding enabled require use of SendChunk() and SendFinalChunk().");

            if (ContentLength > 0) _HttpResponse.ContentLength = ContentLength;

            SetResponseHeaders();

            return await SendToClient().ConfigureAwait(false);
        }

        /// <summary>
        /// Send the response with the supplied data to the requestor and close the connection.
        /// </summary>
        /// <param name="data">Data.</param>
        /// <returns>True if successful.</returns>
        public async Task<bool> Send(string data)
        {
            if (ChunkedTransfer) throw new IOException("Responses with chunked transfer-encoding enabled require use of SendChunk() and SendFinalChunk().");

            byte[] bytes = Array.Empty<byte>();
            if (!String.IsNullOrEmpty(data))
            {
                bytes = Encoding.UTF8.GetBytes(data);
                ContentLength = bytes.Length;
            }
            else
            {
                ContentLength = 0;
            }

            SetResponseHeaders();

            return await SendToClient(bytes).ConfigureAwait(false);
        }

        /// <summary>
        /// Send the response with the supplied data to the requestor and close the connection.
        /// </summary>
        /// <param name="data">Data.</param>
        /// <returns>True if successful.</returns>
        public async Task<bool> Send(byte[] data)
        {
            if (ChunkedTransfer) throw new IOException("Responses with chunked transfer-encoding enabled require use of SendChunk() and SendFinalChunk().");

            ContentLength = 0;

            using (MemoryStream ms = new MemoryStream())
            {
                if (data != null && data.Length > 0)
                {
                    ms.Write(data, 0, data.Length);
                    ContentLength = data.Length;
                }

                ms.Seek(0, SeekOrigin.Begin);

                SetResponseHeaders();

                return await SendToClient(ContentLength, ms).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Send the response with the supplied stream to the requestor and close the connection.
        /// The stream is always disposed, including when the content length is zero, sending fails, or the requestor disconnects.
        /// </summary>
        /// <param name="contentLength">Content length.</param>
        /// <param name="stream">Stream containing data.  Disposed by this method, unless it is the request body stream.</param>
        /// <returns>True if successful.</returns>
        public async Task<bool> Send(long contentLength, Stream stream)
        {
            try
            {
                if (ChunkedTransfer) throw new IOException("Responses with chunked transfer-encoding enabled require use of SendChunk() and SendFinalChunk().");

                ContentLength = contentLength;

                SetResponseHeaders();

                if (stream != null && ContentLength > 0)
                {
                    return await SendToClient(ContentLength, stream).ConfigureAwait(false);
                }
                else
                {
                    return await SendToClient().ConfigureAwait(false);
                }
            }
            finally
            {
                // Watson disposes the streams it is given, but not one that never reaches it, such as for a zero-byte
                // object.  Applications release locks and file handles on disposal, so do it however the send ends;
                // disposing a stream twice is harmless.  The request body stream belongs to the connection.
                if (stream != null && !ReferenceEquals(stream, _RequestData)) stream.Dispose();
            }
        }

        /// <summary>
        /// Send an error response to the requestor and close the connection.
        /// An error with code NotModified is sent as HTTP 304 with headers only (no body and no Content-Type), as Amazon S3 does;
        /// headers already added to Headers (for example ETag and Last-Modified) are preserved.
        /// </summary>
        /// <param name="error">Error.  Cannot be null.</param>
        /// <returns>True if successful.</returns>
        /// <exception cref="ArgumentNullException">Thrown if error is null.</exception>
        public async Task<bool> Send(Error error)
        {
            if (error == null) throw new ArgumentNullException(nameof(error));

            RequestTelemetry.Current?.MarkResponseError(error);

            ChunkedTransfer = false;
            if (error.Code == ErrorCode.NotModified && String.IsNullOrEmpty(error.CustomCode)) return await SendNotModified().ConfigureAwait(false);

            PopulateErrorIdentifiers(error);

            if (_IsHead)
            {
                // A HEAD response never carries a body; Amazon S3 sends only the status and headers.
                StatusCode = error.HttpStatusCode;
                ContentType = Constants.ContentTypeXml;
                _HttpResponse.ContentLength = 0;
                SetResponseHeaders();
                return await SendToClient().ConfigureAwait(false);
            }

            byte[] bytes = Encoding.UTF8.GetBytes(SerializationHelper.SerializeXml(error));

            using (MemoryStream ms = new MemoryStream(bytes))
            {
                ms.Seek(0, SeekOrigin.Begin);

                ContentLength = bytes.Length;
                StatusCode = error.HttpStatusCode;
                ContentType = Constants.ContentTypeXml;

                SetResponseHeaders();

                return await SendToClient(ContentLength, ms).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Send an error response to the requestor and close the connection.
        /// ErrorCode.NotModified is sent as HTTP 304 with headers only (no body and no Content-Type), as Amazon S3 does.
        /// </summary>
        /// <param name="error">ErrorCode.</param>
        /// <returns>True if successful.</returns>
        public async Task<bool> Send(ErrorCode error)
        {
            return await Send(new Error(error)).ConfigureAwait(false);
        }

        /// <summary>
        /// Send a chunk of data using chunked transfer-encoding to the requestor.
        /// </summary>
        /// <param name="data">Chunk of data.</param>
        /// <param name="isFinal">Boolean indicating if the chunk is the final chunk.</param>
        /// <returns>True if successful.</returns>
        public async Task<bool> SendChunk(byte[] data, bool isFinal)
        {
            if (!ChunkedTransfer) throw new IOException("Responses with chunked transfer-encoding disabled require use of Send().");

            SetResponseHeaders();

            if (data == null) data = Array.Empty<byte>();
            return await _HttpResponse.SendChunk(data, isFinal).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private async Task<bool> SendToClient()
        {
            await DrainUnreadRequestBodyAsync().ConfigureAwait(false);

            using (TelemetryStage stage = RequestTelemetry.StartCurrentStage(S3ServerTelemetryNames.StageSend))
            {
                try
                {
                    return await _HttpResponse.Send().ConfigureAwait(false);
                }
                catch (Exception e) when (TelemetryStage.Fail(stage, e))
                {
                    throw;
                }
            }
        }

        private async Task<bool> SendToClient(byte[] data)
        {
            await DrainUnreadRequestBodyAsync().ConfigureAwait(false);

            using (TelemetryStage stage = RequestTelemetry.StartCurrentStage(S3ServerTelemetryNames.StageSend))
            {
                try
                {
                    return await _HttpResponse.Send(data).ConfigureAwait(false);
                }
                catch (Exception e) when (TelemetryStage.Fail(stage, e))
                {
                    throw;
                }
            }
        }

        private async Task<bool> SendToClient(long contentLength, Stream stream)
        {
            // A response that echoes the request body reads the body itself.
            if (stream != null && (ReferenceEquals(stream, _RequestData) || (_S3Request != null && ReferenceEquals(stream, _S3Request.Data))))
                _Drained = true;

            await DrainUnreadRequestBodyAsync().ConfigureAwait(false);

            using (TelemetryStage stage = RequestTelemetry.StartCurrentStage(S3ServerTelemetryNames.StageSend))
            {
                try
                {
                    return await _HttpResponse.Send(contentLength, stream).ConfigureAwait(false);
                }
                catch (Exception e) when (TelemetryStage.Fail(stage, e))
                {
                    throw;
                }
            }
        }

        private async Task DrainUnreadRequestBodyAsync()
        {
            // An HTTP/1.1 connection is closed after a response sent before the request body was read; the client would
            // see a TCP reset instead of this response if unread bytes were left on the socket.
            if (_Drained || _S3Request == null || UnreadBodyDrainMaxBytes < 1 || UnreadBodyDrainTimeoutMs < 1) return;
            _Drained = true;
            await _S3Request.DrainUnreadBodyAsync(UnreadBodyDrainMaxBytes, UnreadBodyDrainTimeoutMs).ConfigureAwait(false);
        }

        private void SetResponseHeaders()
        {
            if (Headers == null) Headers = new NameValueCollection(StringComparer.InvariantCultureIgnoreCase);

            if (Headers.Get("Server") == null)
                Headers.Add("Server", "AmazonS3");

            if (Headers.Get("Date") != null) Headers.Remove("Date");

            Headers.Add("Date", DateTime.UtcNow.ToString(Constants.AmazonTimestampFormatVerbose, CultureInfo.InvariantCulture));
        }

        private async Task<bool> SendNotModified()
        {
            StatusCode = 304;
            ContentType = null;
            _HttpResponse.ContentLength = 0;

            if (Headers != null && Headers.Get("Content-Type") != null) Headers.Remove("Content-Type");

            SetResponseHeaders();

            return await SendToClient().ConfigureAwait(false);
        }

        private void PopulateErrorIdentifiers(Error error)
        {
            if (error == null || _S3Request == null) return;

            if (String.IsNullOrEmpty(error.RequestId))
                error.RequestId = _S3Request.RequestId;

            if (String.IsNullOrEmpty(error.HostId))
                error.HostId = _S3Request.TraceId;

            // Amazon S3 names the missing or invalid resource in these error bodies.
            if (error.Code == ErrorCode.NoSuchKey && String.IsNullOrEmpty(error.Key))
                error.Key = _S3Request.Key;

            if (error.Code == ErrorCode.OwnershipControlsNotFoundError && String.IsNullOrEmpty(error.BucketName))
                error.BucketName = _S3Request.Bucket;

            if ((error.Code == ErrorCode.NoSuchLifecycleConfiguration
                || error.Code == ErrorCode.NoSuchTagSet
                || error.Code == ErrorCode.NoSuchTagSetError)
                && String.IsNullOrEmpty(error.CustomCode)
                && String.IsNullOrEmpty(error.BucketName))
                error.BucketName = _S3Request.Bucket;

            if (error.Code == ErrorCode.NoSuchBucket && String.IsNullOrEmpty(error.BucketName))
                error.BucketName = _S3Request.Bucket;

            if (error.Code == ErrorCode.NoSuchUpload && String.IsNullOrEmpty(error.UploadId))
                error.UploadId = _S3Request.UploadId;

            if (error.Code == ErrorCode.InvalidRange && String.IsNullOrEmpty(error.RangeRequested) && _S3Request.HeaderExists("range"))
                error.RangeRequested = _S3Request.RetrieveHeaderValue("range");

            if (error.Code == ErrorCode.InvalidPartNumber && error.PartNumberRequested == null)
                error.PartNumberRequested = _S3Request.RequestedPartNumber;
        }

        #endregion
    }
}
