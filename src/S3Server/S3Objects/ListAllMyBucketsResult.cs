namespace S3ServerLibrary.S3Objects
{
    using System;
    using System.Xml.Serialization;

    /// <summary>
    /// Result from a ListAllMyBuckets request.
    /// </summary>
    [XmlRoot(ElementName = "ListAllMyBucketsResult")]
    public class ListAllMyBucketsResult
    {
        #region Public-Members

        /// <summary>
        /// Bucket owner.
        /// </summary>
        [XmlElement(ElementName = "Owner", Order = 1)]
        public Owner Owner { get; set; } = new Owner();

        /// <summary>
        /// Buckets owned by the user.
        /// </summary>
        [XmlElement(ElementName = "Buckets", Order = 2)]
        public Buckets Buckets { get; set; } = new Buckets();

        /// <summary>
        /// The prefix the request filtered on (the prefix querystring parameter), echoed as Amazon S3 does when one was sent.
        /// Omitted when null.  A callback that honors S3Request.Prefix sets this to it.
        /// </summary>
        [XmlElement(ElementName = "Prefix", Order = 3)]
        public string Prefix { get; set; } = null;

        /// <summary>
        /// Token for the next page of a paged ListBuckets response (see S3Request.MaxBuckets and S3Request.ContinuationToken).
        /// Omitted when null, which tells the client the listing is complete.  The token is opaque to S3Server.
        /// Serialized after Prefix, as Amazon S3 orders them.
        /// </summary>
        [XmlElement(ElementName = "ContinuationToken", Order = 4)]
        public string ContinuationToken { get; set; } = null;

        #endregion

        #region Private-Members

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ListAllMyBucketsResult()
        {

        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="owner">Owmer/</param>
        /// <param name="buckets">Buckets.</param>
        public ListAllMyBucketsResult(Owner owner, Buckets buckets)
        {
            Owner = owner;
            Buckets = buckets;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializePrefix()
        {
            return Prefix != null;
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeContinuationToken()
        {
            return !String.IsNullOrEmpty(ContinuationToken);
        }

        #endregion

        #region Private-Methods

        #endregion
    }
}
