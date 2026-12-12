namespace S3ServerLibrary
{
    using S3ServerLibrary.S3Objects;
    using System;
    using System.Threading.Tasks;

    /// <summary>
    /// Callback methods for service operations.
    /// </summary>
    public class ServiceCallbacks
    {
        #region Public-Members

        /// <summary>
        /// List all buckets.
        /// </summary>
        public Func<S3Context, Task<ListAllMyBucketsResult>> ListBuckets { get; set; } = null;

        /// <summary>
        /// Service exists.
        /// </summary>
        public Func<S3Context, Task<string>> ServiceExists { get; set; } = null;

        /// <summary>
        /// Find the base domain a request's hostname belongs to, for virtual-hosted-style requests.
        /// The input is S3Request.Hostname: the Host header's hostname without its port (never the address the server is
        /// bound to).  Return the matching base domain (for example "s3.example.com"), or null when the hostname is not
        /// under any base domain, in which case the request is path-style.  When the hostname is under a base domain, the
        /// labels before it are the bucket name, which may itself contain dots ("my.bucket.s3.example.com" is bucket
        /// "my.bucket").  A hostname equal to a base domain (the bare base domain) names no bucket and is path-style.
        /// Called on every request; must be thread-safe.  Default is null (every request is path-style).
        /// </summary>
        public Func<string, string> FindMatchingBaseDomain { get; set; } = null;

        /// <summary>
        /// Method to invoke to retrieve the base64-encoded secret key for a given requestor.
        /// </summary>
        public Func<S3Context, string> GetSecretKey { get; set; } = null;

        /// <summary>
        /// Method to invoke to determine whether an unsigned anonymous request should bypass signature validation.
        /// This callback is only consulted when signature validation is enabled and the request contains no
        /// authorization header, signed URL parameters, or other recognized signature material.
        /// </summary>
        public Func<S3Context, Task<bool>> IsAnonymousRequestAllowed { get; set; } = null;

        #endregion

        #region Private-Members

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ServiceCallbacks()
        {

        }

        #endregion

        #region Public-Methods

        #endregion

        #region Private-Methods

        #endregion
    }
}
