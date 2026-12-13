namespace S3ServerLibrary.S3Objects
{
    using System.Xml.Serialization;

    /// <summary>
    /// When noncurrent object versions expire under a bucket lifecycle rule (the NoncurrentVersionExpiration element).
    /// Amazon S3 requires NoncurrentDays or NewerNoncurrentVersions.
    /// </summary>
    public class NoncurrentVersionExpiration
    {
        #region Public-Members

        /// <summary>
        /// Number of days after a version becomes noncurrent at which it expires.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "NoncurrentDays")]
        public int? NoncurrentDays { get; set; } = null;

        /// <summary>
        /// Number of newer noncurrent versions to keep; older ones expire.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "NewerNoncurrentVersions")]
        public int? NewerNoncurrentVersions { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public NoncurrentVersionExpiration()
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
