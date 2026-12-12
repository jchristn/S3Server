namespace S3ServerLibrary.S3Objects
{
    using System;
    using System.Xml.Serialization;

    /// <summary>
    /// Amazon S3 bucket.
    /// </summary>
    [XmlRoot(ElementName = "Bucket", IsNullable = true)]
    public class Bucket
    {
        #region Public-Members

        /// <summary>
        /// The name of the bucket.
        /// </summary>
        [XmlElement(ElementName = "Name", IsNullable = true, Order = 1)]
        public string Name { get; set; } = null;

        /// <summary>
        /// The timestamp from bucket creation.
        /// </summary>
        [XmlElement(ElementName = "CreationDate", Order = 2)]
        public DateTime CreationDate
        {
            get => _CreationDate;
            set => _CreationDate = DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        /// <summary>
        /// The region the bucket is in, for example us-west-1, as Amazon S3 returns in ListBuckets.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "BucketRegion", Order = 3)]
        public string BucketRegion { get; set; } = null;

        /// <summary>
        /// The Amazon Resource Name of the bucket, for example arn:aws:s3:::my-bucket, as Amazon S3 returns in ListBuckets.
        /// Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "BucketArn", Order = 4)]
        public string BucketArn { get; set; } = null;

        #endregion

        #region Private-Members

        private DateTime _CreationDate = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public Bucket()
        {

        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="name">Bucket name.</param>
        /// <param name="creation">Creation timestamp.</param>
        public Bucket(string name, DateTime creation)
        {
            if (String.IsNullOrEmpty(name)) throw new ArgumentNullException(nameof(name));
            Name = name;
            CreationDate = creation;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeBucketRegion()
        {
            return !String.IsNullOrEmpty(BucketRegion);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeBucketArn()
        {
            return !String.IsNullOrEmpty(BucketArn);
        }

        #endregion

        #region Private-Methods

        #endregion
    }
}
