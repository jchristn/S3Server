namespace S3ServerLibrary
{
    using S3ServerLibrary.S3Objects;
    using System;
    using System.IO;
    using System.Text;

    /// <summary>
    /// S3 object.
    /// </summary>
    public class S3Object : IDisposable
    {
        #region Public-Members

        /// <summary>
        /// Object key.
        /// </summary>
        public string Key { get; set; } = null;

        /// <summary>
        /// Version ID.
        /// </summary>
        public string VersionId { get; set; } = null;

        /// <summary>
        /// Indicates if this version is the latest version for the object.
        /// </summary>
        public bool IsLatest { get; set; } = true;

        /// <summary>
        /// Timestamp from the last modification of the resource.
        /// </summary>
        public DateTime LastModified
        {
            get => _LastModified;
            set => _LastModified = DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        /// <summary>
        /// ETag of the resource.
        /// </summary>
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
        public string ContentType { get; set; } = Constants.ContentTypeOctetStream;

        /// <summary>
        /// The size in bytes of the resource.
        /// </summary>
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
        /// The total size in bytes of the full object, used to build the Content-Range header on a range
        /// (206 Partial Content) response as 'bytes start-end/total'.  When null (the default), the
        /// Content-Range total is emitted as '*' (unknown).  On a range read, set <see cref="Size"/> to the
        /// number of bytes in the returned range and this to the full object size.
        /// </summary>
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

        /// <summary>
        /// Number of parts the object was uploaded in, returned in the x-amz-mp-parts-count response header when set.
        /// Amazon S3 sends it when a GetObject or HeadObject names a partNumber of an object uploaded in parts
        /// (and not for an object uploaded in one request).  Null (the default) omits the header.  Minimum value is 1.
        /// </summary>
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
        /// The class of storage where the resource resides.
        /// Valid values are STANDARD, REDUCED_REDUNDANCY, GLACIER, STANDARD_IA, ONEZONE_IA, INTELLIGENT_TIERING, DEEP_ARCHIVE, OUTPOSTS.
        /// </summary>
        public StorageClassEnum? StorageClass { get; set; } = StorageClassEnum.STANDARD;

        /// <summary>
        /// Object owner.
        /// </summary>
        public Owner Owner { get; set; } = new Owner();

        /// <summary>
        /// Restore status for archived objects, returned through the x-amz-restore response header.
        /// </summary>
        public RestoreStatus RestoreStatus { get; set; } = null;

        /// <summary>
        /// Stream containing data.
        /// </summary>
        public Stream Data
        {
            get
            {
                if (_DataStream != null) return _DataStream;
                if (_DataBytes != null)
                {
                    _DataStream = new MemoryStream();
                    _DataStream.Write(_DataBytes, 0, _DataBytes.Length);
                    _DataStream.Seek(0, SeekOrigin.Begin);
                    return _DataStream;
                }
                return null;
            }
            set
            {
                _DataStream = null;
                _DataBytes = null;

                if (value != null) _DataStream = value;
            }
        }

        /// <summary>
        /// Data in byte array form.  If the data was supplied as a stream, the stream will be fully read.  If the stream supports seeking, it will automatically seek to the beginning.
        /// </summary>
        public byte[] DataBytes
        {
            get
            {
                if (_DataBytes != null) return _DataBytes;
                if (_DataStream != null)
                {
                    _DataBytes = ReadFromStream(_DataStream, Size, 65536);
                    if (_DataStream.CanSeek) _DataStream.Seek(0, SeekOrigin.Begin);
                    return _DataBytes;
                }
                return null;
            }
            set
            {
                _DataStream = null;
                _DataBytes = null;

                if (value != null)
                {
                    _DataBytes = new byte[value.Length];
                    Buffer.BlockCopy(value, 0, _DataBytes, 0, value.Length);

                    _DataStream = new MemoryStream();
                    _DataStream.Write(_DataBytes, 0, _DataBytes.Length);
                    _DataStream.Seek(0, SeekOrigin.Begin);
                }
            }
        }

        /// <summary>
        /// Data in string form.  If the data was supplied as a stream, the stream will be fully read.  If the stream supports seeking, it will automatically seek to the beginning.
        /// </summary>
        public string DataString
        {
            get
            {
                if (DataBytes != null) return Encoding.UTF8.GetString(DataBytes);
                return null;
            }
            set
            {
                _DataStream = null;
                _DataBytes = null;

                if (!String.IsNullOrEmpty(value))
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(value);
                    _DataBytes = new byte[bytes.Length];
                    Buffer.BlockCopy(bytes, 0, _DataBytes, 0, bytes.Length);

                    _DataStream = new MemoryStream();
                    _DataStream.Write(_DataBytes, 0, _DataBytes.Length);
                    _DataStream.Seek(0, SeekOrigin.Begin);
                }
            }
        }

        #endregion

        #region Private-Members

        private bool _Disposed = false;
        private Stream _DataStream = null;
        private byte[] _DataBytes = null;
        private long _Size = 0;
        private long? _TotalSize = null;
        private int? _PartsCount = null;
        private long? _ContentRangeStart = null;
        private string _ETag = null;
        private DateTime _LastModified = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Utc);

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public S3Object()
        {

        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="versionId">Version ID.</param>
        /// <param name="isLatest">Is latest.</param>
        /// <param name="lastModified">Last modified.</param>
        /// <param name="etag">ETag.</param>
        /// <param name="size">Size.</param>
        /// <param name="owner">Owner.</param>
        /// <param name="data">Stream containing data.</param>
        /// <param name="contentType">Content type.</param>
        /// <param name="storageClass">Storage class.</param>
        public S3Object(string key, string versionId, bool isLatest, DateTime lastModified, string etag, long size, Owner owner, Stream data, string contentType = "application/octet-stream", StorageClassEnum storageClass = StorageClassEnum.STANDARD)
        {
            Key = key;
            VersionId = versionId;
            IsLatest = isLatest;
            LastModified = lastModified;
            ETag = etag;
            ContentType = contentType;
            Size = size;
            StorageClass = storageClass;
            Owner = owner;
            Data = data;
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="versionId">Version ID.</param>
        /// <param name="isLatest">Is latest.</param>
        /// <param name="lastModified">Last modified.</param>
        /// <param name="etag">ETag.</param>
        /// <param name="size">Size.</param>
        /// <param name="owner">Owner.</param>
        /// <param name="data">Stream containing data.</param>
        /// <param name="contentType">Content type.</param>
        /// <param name="storageClass">Storage class.</param>
        public S3Object(string key, string versionId, bool isLatest, DateTime lastModified, string etag, long size, Owner owner, byte[] data, string contentType = "application/octet-stream", StorageClassEnum storageClass = StorageClassEnum.STANDARD)
        {
            Key = key;
            VersionId = versionId;
            IsLatest = isLatest;
            LastModified = lastModified;
            ETag = etag;
            ContentType = contentType;
            Size = size;
            StorageClass = storageClass;
            Owner = owner;
            DataBytes = data;
        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <param name="versionId">Version ID.</param>
        /// <param name="isLatest">Is latest.</param>
        /// <param name="lastModified">Last modified.</param>
        /// <param name="etag">ETag.</param>
        /// <param name="size">Size.</param>
        /// <param name="owner">Owner.</param>
        /// <param name="data">Stream containing data.</param>
        /// <param name="contentType">Content type.</param>
        /// <param name="storageClass">Storage class.</param>
        public S3Object(string key, string versionId, bool isLatest, DateTime lastModified, string etag, long size, Owner owner, string data, string contentType = "application/octet-stream", StorageClassEnum storageClass = StorageClassEnum.STANDARD)
        {
            Key = key;
            VersionId = versionId;
            IsLatest = isLatest;
            LastModified = lastModified;
            ETag = etag;
            ContentType = contentType;
            Size = size;
            StorageClass = storageClass;
            Owner = owner;
            DataString = data;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Dispose.
        /// </summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        #endregion

        #region Private-Methods

        /// <summary>
        /// Dispose of resources.
        /// </summary>
        /// <param name="disposing">Disposing.</param>
        protected virtual void Dispose(bool disposing)
        {
            if (_Disposed) return;

            if (disposing)
            {
                if (_DataStream != null)
                {
                    _DataStream.Dispose();
                    _DataStream = null;
                }
            }

            _Disposed = true;
        }

        private static byte[] ReadFromStream(Stream stream, long count, int bufferLen)
        {
            if (count <= 0) return null;
            if (bufferLen <= 0) throw new ArgumentException("Buffer must be greater than zero bytes.");
            byte[] buffer = new byte[bufferLen];

            int read = 0;
            long bytesRemaining = count;

            using (MemoryStream ms = new MemoryStream())
            {
                while (bytesRemaining > 0)
                {
                    if (bufferLen > bytesRemaining) buffer = new byte[bytesRemaining];

                    read = stream.Read(buffer, 0, buffer.Length);
                    if (read > 0)
                    {
                        ms.Write(buffer, 0, read);
                        bytesRemaining -= read;
                    }
                    else
                    {
                        throw new IOException("Could not read from supplied stream.");
                    }
                }

                return ms.ToArray();
            }
        }

        #endregion
    }
}
