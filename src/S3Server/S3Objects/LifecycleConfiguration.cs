namespace S3ServerLibrary.S3Objects
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Xml.Serialization;

    /// <summary>
    /// A bucket's lifecycle configuration (GetBucketLifecycleConfiguration and PutBucketLifecycleConfiguration).
    /// </summary>
    [XmlRoot(ElementName = "LifecycleConfiguration", IsNullable = true)]
    public class LifecycleConfiguration
    {
        #region Public-Members

        /// <summary>
        /// Rules.  Amazon S3 requires at least one and accepts up to 1000.  Never null; setting null stores an empty list.
        /// </summary>
        [XmlElement(ElementName = "Rule")]
        public List<LifecycleRule> Rules
        {
            get
            {
                return _Rules;
            }
            set
            {
                if (value == null) _Rules = new List<LifecycleRule>();
                else _Rules = value;
            }
        }

        /// <summary>
        /// The x-amz-transition-default-minimum-object-size value: all_storage_classes_128K (Amazon S3's default) or
        /// varies_by_storage_class.  Not part of the XML body.  On PutBucketLifecycleConfiguration S3Server sets it from the
        /// request header (null when absent); on GetBucketLifecycleConfiguration it is sent as that header when not null.
        /// </summary>
        [XmlIgnore]
        public string TransitionDefaultMinimumObjectSize { get; set; } = null;

        /// <summary>
        /// The x-amz-transition-default-minimum-object-size value Amazon S3 uses when none is given.
        /// </summary>
        public const string DefaultTransitionMinimumObjectSize = "all_storage_classes_128K";

        #endregion

        #region Private-Members

        private List<LifecycleRule> _Rules = new List<LifecycleRule>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public LifecycleConfiguration()
        {

        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Check the configuration as Amazon S3 does before storing it.  S3Server calls this before Bucket.WriteLifecycle.
        /// 400 MalformedXML: no rules; a rule with both or neither of Prefix and Filter; a filter with more than one of
        /// Prefix, Tag, ObjectSizeGreaterThan, ObjectSizeLessThan, and And; an Expiration with more than one of Date, Days,
        /// and ExpiredObjectDeleteMarker; a NoncurrentVersionExpiration without NoncurrentDays or NewerNoncurrentVersions;
        /// an AbortIncompleteMultipartUpload without DaysAfterInitiation.
        /// 400 InvalidArgument: an ID longer than 255 characters or used twice; Expiration Days below 1; a Date that is not
        /// midnight UTC.  400 InvalidRequest: duplicate tag keys in an And filter.
        /// </summary>
        /// <exception cref="S3Exception">The configuration is not valid.</exception>
        public void Validate()
        {
            if (_Rules.Count < 1) throw Malformed();

            HashSet<string> ids = new HashSet<string>(StringComparer.Ordinal);

            foreach (LifecycleRule rule in _Rules)
            {
                if (rule == null) throw Malformed();

                if (rule.ID != null)
                {
                    if (rule.ID.Length > 255)
                        throw Invalid(ErrorCode.InvalidArgument, "ID length should not exceed allowed limit of 255", "ID", rule.ID);

                    if (!ids.Add(rule.ID))
                        throw Invalid(ErrorCode.InvalidArgument, "Rule ID must be unique. Found same ID for more than one rule", "ID", rule.ID);
                }

                if ((rule.Prefix == null) == (rule.Filter == null)) throw Malformed();

                if (rule.Filter != null)
                {
                    LifecycleRuleFilter f = rule.Filter;
                    int conditions = (f.Prefix != null ? 1 : 0)
                        + (f.Tag != null ? 1 : 0)
                        + (f.ObjectSizeGreaterThan != null ? 1 : 0)
                        + (f.ObjectSizeLessThan != null ? 1 : 0)
                        + (f.And != null ? 1 : 0);
                    if (conditions > 1) throw Malformed();

                    if (f.And != null)
                    {
                        HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
                        foreach (Tag tag in f.And.Tags)
                        {
                            if (tag == null) continue;
                            if (!keys.Add(tag.Key ?? ""))
                                throw Invalid(ErrorCode.InvalidRequest, "Duplicate Tag Keys are not allowed.", null, null);
                        }
                    }
                }

                if (rule.Expiration != null)
                {
                    LifecycleExpiration e = rule.Expiration;
                    int forms = (e.Date != null ? 1 : 0) + (e.Days != null ? 1 : 0) + (e.ExpiredObjectDeleteMarker != null ? 1 : 0);
                    if (forms > 1) throw Malformed();

                    if (e.Days != null && e.Days.Value < 1)
                        throw Invalid(ErrorCode.InvalidArgument, "'Days' for Expiration action must be a positive integer", null, null);

                    CheckMidnight(e.Date);
                }

                foreach (LifecycleTransition t in rule.Transitions)
                {
                    if (t != null) CheckMidnight(t.Date);
                }

                if (rule.NoncurrentVersionExpiration != null
                    && rule.NoncurrentVersionExpiration.NoncurrentDays == null
                    && rule.NoncurrentVersionExpiration.NewerNoncurrentVersions == null)
                {
                    throw Malformed();
                }

                if (rule.AbortIncompleteMultipartUpload != null && rule.AbortIncompleteMultipartUpload.DaysAfterInitiation == null)
                    throw Malformed();
            }
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Convert a lifecycle date to UTC: a local time is converted, an unspecified one is taken as UTC.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>UTC value, or null.</returns>
        internal static DateTime? ToUtc(DateTime? value)
        {
            if (value == null) return null;
            if (value.Value.Kind == DateTimeKind.Local) return value.Value.ToUniversalTime();
            if (value.Value.Kind == DateTimeKind.Unspecified) return DateTime.SpecifyKind(value.Value, DateTimeKind.Utc);
            return value;
        }

        #endregion

        #region Private-Methods

        private static void CheckMidnight(DateTime? date)
        {
            if (date == null) return;
            if (date.Value.TimeOfDay != TimeSpan.Zero)
            {
                throw Invalid(
                    ErrorCode.InvalidArgument,
                    "'Date' must be at midnight GMT",
                    "Date",
                    date.Value.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture));
            }
        }

        private static S3Exception Malformed()
        {
            return new S3Exception(new Error(ErrorCode.MalformedXML));
        }

        private static S3Exception Invalid(ErrorCode code, string message, string argumentName, string argumentValue)
        {
            Error error = new Error(code);
            error.Message = message;
            error.ArgumentName = argumentName;
            error.ArgumentValue = argumentValue;
            return new S3Exception(error);
        }

        #endregion
    }
}
