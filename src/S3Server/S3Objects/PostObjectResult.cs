namespace S3ServerLibrary.S3Objects
{
    /// <summary>
    /// Result of a browser-based POST upload (Object.Post).
    /// </summary>
    public class PostObjectResult
    {
        /// <summary>
        /// Entity tag of the stored object, quoted, as for PutObject (for example "\"9b2cf535f27731c974343645a3985328\"").
        /// Sent in the ETag header and, when asked for, in the redirect and the 201 body.  Null omits it.
        /// </summary>
        public string ETag { get; set; } = null;

        /// <summary>
        /// Version ID of the stored object, sent in x-amz-version-id when not null.  Default null.
        /// </summary>
        public string VersionId { get; set; } = null;

        /// <summary>
        /// URL of the stored object for the Location header and the 201 body.  Default null, in which case S3Server builds
        /// it as Amazon S3 does: the scheme, the Host header, the bucket for a path-style request, and the key
        /// URL-encoded (a '/' in the key as %2F).
        /// </summary>
        public string Location { get; set; } = null;
    }
}
