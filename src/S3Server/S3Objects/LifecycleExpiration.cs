namespace S3ServerLibrary.S3Objects
{
    using System;
    using System.Xml.Serialization;

    /// <summary>
    /// When the current version of an object expires under a bucket lifecycle rule (the Expiration element).
    /// Set one of Date, Days, or ExpiredObjectDeleteMarker.
    /// </summary>
    public class LifecycleExpiration
    {
        #region Public-Members

        /// <summary>
        /// Date on which objects expire, at midnight UTC (Amazon S3 refuses another time of day with 400 InvalidArgument).
        /// Serialized as 2026-01-02T00:00:00.000Z.  Omitted when null.  A local time is converted to UTC.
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
        /// Number of days after creation at which objects expire.  Omitted when null.  Amazon S3 requires a positive value.
        /// </summary>
        [XmlElement(ElementName = "Days")]
        public int? Days { get; set; } = null;

        /// <summary>
        /// Whether a delete marker with no noncurrent versions is removed.  Cannot be combined with Date or Days.
        /// Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "ExpiredObjectDeleteMarker")]
        public bool? ExpiredObjectDeleteMarker { get; set; } = null;

        #endregion

        #region Private-Members

        private DateTime? _Date = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public LifecycleExpiration()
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

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeExpiredObjectDeleteMarker()
        {
            return ExpiredObjectDeleteMarker != null;
        }

        #endregion
    }
}
