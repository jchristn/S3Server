namespace S3ServerLibrary.S3Objects
{
    using System.Xml.Serialization;

    /// <summary>
    /// The objects a bucket lifecycle rule applies to (the Filter element).  Set at most one of Prefix, Tag,
    /// ObjectSizeGreaterThan, ObjectSizeLessThan, and And; an empty filter (or an empty Prefix) applies the rule to every
    /// object.  Amazon S3 refuses a filter with more than one with 400 MalformedXML.
    /// </summary>
    public class LifecycleRuleFilter
    {
        #region Public-Members

        /// <summary>
        /// Key prefix.  Omitted when null; an empty string is sent as an empty element, as Amazon S3 returns it for a rule
        /// that applies to the whole bucket.
        /// </summary>
        [XmlElement(ElementName = "Prefix")]
        public string Prefix { get; set; } = null;

        /// <summary>
        /// A tag every object must carry.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "Tag")]
        public Tag Tag { get; set; } = null;

        /// <summary>
        /// Minimum object size in bytes (exclusive).  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "ObjectSizeGreaterThan")]
        public long? ObjectSizeGreaterThan { get; set; } = null;

        /// <summary>
        /// Maximum object size in bytes (exclusive).  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "ObjectSizeLessThan")]
        public long? ObjectSizeLessThan { get; set; } = null;

        /// <summary>
        /// Several conditions that must all hold.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "And")]
        public LifecycleRuleAndOperator And { get; set; } = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public LifecycleRuleFilter()
        {

        }

        /// <summary>
        /// Instantiate with a prefix.
        /// </summary>
        /// <param name="prefix">Key prefix; an empty string applies the rule to every object.</param>
        public LifecycleRuleFilter(string prefix)
        {
            Prefix = prefix;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeObjectSizeGreaterThan()
        {
            return ObjectSizeGreaterThan != null;
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeObjectSizeLessThan()
        {
            return ObjectSizeLessThan != null;
        }

        #endregion
    }
}
