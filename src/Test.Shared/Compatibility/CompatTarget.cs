namespace Test.Shared.Compatibility
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Net.Http.Headers;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// An S3 endpoint the compatibility scenarios run against: Amazon S3 or an S3Server instance.
    /// Every object the scenarios create lives under Prefix, and cleanup removes only objects under Prefix,
    /// so existing data in the bucket is never modified.
    /// A target refuses to send a bucket-level write (PUT or DELETE on the bucket, which covers CreateBucket, DeleteBucket,
    /// and every bucket configuration such as ?versioning, ?acl, ?policy, or ?lifecycle) unless its bucket was created by
    /// this run (see CreateScratchBucketAsync), so a scenario cannot change the configuration of a bucket it was given.
    /// </summary>
    public class CompatTarget : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Endpoint, for example https://s3.us-west-1.amazonaws.com or http://127.0.0.1:8000.  Path-style requests are used.
        /// </summary>
        public string Endpoint { get; private set; }

        /// <summary>
        /// Bucket.
        /// </summary>
        public string Bucket { get; private set; }

        /// <summary>
        /// Region used for signing.
        /// </summary>
        public string Region { get; private set; }

        /// <summary>
        /// Key prefix for every object the scenarios create.  Ends with '/'.
        /// </summary>
        public string Prefix { get; private set; }

        /// <summary>
        /// True when the target is Amazon S3.
        /// </summary>
        public bool IsAmazon { get; private set; }

        /// <summary>
        /// True when this run created the bucket (CreateScratchBucketAsync) and deletes it afterward.  Only such a target
        /// sends bucket-level writes.
        /// </summary>
        public bool OwnsBucket { get; private set; } = false;

        /// <summary>
        /// True to run the scenarios that write bucket configuration against Amazon S3.  Even then they run only in a
        /// scratch bucket the run creates and deletes, never in Bucket.  Has no effect on other targets, where those
        /// scenarios always run in a scratch bucket.  Default false.
        /// </summary>
        public bool AllowBucketConfigWrites { get; set; } = false;

        #endregion

        #region Private-Members

        private string _AccessKey;
        private string _SecretKey;
        private HttpClient _Client;
        private HttpClient _NoRedirectClient;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="endpoint">Endpoint without a trailing slash.</param>
        /// <param name="bucket">Bucket.</param>
        /// <param name="region">Region.</param>
        /// <param name="accessKey">Access key.</param>
        /// <param name="secretKey">Secret key.</param>
        /// <param name="isAmazon">True when the target is Amazon S3.</param>
        /// <param name="prefix">Key prefix; null generates a unique s3server-compat-* prefix.</param>
        public CompatTarget(string endpoint, string bucket, string region, string accessKey, string secretKey, bool isAmazon, string prefix = null)
        {
            if (String.IsNullOrEmpty(endpoint)) throw new ArgumentNullException(nameof(endpoint));
            if (String.IsNullOrEmpty(bucket)) throw new ArgumentNullException(nameof(bucket));

            Endpoint = endpoint.TrimEnd('/');
            Bucket = bucket;
            Region = region ?? "us-west-1";
            _AccessKey = accessKey;
            _SecretKey = secretKey;
            IsAmazon = isAmazon;
            Prefix = prefix ?? ("s3server-compat-" + Guid.NewGuid().ToString("N").Substring(0, 10) + "/");
            if (!Prefix.EndsWith("/", StringComparison.Ordinal)) Prefix += "/";

            _Client = new HttpClient();
            _Client.Timeout = TimeSpan.FromSeconds(30);
            _NoRedirectClient = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            _NoRedirectClient.Timeout = TimeSpan.FromSeconds(30);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Full key for a scenario object.
        /// </summary>
        /// <param name="name">Name under the prefix.</param>
        /// <returns>Key.</returns>
        public string Key(string name)
        {
            return Prefix + name;
        }

        /// <summary>
        /// Build a query list from alternating names and values.  A null value sends an empty value.
        /// </summary>
        /// <param name="nameValues">Alternating names and values.</param>
        /// <returns>Query pairs.</returns>
        public static List<KeyValuePair<string, string>> Query(params string[] nameValues)
        {
            List<KeyValuePair<string, string>> ret = new List<KeyValuePair<string, string>>();
            for (int i = 0; i + 1 < nameValues.Length; i += 2) ret.Add(new KeyValuePair<string, string>(nameValues[i], nameValues[i + 1]));
            if (nameValues.Length % 2 == 1) ret.Add(new KeyValuePair<string, string>(nameValues[nameValues.Length - 1], null));
            return ret;
        }

        /// <summary>
        /// Send a signed request.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="key">Object key, or null for a bucket request.</param>
        /// <param name="query">Query pairs, or null.</param>
        /// <param name="headers">Additional headers, or null.  Content-Type and Content-MD5 are applied to the content.</param>
        /// <param name="body">Body, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response.</returns>
        public async Task<CompatResponse> SendAsync(
            HttpMethod method,
            string key,
            List<KeyValuePair<string, string>> query = null,
            Dictionary<string, string> headers = null,
            byte[] body = null,
            CancellationToken token = default)
        {
            EnsureBucketWriteAllowed(method, key, query);

            string path = "/" + Bucket + (key != null ? "/" + SigV4Signer.UriEncode(key, true) : "");
            string qs = SigV4Signer.CanonicalQuery(query);
            string url = Endpoint + path + (qs.Length > 0 ? "?" + qs : "");

            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                bool hasBody = body != null || method == HttpMethod.Put || method == HttpMethod.Post;
                if (hasBody)
                {
                    request.Content = new ByteArrayContent(body ?? Array.Empty<byte>());
                    request.Content.Headers.ContentType = null;
                }

                if (headers != null)
                {
                    foreach (KeyValuePair<string, string> h in headers)
                    {
                        if (h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) && request.Content != null)
                            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(h.Value);
                        else if (h.Key.Equals("Content-MD5", StringComparison.OrdinalIgnoreCase) && request.Content != null)
                            request.Content.Headers.TryAddWithoutValidation("Content-MD5", h.Value);
                        else
                            request.Headers.TryAddWithoutValidation(h.Key, h.Value);
                    }
                }

                SigV4Signer.Sign(request, body, _AccessKey, _SecretKey, Region, DateTime.UtcNow);

                using (HttpResponseMessage response = await _Client.SendAsync(request, token).ConfigureAwait(false))
                {
                    Dictionary<string, string> captured = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (KeyValuePair<string, IEnumerable<string>> h in response.Headers) captured[h.Key] = String.Join(", ", h.Value);
                    foreach (KeyValuePair<string, IEnumerable<string>> h in response.Content.Headers) captured[h.Key] = String.Join(", ", h.Value);

                    byte[] responseBody = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                    return new CompatResponse((int)response.StatusCode, captured, responseBody);
                }
            }
        }

        /// <summary>
        /// Send a GET for an object with a Signature Version 4 presigned URL.  The credential scope can be malformed, and an
        /// Authorization header can be added to send two auth mechanisms at once.
        /// </summary>
        /// <param name="key">Object key.</param>
        /// <param name="service">Credential scope service.</param>
        /// <param name="terminal">Credential scope terminal.</param>
        /// <param name="scopeDate">Credential scope date, or null for today's.</param>
        /// <param name="authorization">Authorization header to add, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="expiresSeconds">X-Amz-Expires.</param>
        /// <returns>Response.</returns>
        public async Task<CompatResponse> GetPresignedAsync(string key, string service = "s3", string terminal = "aws4_request", string scopeDate = null, string authorization = null, CancellationToken token = default, int expiresSeconds = 300)
        {
            string url = SigV4Signer.Presign("GET", Endpoint + "/" + Bucket + "/" + SigV4Signer.UriEncode(key, true), _AccessKey, _SecretKey, Region, DateTime.UtcNow, expiresSeconds, service, terminal, scopeDate);
            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                if (authorization != null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
                return await Capture(_Client, request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// The access key, for building Authorization headers in scenarios.
        /// </summary>
        public string AccessKey
        {
            get
            {
                return _AccessKey;
            }
        }

        /// <summary>
        /// Send a signed request to the service endpoint (path "/"), for example ListBuckets.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="query">Query pairs, or null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response.</returns>
        public async Task<CompatResponse> SendServiceAsync(HttpMethod method, List<KeyValuePair<string, string>> query = null, CancellationToken token = default)
        {
            if (method != HttpMethod.Get && method != HttpMethod.Head)
                throw new InvalidOperationException("Refusing to send " + method + " to the service endpoint: the compatibility scenarios only read it.");

            string qs = SigV4Signer.CanonicalQuery(query);
            using (HttpRequestMessage request = new HttpRequestMessage(method, Endpoint + "/" + (qs.Length > 0 ? "?" + qs : "")))
            {
                SigV4Signer.Sign(request, null, _AccessKey, _SecretKey, Region, DateTime.UtcNow);
                return await Capture(_Client, request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Send a signed object request whose x-amz-content-sha256 is a given value (for example the hash of another body,
        /// or a value that is not a hash), sent with Content-Length.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="key">Object key.</param>
        /// <param name="body">Body.  Null is sent as empty.</param>
        /// <param name="payloadHash">Literal x-amz-content-sha256 value, signed as sent.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response.</returns>
        public async Task<CompatResponse> SendWithPayloadHashAsync(HttpMethod method, string key, byte[] body, string payloadHash, CancellationToken token = default)
        {
            string url = Endpoint + "/" + Bucket + "/" + SigV4Signer.UriEncode(key, true);
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                request.Content = new ByteArrayContent(body ?? Array.Empty<byte>());
                request.Content.Headers.ContentType = null;
                SigV4Signer.Sign(request, null, _AccessKey, _SecretKey, Region, DateTime.UtcNow, payloadHash);
                return await Capture(_Client, request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Send an unsigned (anonymous) object request.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="key">Object key.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response.</returns>
        public async Task<CompatResponse> SendAnonymousAsync(HttpMethod method, string key, CancellationToken token = default)
        {
            string url = Endpoint + "/" + Bucket + "/" + SigV4Signer.UriEncode(key, true);
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                return await Capture(_Client, request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// A target for the same endpoint, bucket, and prefix that signs with another secret key (for signature failures).
        /// Dispose it after use; it does not clean up the prefix.
        /// </summary>
        /// <param name="secretKey">Secret key.</param>
        /// <returns>Target.</returns>
        public CompatTarget WithSecretKey(string secretKey)
        {
            return new CompatTarget(Endpoint, Bucket, Region, _AccessKey, secretKey, IsAmazon, Prefix);
        }

        /// <summary>
        /// Send a signed object request whose body is sent with Transfer-Encoding: chunked (no Content-Length), signed
        /// with a literal payload hash such as STREAMING-UNSIGNED-PAYLOAD-TRAILER.
        /// </summary>
        /// <param name="method">HTTP method.</param>
        /// <param name="key">Object key.</param>
        /// <param name="headers">Additional headers, or null.</param>
        /// <param name="body">Body.</param>
        /// <param name="payloadHash">Literal x-amz-content-sha256 value.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Response.</returns>
        public async Task<CompatResponse> SendChunkedAsync(HttpMethod method, string key, Dictionary<string, string> headers, byte[] body, string payloadHash, CancellationToken token = default)
        {
            string url = Endpoint + "/" + Bucket + "/" + SigV4Signer.UriEncode(key, true);
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                request.Content = new StreamContent(new ChunkedBodyStream(body ?? Array.Empty<byte>()));
                request.Headers.TransferEncodingChunked = true;

                if (headers != null)
                {
                    foreach (KeyValuePair<string, string> h in headers)
                    {
                        if (h.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase)) request.Content.Headers.TryAddWithoutValidation(h.Key, h.Value);
                        else request.Headers.TryAddWithoutValidation(h.Key, h.Value);
                    }
                }

                SigV4Signer.Sign(request, null, _AccessKey, _SecretKey, Region, DateTime.UtcNow, payloadHash);
                return await Capture(_Client, request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Send a browser-based POST upload to the bucket.  With sign, the form gets a Signature Version 4 policy that
        /// expires in an hour and names the bucket and every field sent, and the x-amz-* fields that carry the signature.
        /// Redirects are not followed.
        /// </summary>
        /// <param name="fields">Form fields before the file, in order.</param>
        /// <param name="fileName">Filename of the file part.</param>
        /// <param name="file">File content.</param>
        /// <param name="sign">True to add a signed policy.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="service">Service named in the x-amz-credential scope.</param>
        /// <param name="extraConditions">Further policy conditions, as JSON (for example a content-length-range).</param>
        /// <returns>Response.</returns>
        public async Task<CompatResponse> PostFormAsync(List<KeyValuePair<string, string>> fields, string fileName, byte[] file, bool sign, CancellationToken token = default, string service = "s3", IEnumerable<string> extraConditions = null)
        {
            List<KeyValuePair<string, string>> all = new List<KeyValuePair<string, string>>(fields ?? new List<KeyValuePair<string, string>>());

            if (sign)
            {
                DateTime now = DateTime.UtcNow;
                string date = now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
                string credential = _AccessKey + "/" + date + "/" + Region + "/" + service + "/aws4_request";
                string amzDate = now.ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture);
                all.Add(new KeyValuePair<string, string>("x-amz-algorithm", "AWS4-HMAC-SHA256"));
                all.Add(new KeyValuePair<string, string>("x-amz-credential", credential));
                all.Add(new KeyValuePair<string, string>("x-amz-date", amzDate));

                List<string> conditions = new List<string> { "{\"bucket\": \"" + Bucket + "\"}" };
                foreach (KeyValuePair<string, string> f in all)
                    conditions.Add("[\"eq\", \"$" + f.Key + "\", \"" + f.Value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"]");
                if (extraConditions != null) conditions.AddRange(extraConditions);

                string json = "{\"expiration\": \"" + now.AddHours(1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture)
                    + "\", \"conditions\": [" + String.Join(", ", conditions) + "]}";
                string policy = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json));
                all.Add(new KeyValuePair<string, string>("policy", policy));
                all.Add(new KeyValuePair<string, string>("x-amz-signature", SigV4Signer.SignPolicy(policy, _SecretKey, date, Region)));
            }

            string boundary = "----S3ServerCompat" + Guid.NewGuid().ToString("N");
            System.IO.MemoryStream body = new System.IO.MemoryStream();
            void Write(string s)
            {
                byte[] b = System.Text.Encoding.UTF8.GetBytes(s);
                body.Write(b, 0, b.Length);
            }

            foreach (KeyValuePair<string, string> f in all)
                Write("--" + boundary + "\r\nContent-Disposition: form-data; name=\"" + f.Key + "\"\r\n\r\n" + f.Value + "\r\n");

            if (file != null)
            {
                Write("--" + boundary + "\r\nContent-Disposition: form-data; name=\"file\"; filename=\"" + fileName + "\"\r\nContent-Type: application/octet-stream\r\n\r\n");
                body.Write(file, 0, file.Length);
                Write("\r\n");
            }

            Write("--" + boundary + "--\r\n");

            using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, Endpoint + "/" + Bucket))
            {
                request.Content = new ByteArrayContent(body.ToArray());
                request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=" + boundary);
                return await Capture(_NoRedirectClient, request, token).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Delete every object under Prefix, including incomplete multipart uploads.  Objects outside Prefix are never touched.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Number of objects deleted.</returns>
        public async Task<int> CleanupAsync(CancellationToken token = default)
        {
            int deleted = 0;

            for (int page = 0; page < 100; page++)
            {
                CompatResponse list = await SendAsync(HttpMethod.Get, null, Query("list-type", "2", "prefix", Prefix), token: token).ConfigureAwait(false);
                if (list.StatusCode != 200) break;

                List<string> keys = list.Elements("Key", "Contents").Where(k => k.StartsWith(Prefix, StringComparison.Ordinal)).ToList();
                if (keys.Count < 1) break;

                foreach (string k in keys)
                {
                    CompatResponse del = await SendAsync(HttpMethod.Delete, k, token: token).ConfigureAwait(false);
                    if (del.StatusCode == 204 || del.StatusCode == 200) deleted++;
                }
            }

            CompatResponse uploads = await SendAsync(HttpMethod.Get, null, Query("uploads", null, "prefix", Prefix), token: token).ConfigureAwait(false);
            if (uploads.StatusCode == 200 && uploads.Xml != null)
            {
                foreach (System.Xml.Linq.XElement upload in uploads.Xml.Descendants().Where(e => e.Name.LocalName == "Upload"))
                {
                    string k = upload.Elements().First(e => e.Name.LocalName == "Key").Value;
                    string id = upload.Elements().First(e => e.Name.LocalName == "UploadId").Value;
                    if (k.StartsWith(Prefix, StringComparison.Ordinal))
                        await SendAsync(HttpMethod.Delete, k, Query("uploadId", id), token: token).ConfigureAwait(false);
                }
            }

            return deleted;
        }

        /// <summary>
        /// Create a bucket with a unique s3server-compat-cfg-* name, with the same endpoint, region, credentials, and prefix,
        /// and return a target for it whose OwnsBucket is true.  The caller must call DeleteScratchBucketAsync and Dispose.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>The scratch target, or null and a reason when the bucket could not be created.</returns>
        public async Task<(CompatTarget Target, string Error)> CreateScratchBucketAsync(CancellationToken token = default)
        {
            string name = "s3server-compat-cfg-" + Guid.NewGuid().ToString("N").Substring(0, 16);
            CompatTarget scratch = new CompatTarget(Endpoint, name, Region, _AccessKey, _SecretKey, IsAmazon, Prefix);
            scratch.OwnsBucket = true;

            try
            {
                byte[] body = null;
                Dictionary<string, string> headers = null;
                if (IsAmazon && !String.Equals(Region, "us-east-1", StringComparison.Ordinal))
                {
                    body = System.Text.Encoding.UTF8.GetBytes(
                        "<CreateBucketConfiguration xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><LocationConstraint>" + Region + "</LocationConstraint></CreateBucketConfiguration>");
                    headers = new Dictionary<string, string> { { "Content-Type", "application/xml" } };
                }

                CompatResponse r = await scratch.SendAsync(HttpMethod.Put, null, null, headers, body, token).ConfigureAwait(false);
                if (r.StatusCode == 200) return (scratch, null);

                scratch.Dispose();
                return (null, "CreateBucket " + name + " returned " + r.StatusCode + (r.ErrorCode != null ? " " + r.ErrorCode : ""));
            }
            catch (Exception e)
            {
                scratch.Dispose();
                return (null, "CreateBucket " + name + " failed: " + e.Message);
            }
        }

        /// <summary>
        /// Empty and delete a bucket created by CreateScratchBucketAsync: every object version and delete marker, every
        /// incomplete multipart upload, then the bucket.
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Null when the bucket was deleted, otherwise why not.</returns>
        public async Task<string> DeleteScratchBucketAsync(CancellationToken token = default)
        {
            if (!OwnsBucket) throw new InvalidOperationException("Refusing to delete bucket " + Bucket + ": this run did not create it.");

            string error = null;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    for (int page = 0; page < 100; page++)
                    {
                        CompatResponse list = await SendAsync(HttpMethod.Get, null, Query("versions", null), token: token).ConfigureAwait(false);
                        if (list.StatusCode != 200 || list.Xml == null) break;

                        List<System.Xml.Linq.XElement> entries = list.Xml.Descendants()
                            .Where(e => e.Name.LocalName == "Version" || e.Name.LocalName == "DeleteMarker").ToList();
                        if (entries.Count < 1) break;

                        foreach (System.Xml.Linq.XElement entry in entries)
                        {
                            string k = entry.Elements().First(e => e.Name.LocalName == "Key").Value;
                            string v = entry.Elements().FirstOrDefault(e => e.Name.LocalName == "VersionId")?.Value;
                            await SendAsync(HttpMethod.Delete, k, String.IsNullOrEmpty(v) ? null : Query("versionId", v), token: token).ConfigureAwait(false);
                        }
                    }

                    CompatResponse uploads = await SendAsync(HttpMethod.Get, null, Query("uploads", null), token: token).ConfigureAwait(false);
                    if (uploads.StatusCode == 200 && uploads.Xml != null)
                    {
                        foreach (System.Xml.Linq.XElement upload in uploads.Xml.Descendants().Where(e => e.Name.LocalName == "Upload"))
                        {
                            string k = upload.Elements().First(e => e.Name.LocalName == "Key").Value;
                            string id = upload.Elements().First(e => e.Name.LocalName == "UploadId").Value;
                            await SendAsync(HttpMethod.Delete, k, Query("uploadId", id), token: token).ConfigureAwait(false);
                        }
                    }

                    CompatResponse del = await SendAsync(HttpMethod.Delete, null, token: token).ConfigureAwait(false);
                    if (del.StatusCode == 204 || del.StatusCode == 404) return null;
                    error = "DeleteBucket " + Bucket + " returned " + del.StatusCode + (del.ErrorCode != null ? " " + del.ErrorCode : "");
                }
                catch (Exception e)
                {
                    error = "DeleteBucket " + Bucket + " failed: " + e.Message;
                }

                if (attempt < 3) await Task.Delay(1000 * attempt, CancellationToken.None).ConfigureAwait(false);
            }

            return error;
        }

        /// <summary>
        /// Dispose.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed) return;
            _Disposed = true;
            _Client?.Dispose();
            _NoRedirectClient?.Dispose();
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Throw before a bucket-level write reaches a bucket this run did not create.  Object requests (a key), reads,
        /// DeleteObjects (POST ?delete), and a POST with no subresource (a form upload) are allowed.
        /// </summary>
        private void EnsureBucketWriteAllowed(HttpMethod method, string key, List<KeyValuePair<string, string>> query)
        {
            if (key != null || OwnsBucket) return;
            if (method == HttpMethod.Get || method == HttpMethod.Head) return;
            if (method == HttpMethod.Post && (query == null || query.All(q => q.Key == "delete"))) return;

            string subresource = query != null && query.Count > 0 ? "?" + String.Join("&", query.Select(q => q.Key)) : "(no subresource)";
            throw new InvalidOperationException(
                "Refusing to send " + method + " " + subresource + " to bucket " + Bucket + ": bucket-level writes go only to a scratch bucket "
                + "this run creates (CompatTarget.CreateScratchBucketAsync), never to the bucket the run was given.");
        }

        private static async Task<CompatResponse> Capture(HttpClient client, HttpRequestMessage request, CancellationToken token)
        {
            using (HttpResponseMessage response = await client.SendAsync(request, token).ConfigureAwait(false))
            {
                Dictionary<string, string> captured = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, IEnumerable<string>> h in response.Headers) captured[h.Key] = String.Join(", ", h.Value);
                foreach (KeyValuePair<string, IEnumerable<string>> h in response.Content.Headers) captured[h.Key] = String.Join(", ", h.Value);
                if (response.Headers.Location != null) captured["Location"] = response.Headers.Location.OriginalString;

                byte[] responseBody = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
                return new CompatResponse((int)response.StatusCode, captured, responseBody);
            }
        }

        /// <summary>
        /// A stream that hides its length, so HttpClient sends it with Transfer-Encoding: chunked.
        /// </summary>
        private sealed class ChunkedBodyStream : System.IO.Stream
        {
            private readonly System.IO.MemoryStream _Inner;

            public ChunkedBodyStream(byte[] data)
            {
                _Inner = new System.IO.MemoryStream(data);
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => _Inner.Read(buffer, offset, count);
            public override long Seek(long offset, System.IO.SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        #endregion
    }
}
