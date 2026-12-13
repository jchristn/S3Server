namespace S3ServerLibrary.S3Objects
{
    using System;
    using System.Collections.Generic;
    using System.Xml;
    using System.Xml.Schema;
    using System.Xml.Serialization;

    /// <summary>
    /// A permission recipient.
    /// Serialized as Amazon S3 writes it: <c>&lt;Grantee xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"
    /// xsi:type="CanonicalUser"&gt;</c> (or Group, or AmazonCustomerByEmail, from GranteeType), with ID, DisplayName,
    /// EmailAddress, and URI when set.  Parsed from xsi:type with any prefix bound to the XML Schema instance namespace
    /// (or a prefix the document does not declare); without xsi:type, the type is CanonicalUser unless only URI is set
    /// (Group) or only EmailAddress is set (AmazonCustomerByEmail).
    /// </summary>
    [XmlRoot(ElementName = "Grantee")]
    public class Grantee : IXmlSerializable
    {
        #region Public-Members

        /// <summary>
        /// ID of the grantee.
        /// </summary>
        [XmlElement(ElementName = "ID")]
        public string ID { get; set; } = null;

        /// <summary>
        /// Display name.
        /// </summary>
        [XmlElement(ElementName = "DisplayName")]
        public string DisplayName { get; set; } = null;

        /// <summary>
        /// For a group, the URI of the group.
        /// </summary>
        [XmlElement(ElementName = "URI")]
        public string URI { get; set; } = null;

        /// <summary>
        /// Type of grantee.
        /// Valid values are CanonicalUser, AmazonCustomerByEmail, Group.
        /// </summary>
        [XmlIgnore]
        public string GranteeType
        {
            get
            {
                return _Type;
            }
            set
            {
                if (String.IsNullOrEmpty(value)) throw new ArgumentNullException(nameof(GranteeType));
                if (!_TypeValidValues.Contains(value)) throw new ArgumentException("Unknown Type '" + value + "'.");
                _Type = value;
            }
        }

        /// <summary>
        /// Email address of the grantee.
        /// </summary>
        [XmlElement(ElementName = "EmailAddress")]
        public string EmailAddress { get; set; } = null;

        #endregion

        #region Private-Members

        private const string _XsiNamespace = "http://www.w3.org/2001/XMLSchema-instance";
        private string _Type = "CanonicalUser";
        private List<string> _TypeValidValues = new List<string>
        {
            "CanonicalUser",
            "AmazonCustomerByEmail",
            "Group"
        };

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public Grantee()
        {

        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="id">ID.</param>
        /// <param name="displayName">Display name.</param>
        /// <param name="uri">URI.</param>
        /// <param name="granteeType">Grantee type.  Valid values are CanonicalUser, AmazonCustomerByEmail, Group.</param>
        /// <param name="email">Email.</param>
        public Grantee(string id, string displayName, string uri, string granteeType, string email)
        {
            ID = id;
            DisplayName = displayName;
            URI = uri;
            GranteeType = granteeType;
            EmailAddress = email;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeID()
        {
            return !String.IsNullOrEmpty(ID);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeDisplayName()
        {
            return !String.IsNullOrEmpty(DisplayName);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeURI()
        {
            return !String.IsNullOrEmpty(URI);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeEmailAddress()
        {
            return !String.IsNullOrEmpty(EmailAddress);
        }

        /// <summary>
        /// XML serialization; no schema.
        /// </summary>
        /// <returns>Null.</returns>
        public XmlSchema GetSchema()
        {
            return null;
        }

        /// <summary>
        /// Read the grantee from XML: xsi:type (with any prefix), ID, DisplayName, URI, and EmailAddress, in any
        /// namespace and order.  Other elements are skipped.
        /// </summary>
        /// <param name="reader">Reader positioned on the Grantee element.</param>
        /// <exception cref="ArgumentException">xsi:type names a type other than CanonicalUser, AmazonCustomerByEmail, or Group.</exception>
        public void ReadXml(XmlReader reader)
        {
            if (reader == null) throw new ArgumentNullException(nameof(reader));

            string type = null;
            if (reader.MoveToFirstAttribute())
            {
                do
                {
                    if (IsTypeAttribute(reader)) type = reader.Value;
                }
                while (reader.MoveToNextAttribute());

                reader.MoveToElement();
            }

            bool empty = reader.IsEmptyElement;
            reader.ReadStartElement();

            if (!empty)
            {
                while (reader.MoveToContent() == XmlNodeType.Element)
                {
                    string name = LocalName(reader.LocalName);
                    if (name == "ID") ID = reader.ReadElementContentAsString();
                    else if (name == "DisplayName") DisplayName = reader.ReadElementContentAsString();
                    else if (name == "URI") URI = reader.ReadElementContentAsString();
                    else if (name == "EmailAddress") EmailAddress = reader.ReadElementContentAsString();
                    else reader.Skip();
                }

                reader.ReadEndElement();
            }

            if (!String.IsNullOrEmpty(type))
            {
                GranteeType = LocalName(type.Trim());
            }
            else if (String.IsNullOrEmpty(ID) && !String.IsNullOrEmpty(URI) && String.IsNullOrEmpty(EmailAddress))
            {
                _Type = "Group";
            }
            else if (String.IsNullOrEmpty(ID) && String.IsNullOrEmpty(URI) && !String.IsNullOrEmpty(EmailAddress))
            {
                _Type = "AmazonCustomerByEmail";
            }
        }

        /// <summary>
        /// Write the grantee as Amazon S3 does: the xsi namespace declaration and xsi:type, then ID, DisplayName,
        /// EmailAddress, and URI when set.
        /// </summary>
        /// <param name="writer">Writer positioned inside the Grantee element.</param>
        public void WriteXml(XmlWriter writer)
        {
            if (writer == null) throw new ArgumentNullException(nameof(writer));

            writer.WriteAttributeString("xmlns", "xsi", null, _XsiNamespace);
            writer.WriteAttributeString("xsi", "type", _XsiNamespace, GranteeType ?? "CanonicalUser");
            if (ShouldSerializeID()) writer.WriteElementString("ID", ID);
            if (ShouldSerializeDisplayName()) writer.WriteElementString("DisplayName", DisplayName);
            if (ShouldSerializeEmailAddress()) writer.WriteElementString("EmailAddress", EmailAddress);
            if (ShouldSerializeURI()) writer.WriteElementString("URI", URI);
        }

        #endregion

        #region Private-Methods

        private static bool IsTypeAttribute(XmlReader reader)
        {
            if (reader.NamespaceURI == _XsiNamespace) return reader.LocalName == "type";

            // A reader without namespace support (or an undeclared prefix) reports the qualified name, such as xsi:type.
            string name = reader.Name;
            int colon = name.IndexOf(':');
            if (colon < 1 || name.StartsWith("xmlns", StringComparison.Ordinal)) return false;
            return name.Substring(colon + 1) == "type" && String.IsNullOrEmpty(reader.NamespaceURI);
        }

        private static string LocalName(string name)
        {
            if (String.IsNullOrEmpty(name)) return name;
            int colon = name.IndexOf(':');
            return colon >= 0 ? name.Substring(colon + 1) : name;
        }

        #endregion
    }

    /// <summary>
    /// A grantee that is an AWS account, by canonical user ID.
    /// </summary>
    public class CanonicalUser : Grantee
    {
        /// <summary>
        /// Instantiate.
        /// </summary>
        public CanonicalUser()
        {
            base.GranteeType = "CanonicalUser";
        }
    }

    /// <summary>
    /// A grantee that is a predefined Amazon S3 group, by URI.
    /// </summary>
    public class Group : Grantee
    {
        /// <summary>
        /// Instantiate.
        /// </summary>
        public Group()
        {
            base.GranteeType = "Group";
        }
    }

    /// <summary>
    /// A grantee that is an AWS account, by email address.
    /// </summary>
    public class AmazonCustomerByEmail : Grantee
    {
        /// <summary>
        /// Instantiate.
        /// </summary>
        public AmazonCustomerByEmail()
        {
            base.GranteeType = "AmazonCustomerByEmail";
        }
    }
}
