namespace S3ServerLibrary.S3Objects
{
    using System;
    using System.Xml.Serialization;

    /// <summary>
    /// A part from a multipart upload.
    /// </summary>
    [XmlRoot(ElementName = "Part")]
    public class Part
    {
        #region Public-Members

        /// <summary>
        /// Checksum from CRC32.
        /// </summary>
        [XmlElement(ElementName = "ChecksumCRC32")]
        public string ChecksumCRC32 { get; set; } = null;

        /// <summary>
        /// Checksum from CRC32C.
        /// </summary>
        [XmlElement(ElementName = "ChecksumCRC32C")]
        public string ChecksumCRC32C { get; set; } = null;

        /// <summary>
        /// Checksum from CRC64NVME.
        /// </summary>
        [XmlElement(ElementName = "ChecksumCRC64NVME")]
        public string ChecksumCRC64NVME { get; set; } = null;

        /// <summary>
        /// Checksum from SHA1.
        /// </summary>
        [XmlElement(ElementName = "ChecksumSHA1")]
        public string ChecksumSHA1 { get; set; } = null;

        /// <summary>
        /// Checksum from SHA256.
        /// </summary>
        [XmlElement(ElementName = "ChecksumSHA256")]
        public string ChecksumSHA256 { get; set; } = null;

        /// <summary>
        /// ETag.
        /// </summary>
        [XmlElement(ElementName = "ETag")]
        public string ETag
        {
            get
            {
                return _ETag;
            }
            set
            {
                if (!String.IsNullOrEmpty(value))
                {
                    value = value.Trim();
                    if (!value.StartsWith("\"")) value = "\"" + value;
                    if (!value.EndsWith("\"")) value = value + "\"";
                }

                _ETag = value;
            }
        }

        /// <summary>
        /// Timestamp from the last modification of the resource.
        /// </summary>
        [XmlElement(ElementName = "LastModified")]
        public DateTime LastModified
        {
            get => _LastModified;
            set => _LastModified = DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        /// <summary>
        /// Part number.
        /// </summary>
        [XmlElement(ElementName = "PartNumber", IsNullable = false)]
        public int PartNumber
        {
            get
            {
                return _PartNumber;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(PartNumber));
                _PartNumber = value;
            }
        }

        /// <summary>
        /// Size.
        /// </summary>
        [XmlElement(ElementName = "Size", IsNullable = false)]
        public int Size
        {
            get
            {
                return _Size;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(Size));
                _Size = value;
            }
        }

        #endregion

        #region Private-Members

        private string _ETag = null;
        private int _PartNumber = 0;
        private int _Size = 0;
        private DateTime _LastModified = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public Part()
        {

        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeChecksumCRC32()
        {
            return !String.IsNullOrEmpty(ChecksumCRC32);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeChecksumCRC32C()
        {
            return !String.IsNullOrEmpty(ChecksumCRC32C);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeChecksumCRC64NVME()
        {
            return !String.IsNullOrEmpty(ChecksumCRC64NVME);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeChecksumSHA1()
        {
            return !String.IsNullOrEmpty(ChecksumSHA1);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeChecksumSHA256()
        {
            return !String.IsNullOrEmpty(ChecksumSHA256);
        }

        #endregion

        #region Private-Methods

        #endregion
    }
}
