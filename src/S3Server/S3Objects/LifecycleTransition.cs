namespace S3ServerLibrary.S3Objects
{
    using System;
    using System.Xml.Serialization;

    /// <summary>
    /// When the current version of an object moves to another storage class under a bucket lifecycle rule (a Transition
    /// element).  Set Date or Days, and StorageClass.
    /// </summary>
    public class LifecycleTransition
    {
        #region Public-Members

        /// <summary>
        /// Date on which objects move, at midnight UTC.  Serialized as 2026-01-02T00:00:00.000Z.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "Date")]
        public DateTime? Date
        {
            get
            {
                return _Date;
            }
            set
            {
                _Date = LifecycleConfiguration.ToUtc(value);
            }
        }

        /// <summary>
        /// Number of days after creation at which objects move.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "Days")]
        public int? Days { get; set; } = null;

        /// <summary>
        /// Storage class objects move to, as Amazon S3 names it (for example STANDARD_IA, GLACIER, GLACIER_IR,
        /// DEEP_ARCHIVE).  A string, so classes Amazon S3 adds later pass through.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "StorageClass")]
        public string StorageClass { get; set; } = null;

        #endregion

        #region Private-Members

        private DateTime? _Date = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public LifecycleTransition()
        {

        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeDate()
        {
            return Date != null;
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeDays()
        {
            return Days != null;
        }

        #endregion
    }
}
