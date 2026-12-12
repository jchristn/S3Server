namespace S3ServerLibrary.S3Objects
{
    using System.Xml.Serialization;

    /// <summary>
    /// A rule of a bucket's ownership controls.
    /// </summary>
    public class OwnershipControlsRule
    {
        #region Public-Members

        /// <summary>
        /// Object ownership setting.  Default is BucketOwnerEnforced, Amazon S3's default for new buckets.
        /// </summary>
        [XmlElement(ElementName = "ObjectOwnership")]
        public ObjectOwnershipEnum ObjectOwnership { get; set; } = ObjectOwnershipEnum.BucketOwnerEnforced;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public OwnershipControlsRule()
        {

        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="objectOwnership">Object ownership setting.</param>
        public OwnershipControlsRule(ObjectOwnershipEnum objectOwnership)
        {
            ObjectOwnership = objectOwnership;
        }

        #endregion
    }
}
