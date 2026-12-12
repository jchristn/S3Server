namespace S3ServerLibrary.S3Objects
{
    using System;
    using System.Xml.Serialization;

    /// <summary>
    /// Object metadata.
    /// </summary>
    [XmlRoot(ElementName = "Contents")]
    public class ObjectMetadata
    {
        #region Public-Members

        /// <summary>
        /// Object key.
        /// </summary>
        [XmlElement(ElementName = "Key")]
        public string Key { get; set; } = null;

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
        /// ETag of the resource.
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
        /// Content type.
        /// </summary>
        [XmlIgnore]
        public string ContentType { get; set; } = "application/octet-stream";

        /// <summary>
        /// The size in bytes of the resource.
        /// </summary>
        [XmlElement(ElementName = "Size")]
        public long Size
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

        /// <summary>
        /// The class of storage where the resource resides.
        /// </summary>
        [XmlElement(ElementName = "StorageClass")]
        public StorageClassEnum? StorageClass { get; set; } = StorageClassEnum.STANDARD;

        /// <summary>
        /// Object owner.
        /// </summary>
        [XmlElement(ElementName = "Owner")]
        public Owner Owner { get; set; } = new Owner();

        /// <summary>
        /// Restore status for archived objects, returned through the x-amz-restore response header.
        /// </summary>
        [XmlIgnore]
        public RestoreStatus RestoreStatus { get; set; } = null;

        /// <summary>
        /// Number of parts the object was uploaded in, returned in the x-amz-mp-parts-count response header when set.
        /// Amazon S3 sends it when a GetObject or HeadObject names a partNumber of an object uploaded in parts
        /// (and not for an object uploaded in one request).  Null (the default) omits the header.  Minimum value is 1.
        /// </summary>
        [XmlIgnore]
        public int? PartsCount
        {
            get
            {
                return _PartsCount;
            }
            set
            {
                if (value != null && value.Value < 1) throw new ArgumentOutOfRangeException(nameof(PartsCount));
                _PartsCount = value;
            }
        }

        /// <summary>
        /// Offset in the full object of the first byte returned, for a GetObject or HeadObject that names a partNumber
        /// (see S3Request.RequestedPartNumber).  When set together with TotalSize, and Size is greater than 0, S3Server
        /// answers 206 with Content-Range 'bytes start-(start+Size-1)/TotalSize', as Amazon S3 does for a part read;
        /// Size is the part's length.  Null (the default) sends a plain 200.  Minimum value is 0.
        /// </summary>
        [XmlIgnore]
        public long? ContentRangeStart
        {
            get
            {
                return _ContentRangeStart;
            }
            set
            {
                if (value != null && value.Value < 0) throw new ArgumentOutOfRangeException(nameof(ContentRangeStart));
                _ContentRangeStart = value;
            }
        }

        /// <summary>
        /// Total size in bytes of the full object, used with ContentRangeStart on a HeadObject that names a partNumber,
        /// where Size is the part's length.  Not serialized.  Null (the default) when not a part read.  Minimum value is 0.
        /// </summary>
        [XmlIgnore]
        public long? TotalSize
        {
            get
            {
                return _TotalSize;
            }
            set
            {
                if (value != null && value.Value < 0) throw new ArgumentOutOfRangeException(nameof(TotalSize));
                _TotalSize = value;
            }
        }

        #endregion

        #region Private-Members

        private long _Size = 0;
        private int? _PartsCount = null;
        private long? _ContentRangeStart = null;
        private long? _TotalSize = null;
        private string _ETag = null;
        private DateTime _LastModified = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ObjectMetadata()
        {

        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="lastModified">Last modified.</param>
        /// <param name="eTag">ETag.</param>
        /// <param name="size">Size.</param>
        /// <param name="owner">Owner.</param>
        /// <param name="storageClass">Storage class.</param>
        public ObjectMetadata(string key, DateTime lastModified, string eTag, long size, Owner owner, StorageClassEnum storageClass = StorageClassEnum.STANDARD)
        {
            Key = key;
            LastModified = lastModified;
            ETag = eTag;
            Size = size;
            StorageClass = storageClass;
            Owner = owner;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Helper method for XML serialization.  Owner is omitted when null, and from ListObjectsV2 responses unless the
        /// request specified fetch-owner=true, as Amazon S3 does.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeOwner()
        {
            return Owner != null && !ResponseSerializationContext.SuppressListOwner;
        }

        #endregion

        #region Private-Methods

        #endregion
    }
}
