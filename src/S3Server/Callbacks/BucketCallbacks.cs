namespace S3ServerLibrary
{
    using S3ServerLibrary.S3Objects;
    using System;
    using System.Threading.Tasks;

    /// <summary>
    /// Callback methods for bucket operations.
    /// </summary>
    public class BucketCallbacks
    {
        #region Public-Members

        /// <summary>
        /// Delete a bucket.
        /// </summary>
        public Func<S3Context, Task> Delete { get; set; } = null;

        /// <summary>
        /// Delete a bucket's ACL.
        /// </summary>
        public Func<S3Context, Task> DeleteAcl { get; set; } = null;

        /// <summary>
        /// Delete a bucket's tags.
        /// </summary>
        public Func<S3Context, Task> DeleteTagging { get; set; } = null;

        /// <summary>
        /// Delete a bucket's website configuration.
        /// </summary>
        public Func<S3Context, Task> DeleteWebsite { get; set; } = null;

        /// <summary>
        /// Delete a bucket's ownership controls (DELETE /bucket?ownershipControls).  Answered with 204, as Amazon S3 does,
        /// including when the bucket has none.
        /// </summary>
        public Func<S3Context, Task> DeleteOwnershipControls { get; set; } = null;

        /// <summary>
        /// Check for the existence of a bucket. 
        /// Return true if it exists, false if it doesn't.
        /// </summary>
        public Func<S3Context, Task<bool>> Exists { get; set; } = null;

        /// <summary>
        /// Enumerate a bucket.
        /// </summary>
        public Func<S3Context, Task<ListBucketResult>> Read { get; set; } = null;

        /// <summary>
        /// Read a bucket's access control policy.
        /// </summary>
        public Func<S3Context, Task<AccessControlPolicy>> ReadAcl { get; set; } = null;

        /// <summary>
        /// Retrieve logging configuration for this bucket.
        /// </summary>
        public Func<S3Context, Task<BucketLoggingStatus>> ReadLogging { get; set; } = null;

        /// <summary>
        /// Retrieve location (region) constraint from the server for this bucket.
        /// </summary>
        public Func<S3Context, Task<LocationConstraint>> ReadLocation { get; set; } = null;

        /// <summary>
        /// Retrieve multipart uploads.
        /// </summary>
        public Func<S3Context, Task<ListMultipartUploadsResult>> ReadMultipartUploads { get; set; } = null;

        /// <summary>
        /// Read a bucket's tags.
        /// </summary>
        public Func<S3Context, Task<Tagging>> ReadTagging { get; set; } = null;

        /// <summary>
        /// Get a list of object versions in the bucket.
        /// </summary>
        public Func<S3Context, Task<ListVersionsResult>> ReadVersions { get; set; } = null;

        /// <summary>
        /// Get a bucket's versioning policy. 
        /// </summary>
        public Func<S3Context, Task<VersioningConfiguration>> ReadVersioning { get; set; } = null;

        /// <summary>
        /// Get a bucket's website configuration.
        /// </summary>
        public Func<S3Context, Task<WebsiteConfiguration>> ReadWebsite { get; set; } = null;

        /// <summary>
        /// Get a bucket's ownership controls (GET /bucket?ownershipControls).  Answered with 200 and the XML.
        /// When the bucket has none, throw S3Exception with ErrorCode.OwnershipControlsNotFoundError (404), as Amazon S3 does.
        /// </summary>
        public Func<S3Context, Task<OwnershipControls>> ReadOwnershipControls { get; set; } = null;

        /// <summary>
        /// Write a bucket.
        /// </summary>
        public Func<S3Context, Task> Write { get; set; } = null;

        /// <summary>
        /// Write an ACL to a bucket, deleting the previous ACL.
        /// The AccessControlPolicy argument is null when the request has no body, which is the case for canned ACLs
        /// (the x-amz-acl header) and explicit grant headers (x-amz-grant-*); read those from ctx.Request.RetrieveHeaderValue.
        /// The body may be sent aws-chunked; S3Server decodes it.  Before this callback runs, S3Server answers as Amazon S3
        /// does: a body that is present but not a valid AccessControlPolicy is 400 MalformedACLError; no body, no x-amz-acl,
        /// and no x-amz-grant-* header is 400 MissingSecurityHeader (MissingHeaderName x-amz-acl); x-amz-acl together with
        /// an x-amz-grant-* header is 400 InvalidRequest; either header together with a body is 400 UnexpectedContent.
        /// </summary>
        public Func<S3Context, AccessControlPolicy, Task> WriteAcl { get; set; } = null;

        /// <summary>
        /// Write logging configuration to a bucket, deleting the previous configuration.
        /// </summary>
        public Func<S3Context, BucketLoggingStatus, Task> WriteLogging { get; set; } = null;

        /// <summary>
        /// Write tags to a bucket, deleting the previous tags.
        /// </summary>
        public Func<S3Context, Tagging, Task> WriteTagging { get; set; } = null;

        /// <summary>
        /// Set a bucket's versioning policy.  S3Server answers before calling it, as Amazon S3 does, when the body has no
        /// Status (400 IllegalVersioningConfigurationException, "The Versioning element must be specified") or a Status
        /// or MfaDelete value that is not one Amazon S3 defines (400 MalformedXML).
        /// </summary>
        public Func<S3Context, VersioningConfiguration, Task> WriteVersioning { get; set; } = null;

        /// <summary>
        /// Set a bucket's website configuration.
        /// </summary>
        public Func<S3Context, WebsiteConfiguration, Task> WriteWebsite { get; set; } = null;

        /// <summary>
        /// Set a bucket's ownership controls (PUT /bucket?ownershipControls), replacing the previous ones.  Answered with 200.
        /// A body that is not a valid OwnershipControls document (including an unknown ObjectOwnership value) is rejected
        /// with MalformedXML before this callback is invoked, as Amazon S3 does.
        /// </summary>
        public Func<S3Context, OwnershipControls, Task> WriteOwnershipControls { get; set; } = null;

        /// <summary>
        /// Get a bucket's lifecycle configuration (GetBucketLifecycleConfiguration, GET /bucket?lifecycle).  Answered with 200
        /// and the XML, and the x-amz-transition-default-minimum-object-size header when
        /// LifecycleConfiguration.TransitionDefaultMinimumObjectSize is set.  Return null, or throw S3Exception with
        /// ErrorCode.NoSuchLifecycleConfiguration, when the bucket has none: S3Server answers 404 NoSuchLifecycleConfiguration
        /// with BucketName, as Amazon S3 does.
        /// </summary>
        public Func<S3Context, Task<LifecycleConfiguration>> ReadLifecycle { get; set; } = null;

        /// <summary>
        /// Set a bucket's lifecycle configuration (PutBucketLifecycleConfiguration, PUT /bucket?lifecycle), replacing the
        /// previous one.  Answered with 200 and the x-amz-transition-default-minimum-object-size header.  Before this callback
        /// runs, S3Server refuses an empty body (400 MissingRequestBodyError), a body that is not a LifecycleConfiguration
        /// document (400 MalformedXML), a configuration LifecycleConfiguration.Validate rejects, and an
        /// x-amz-transition-default-minimum-object-size other than all_storage_classes_128K or varies_by_storage_class
        /// (400 InvalidRequest).  The body may be sent aws-chunked.  S3Server does not apply the rules; the application does.
        /// </summary>
        public Func<S3Context, LifecycleConfiguration, Task> WriteLifecycle { get; set; } = null;

        /// <summary>
        /// Delete a bucket's lifecycle configuration (DeleteBucketLifecycle, DELETE /bucket?lifecycle).  Answered with 204,
        /// also when the bucket has none, as Amazon S3 does.
        /// </summary>
        public Func<S3Context, Task> DeleteLifecycle { get; set; } = null;

        #endregion

        #region Private-Members

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public BucketCallbacks()
        {

        }

        #endregion

        #region Public-Methods

        #endregion

        #region Private-Methods

        #endregion
    }
}
