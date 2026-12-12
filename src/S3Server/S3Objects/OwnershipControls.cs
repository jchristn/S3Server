namespace S3ServerLibrary.S3Objects
{
    using System.Collections.Generic;
    using System.Xml.Serialization;

    /// <summary>
    /// A bucket's ownership controls (GetBucketOwnershipControls and PutBucketOwnershipControls).
    /// </summary>
    [XmlRoot(ElementName = "OwnershipControls", IsNullable = true)]
    public class OwnershipControls
    {
        #region Public-Members

        /// <summary>
        /// Rules.  Amazon S3 accepts exactly one.  Never null; setting null stores an empty list.
        /// </summary>
        [XmlElement(ElementName = "Rule")]
        public List<OwnershipControlsRule> Rules
        {
            get
            {
                return _Rules;
            }
            set
            {
                if (value == null) _Rules = new List<OwnershipControlsRule>();
                else _Rules = value;
            }
        }

        #endregion

        #region Private-Members

        private List<OwnershipControlsRule> _Rules = new List<OwnershipControlsRule>();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public OwnershipControls()
        {

        }

        /// <summary>
        /// Instantiate with one rule.
        /// </summary>
        /// <param name="objectOwnership">Object ownership setting.</param>
        public OwnershipControls(ObjectOwnershipEnum objectOwnership)
        {
            _Rules.Add(new OwnershipControlsRule(objectOwnership));
        }

        #endregion
    }
}
