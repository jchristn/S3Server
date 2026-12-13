namespace S3ServerLibrary.S3Objects
{
    using System.Xml.Serialization;

    /// <summary>
    /// When incomplete multipart uploads are aborted under a bucket lifecycle rule (the AbortIncompleteMultipartUpload
    /// element).
    /// </summary>
    public class AbortIncompleteMultipartUpload
    {
        #region Public-Members

        /// <summary>
        /// Number of days after initiation at which an incomplete multipart upload is aborted.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "DaysAfterInitiation")]
        public int? DaysAfterInitiation { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public AbortIncompleteMultipartUpload()
        {

        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="daysAfterInitiation">Days after initiation.</param>
        public AbortIncompleteMultipartUpload(int daysAfterInitiation)
        {
            DaysAfterInitiation = daysAfterInitiation;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeDaysAfterInitiation()
        {
            return DaysAfterInitiation != null;
        }

        #endregion
    }
}
