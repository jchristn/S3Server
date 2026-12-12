namespace S3ServerLibrary
{
    using System;
    using System.Text.Json.Serialization;
    using Timestamps;
    using WatsonWebserver.Core;

    /// <summary>
    /// S3 context.
    /// </summary>
    public class S3Context : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Time information for start, end, and total runtime.
        /// </summary>
        public Timestamp Timestamp { get; set; } = new Timestamp();

        /// <summary>
        /// S3 request.
        /// </summary>
        public S3Request Request { get; private set; } = null;

        /// <summary>
        /// S3 response.
        /// </summary>
        public S3Response Response
        {
            get
            {
                return _Response;
            }
            set
            {
                if (value == null) throw new ArgumentNullException(nameof(Response));
                _Response = value;
            }
        }

        /// <summary>
        /// User metadata, supplied by your application.
        /// </summary>
        public object Metadata { get; set; } = null;

        /// <summary>
        /// HTTP context from which the S3 context was created.
        /// </summary>
        [JsonPropertyOrder(999)]
        public HttpContextBase Http { get; private set; } = null;

        #endregion

        #region Private-Members

        private S3Response _Response = null;
        private bool _Disposed = false;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public S3Context()
        {

        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="ctx">HTTP context.</param>
        /// <param name="baseDomainFinder">Callback to invoke to find a base domain for a given hostname, used with virtual hosted style URLs.</param> 
        /// <param name="metadata">User metadata, provided by your application.</param>
        /// <param name="logger">Method to invoke to send log messages.</param>
        public S3Context(HttpContextBase ctx, Func<string, string> baseDomainFinder = null, object metadata = null, Action<string> logger = null)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));

            Metadata = metadata;
            Http = ctx;
            Request = new S3Request(this, baseDomainFinder, logger);
            Response = new S3Response(this);
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Dispose.  Disposes the HTTP response data stream, if any.  The request body stream (Http.Request.Data and
        /// Request.Data) is left to the webserver, which owns the connection it reads from.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Dispose of resources.
        /// </summary>
        /// <param name="disposing">Disposing.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (_Disposed) return;

            if (disposing)
            {
                // The request body stream is not disposed: the webserver owns it, and for an HTTP/1.1 request it reads
                // from the connection, which must stay open for the response (including an error response sent after
                // this context is disposed) and for the next request on a kept-alive connection.
                if (Http != null && Http.Response != null && Http.Response.Data != null)
                    Http.Response.Data.Dispose();
            }

            _Disposed = true;
        }

        #endregion
    }
}
