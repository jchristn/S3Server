namespace S3ServerLibrary.S3Objects
{
    using System.Xml.Serialization;

    /// <summary>
    /// When noncurrent object versions move to another storage class under a bucket lifecycle rule (a
    /// NoncurrentVersionTransition element).
    /// </summary>
    public class NoncurrentVersionTransition
    {
        #region Public-Members

        /// <summary>
        /// Number of days after a version becomes noncurrent at which it moves.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "NoncurrentDays")]
        public int? NoncurrentDays { get; set; } = null;

        /// <summary>
        /// Storage class versions move to, as Amazon S3 names it (for example STANDARD_IA or GLACIER).  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "StorageClass")]
        public string StorageClass { get; set; } = null;

        /// <summary>
        /// Number of newer noncurrent versions to keep in the current storage class.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "NewerNoncurrentVersions")]
        public int? NewerNoncurrentVersions { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public NoncurrentVersionTransition()
        {

        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeNoncurrentDays()
        {
            return NoncurrentDays != null;
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeNewerNoncurrentVersions()
        {
            return NewerNoncurrentVersions != null;
        }

        #endregion
    }
}
