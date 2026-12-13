namespace S3ServerLibrary.S3Objects
{
    using System.Collections.Generic;
    using System.Xml.Serialization;

    /// <summary>
    /// Several conditions a bucket lifecycle rule's objects must all meet (the And element of a Filter).
    /// </summary>
    public class LifecycleRuleAndOperator
    {
        #region Public-Members

        /// <summary>
        /// Key prefix.  Omitted when null; an empty string is sent as an empty element.
        /// </summary>
        [XmlElement(ElementName = "Prefix")]
        public string Prefix { get; set; } = null;

        /// <summary>
        /// Tags every object must carry.  Never null; setting null stores an empty list.  Amazon S3 refuses duplicate keys
        /// with 400 InvalidRequest.
        /// </summary>
        [XmlElement(ElementName = "Tag")]
        public List<Tag> Tags
        {
            get
            {
                return _Tags;
            }
            set
            {
                if (value == null) _Tags = new List<Tag>();
                else _Tags = value;
            }
        }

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

        #endregion

        #region Private-Members

        private List<Tag> _Tags = new List<Tag>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public LifecycleRuleAndOperator()
        {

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
