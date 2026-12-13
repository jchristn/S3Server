namespace S3ServerLibrary.S3Objects
{
    using System.Collections.Generic;
    using System.Xml.Serialization;

    /// <summary>
    /// A rule of a bucket lifecycle configuration (a Rule element).
    /// Elements are serialized in the order of Amazon S3's examples: ID, Prefix, Filter, Status, Transition,
    /// Expiration, NoncurrentVersionTransition, NoncurrentVersionExpiration, AbortIncompleteMultipartUpload.
    /// </summary>
    public class LifecycleRule
    {
        #region Public-Members

        /// <summary>
        /// Rule identifier, unique within the configuration, at most 255 characters.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "ID")]
        public string ID { get; set; } = null;

        /// <summary>
        /// Key prefix, the form Amazon S3 accepted before Filter.  Use Filter in new configurations.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "Prefix")]
        public string Prefix { get; set; } = null;

        /// <summary>
        /// The objects the rule applies to.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "Filter")]
        public LifecycleRuleFilter Filter { get; set; } = null;

        /// <summary>
        /// Whether the rule is applied.  Default is Enabled.
        /// </summary>
        [XmlElement(ElementName = "Status")]
        public LifecycleRuleStatusEnum Status { get; set; } = LifecycleRuleStatusEnum.Enabled;

        /// <summary>
        /// Storage class transitions of current versions.  Never null; setting null stores an empty list.
        /// </summary>
        [XmlElement(ElementName = "Transition")]
        public List<LifecycleTransition> Transitions
        {
            get
            {
                return _Transitions;
            }
            set
            {
                if (value == null) _Transitions = new List<LifecycleTransition>();
                else _Transitions = value;
            }
        }

        /// <summary>
        /// Expiration of current versions.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "Expiration")]
        public LifecycleExpiration Expiration { get; set; } = null;

        /// <summary>
        /// Storage class transitions of noncurrent versions.  Never null; setting null stores an empty list.
        /// </summary>
        [XmlElement(ElementName = "NoncurrentVersionTransition")]
        public List<NoncurrentVersionTransition> NoncurrentVersionTransitions
        {
            get
            {
                return _NoncurrentVersionTransitions;
            }
            set
            {
                if (value == null) _NoncurrentVersionTransitions = new List<NoncurrentVersionTransition>();
                else _NoncurrentVersionTransitions = value;
            }
        }

        /// <summary>
        /// Expiration of noncurrent versions.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "NoncurrentVersionExpiration")]
        public NoncurrentVersionExpiration NoncurrentVersionExpiration { get; set; } = null;

        /// <summary>
        /// Abort of incomplete multipart uploads.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "AbortIncompleteMultipartUpload")]
        public AbortIncompleteMultipartUpload AbortIncompleteMultipartUpload { get; set; } = null;

        #endregion

        #region Private-Members

        private List<LifecycleTransition> _Transitions = new List<LifecycleTransition>();
        private List<NoncurrentVersionTransition> _NoncurrentVersionTransitions = new List<NoncurrentVersionTransition>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public LifecycleRule()
        {

        }

        #endregion
    }
}
