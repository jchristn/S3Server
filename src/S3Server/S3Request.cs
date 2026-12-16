namespace S3ServerLibrary
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
    using System.IO;
    using System.Text;
    using System.Linq;
    using System.Net;
    using System.Reflection;
    using System.Text.Json.Serialization;
    using System.Threading;
    using System.Threading.Tasks;
    using PrettyId;
    using S3ServerLibrary.S3Objects;
    using WatsonWebserver.Core;

    /// <summary>
    /// S3 request.
    /// </summary>
    public class S3Request
    {
        #region Public-Members

        /// <summary>
        /// Request ID.
        /// </summary>
        public string RequestId { get; set; } = _IdGenerator.GenerateUrlSafe("req_", 32);

        /// <summary>
        /// Trace ID.
        /// </summary>
        public string TraceId { get; set; } = _IdGenerator.GenerateUrlSafe("trace_", 32);

        /// <summary>
        /// Indicates if the request includes the bucket name in the hostname or not.
        /// </summary>
        public S3RequestStyle RequestStyle { get; private set; } = S3RequestStyle.Unknown;

        /// <summary>
        /// Indicates the type of S3 request.
        /// </summary>
        public S3RequestType RequestType { get; private set; } = S3RequestType.Unknown;

        /// <summary>
        /// Indicates if the body uses either chunk layer: HTTP <c>Transfer-Encoding: chunked</c> (see TransferChunked),
        /// or the <c>aws-chunked</c> content encoding of a streaming signature (see AwsChunked).  Kept for compatibility;
        /// use TransferChunked and AwsChunked to tell the layers apart.  Default is false.
        /// </summary>
        public bool Chunked { get; set; } = false;

        /// <summary>
        /// Indicates if the request was sent with HTTP/1.1 <c>Transfer-Encoding: chunked</c>.
        /// When true, S3Server removes the HTTP chunk framing: Data returns the entity body, and reading it to the end
        /// consumes the terminal chunk so the connection can be kept alive.  Always false for HTTP/2 and HTTP/3, whose
        /// bodies have no chunk framing.  Default is false.
        /// </summary>
        public bool TransferChunked { get; private set; } = false;

        /// <summary>
        /// Indicates if the entity body is <c>aws-chunked</c>: the Content-Encoding header contains <c>aws-chunked</c>, or
        /// x-amz-content-sha256 starts with <c>STREAMING-</c>.  S3Server does not decode or verify aws-chunked framing in
        /// Data; read the frames with ReadChunk (which also fills Trailers), or decode Data yourself.  DataAsBytes and
        /// DataAsString return the decoded payload (and fill Trailers).  Default is false.
        /// S3Server verifies the seed signature (the Authorization header) of a STREAMING-AWS4-HMAC-SHA256-PAYLOAD[-TRAILER]
        /// request, but it does not verify chunk signatures (chunk-signature=...), the trailer signature
        /// (x-amz-trailer-signature), or trailing checksums anywhere: not in ReadChunk, DataAsBytes, or DataAsString, and so
        /// not for the XML bodies S3Server decodes before a callback (ACL, ownership controls, lifecycle, tagging,
        /// DeleteObjects, versioning, and the others).  An application that needs them verified must check each chunk's
        /// signature itself (Chunk.Metadata from ReadChunk, Trailers after the final chunk).
        /// </summary>
        public bool AwsChunked { get; private set; } = false;

        /// <summary>
        /// Length of the decoded payload from the x-amz-decoded-content-length header, the size of the object an
        /// aws-chunked upload carries.  Null when the header is absent or is not a non-negative integer.
        /// </summary>
        public long? DecodedContentLength { get; private set; } = null;

        /// <summary>
        /// Trailing headers of an aws-chunked body (for example <c>x-amz-checksum-crc32</c> and
        /// <c>x-amz-trailer-signature</c>), keyed case-insensitively.  Empty until ReadChunk has returned the final chunk.
        /// Never null.  Not thread-safe.
        /// </summary>
        public NameValueCollection Trailers { get; private set; } = new NameValueCollection(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// AWS region.
        /// </summary>
        public string Region { get; set; } = null;

        /// <summary>
        /// The hostname the client addressed: the Host header without its port (brackets removed from an IPv6 literal),
        /// or the request URL's host when there is no Host header.  This is the value passed to
        /// Service.FindMatchingBaseDomain and from which a virtual-hosted-style bucket name is taken; it is never the
        /// address the server is bound to.
        /// </summary>
        public string Hostname { get; set; } = null;

        /// <summary>
        /// Host header value, as sent (including any port).
        /// </summary>
        public string Host { get; set; } = null;

        /// <summary>
        /// Base domain identified in the hostname by Service.FindMatchingBaseDomain, or null.  Also set for a request to the
        /// bare base domain (Hostname equal to the base domain), which is path-style.
        /// </summary>
        public string BaseDomain { get; set; } = null;

        /// <summary>
        /// Bucket.
        /// </summary>
        public string Bucket { get; set; } = null;

        /// <summary>
        /// Object key.
        /// </summary>
        public string Key { get; set; } = null;

        /// <summary>
        /// Object key prefix.
        /// </summary>
        public string Prefix { get; set; } = null;

        /// <summary>
        /// Delimiter.
        /// </summary>
        public string Delimiter { get; set; } = null;

        /// <summary>
        /// Marker.
        /// </summary>
        public string Marker { get; set; } = null;

        /// <summary>
        /// The part a GetObject or HeadObject asks for, from the partNumber querystring parameter (1 to 10000).
        /// Null when the parameter is absent.  The callback returns that part: set S3Object.Size (or ObjectMetadata.Size)
        /// to the part's length, ContentRangeStart to its offset, TotalSize to the object's size, and PartsCount to the
        /// number of parts, and S3Server answers 206 with Content-Range and x-amz-mp-parts-count, as Amazon S3 does.
        /// For a part past the last one, throw S3Exception with ErrorCode.InvalidPartNumber (416) and set
        /// Error.ActualPartCount.  An object uploaded in one request has one part.
        /// S3Server rejects partNumber together with a Range header (400 InvalidRequest) before any callback runs.
        /// </summary>
        public int? RequestedPartNumber { get; private set; } = null;

        /// <summary>
        /// Part number from a multipart upload (UploadPart and UploadPartCopy), or the part a read asks for.
        /// Defaults to 1 when the partNumber querystring parameter is absent; see RequestedPartNumber to tell the two apart.
        /// </summary>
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
        /// Part number marker from the part-number-marker querystring parameter (ListParts).
        /// Default is 0, which lists parts from the beginning, matching Amazon S3.  Minimum value is 0.
        /// </summary>
        public int PartNumberMarker
        {
            get
            {
                return _PartNumberMarker;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(PartNumberMarker));
                _PartNumberMarker = value;
            }
        }

        /// <summary>
        /// Maximum number of keys to retrieve in an enumeration.
        /// </summary>
        public int MaxKeys
        {
            get
            {
                return _MaxKeys;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(MaxKeys));
                _MaxKeys = value;
            }
        }

        /// <summary>
        /// Maximum number of parts to retrieve in an enumeration.
        /// </summary>
        public int MaxParts
        {
            get
            {
                return _MaxParts;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(MaxParts));
                _MaxParts = value;
            }
        }

        /// <summary>
        /// Object version ID.
        /// </summary>
        public string VersionId { get; set; } = null;

        /// <summary>
        /// Upload ID.
        /// </summary>
        public string UploadId { get; set; } = null;

        /// <summary>
        /// The form fields of a browser-based POST upload (ObjectPost) that precede the file part, in the order sent.
        /// Names are matched without regard to case, as Amazon S3 does (PostFields["KEY"] finds a "key" field).  Values are
        /// as sent, before ${filename} substitution (see PostFieldsResolved for the values to check the policy against and
        /// to store).  Fields after the file part are ignored, as Amazon S3 does.  Empty for other requests.  Never null.
        /// The object's Content-Type, Cache-Control, x-amz-meta-* and similar settings arrive here, not in the headers.
        /// </summary>
        public NameValueCollection PostFields { get; private set; } = new NameValueCollection(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// PostFields with ${filename} in every value replaced by PostFileBaseName, as Amazon S3 applies the fields
        /// (for example Content-Disposition, success_action_redirect, and x-amz-meta-*) and checks the policy's conditions
        /// against them: pass these to PostPolicy.Evaluate.  Key is the resolved key field.
        /// Empty for other requests.  Never null.
        /// </summary>
        public NameValueCollection PostFieldsResolved { get; private set; } = new NameValueCollection(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The content of the file part of a browser-based POST upload (ObjectPost), read from the request body as it is
        /// read, without buffering the file.  Returns 0 at the end of the file part; throws IOException if the body ends
        /// first, and S3Exception (EntityTooLarge) past OperationLimits.MaxPutObjectSize, which S3Server answers with.
        /// Null for other requests.  Not thread-safe; read it once.
        /// </summary>
        [JsonIgnore]
        public Stream PostFile { get; private set; } = null;

        /// <summary>
        /// The filename the file part of a browser-based POST upload carried in its Content-Disposition, as sent (a browser
        /// may send a path such as C:\fakepath\a.txt), or null.
        /// </summary>
        public string PostFileName { get; private set; } = null;

        /// <summary>
        /// PostFileName after its last '/' or '\', the name Amazon S3 substitutes for ${filename}, or null.
        /// </summary>
        public string PostFileBaseName { get; private set; } = null;

        /// <summary>
        /// The Content-Type header of the file part of a browser-based POST upload, or null.  Amazon S3 takes the object's
        /// content type from the Content-Type form field (PostFields), not from this.
        /// </summary>
        public string PostFileContentType { get; private set; } = null;

        /// <summary>
        /// The decoded policy document of a browser-based POST upload, or null when the form has none.  S3Server decodes
        /// it, verifies its signature, and enforces its content-length-range while PostFile is read (EntityTooLarge,
        /// EntityTooSmall); evaluating its expiration and other conditions is the application's job (see
        /// PostPolicy.Evaluate).
        /// </summary>
        public PostPolicy PostPolicy
        {
            get
            {
                return _PostPolicy;
            }
            internal set
            {
                _PostPolicy = value;
                if (value != null && PostFile is PostFileStream file)
                {
                    value.GetContentLengthRange(out long? minimum, out long? maximum);
                    file.SetLengthRange(minimum, maximum);
                }
            }
        }

        private PostPolicy _PostPolicy = null;

        /// <summary>
        /// For a request of type Unsupported, the Amazon S3 subresource it named (for example cors), so DefaultRequestHandler
        /// can implement it.  Null for every other request.
        /// </summary>
        public string UnsupportedSubresource { get; private set; } = null;

        /// <summary>
        /// Authorization header string, in full.
        /// </summary>
        public string Authorization { get; set; } = null;

        /// <summary>
        /// Signature version from authorization header.
        /// </summary>
        public S3SignatureVersion SignatureVersion { get; set; } = S3SignatureVersion.Unknown;

        /// <summary>
        /// Signature from authorization header.
        /// </summary>
        public string Signature { get; set; } = null;

        /// <summary>
        /// Content type.
        /// </summary>
        public string ContentType { get; set; } = null;

        /// <summary>
        /// Content MD5 hash from request headers.
        /// </summary>
        public string ContentMd5 { get; set; } = null;

        /// <summary>
        /// Checksum algorithm from the x-amz-checksum-algorithm request header (for example CRC64NVME on
        /// CreateMultipartUpload), or null.
        /// </summary>
        public string ChecksumAlgorithm { get; set; } = null;

        /// <summary>
        /// Checksum type from the x-amz-checksum-type request header, COMPOSITE or FULL_OBJECT (CreateMultipartUpload
        /// and CompleteMultipartUpload), or null.
        /// </summary>
        public string ChecksumType { get; set; } = null;

        /// <summary>
        /// Content SHA256 hash from request headers.
        /// </summary>
        public string ContentSha256 { get; set; } = null;

        /// <summary>
        /// Content length.
        /// </summary>
        public long ContentLength
        {
            get
            {
                if (_HttpRequest != null) return _HttpRequest.ContentLength;
                return 0;
            }
        }

        /// <summary>
        /// Date parameter.
        /// </summary>
        public string Date { get; set; } = null;

        /// <summary>
        /// Expiration parameter from authorization header.
        /// </summary>
        public string Expires { get; set; } = null;

        /// <summary>
        /// Access key, parsed from authorization header.
        /// </summary>
        public string AccessKey { get; set; } = null;

        /// <summary>
        /// Start value from the Range header.
        /// </summary>
        public long? RangeStart
        {
            get
            {
                return _RangeStart;
            }
            set
            {
                if (value != null && value.Value < 0)
                    throw new ArgumentOutOfRangeException(nameof(RangeStart));
                _RangeStart = value;
            }
        }

        /// <summary>
        /// End value from the Range header.
        /// </summary>
        public long? RangeEnd
        {
            get
            {
                return _RangeEnd;
            }
            set
            {
                if (value != null && value.Value < 0)
                    throw new ArgumentOutOfRangeException(nameof(RangeEnd));
                _RangeEnd = value;
            }
        }

        /// <summary>
        /// Suffix length from a suffix Range header (<c>bytes=-N</c>), meaning the last N bytes of the object.
        /// When set, RangeStart and RangeEnd are null.  Null when the Range header is absent, unparseable, or not a suffix range.
        /// Minimum value is 0.
        /// </summary>
        public long? RangeSuffixLength
        {
            get
            {
                return _RangeSuffixLength;
            }
            set
            {
                if (value != null && value.Value < 0)
                    throw new ArgumentOutOfRangeException(nameof(RangeSuffixLength));
                _RangeSuffixLength = value;
            }
        }

        /// <summary>
        /// Continuation token from the continuation-token querystring parameter (ListObjectsV2 and ListBuckets), URL-decoded.
        /// Null when not supplied.  The token is opaque to S3Server: the callback that issued it decides whether it is valid
        /// (Amazon S3 answers an invalid ListBuckets token with 400 InvalidArgument, "The continuation token provided is incorrect").
        /// </summary>
        public string ContinuationToken { get; set; } = null;

        /// <summary>
        /// Maximum number of buckets a ListBuckets response may contain, from the max-buckets querystring parameter.
        /// Null when not supplied, in which case Amazon S3 returns every bucket.  Minimum value is 1, maximum is 10000;
        /// S3Server rejects other values on ListBuckets with 400 InvalidArgument before any callback runs.
        /// </summary>
        public int? MaxBuckets
        {
            get
            {
                return _MaxBuckets;
            }
            set
            {
                if (value != null && (value.Value < 1 || value.Value > 10000)) throw new ArgumentOutOfRangeException(nameof(MaxBuckets));
                _MaxBuckets = value;
            }
        }

        /// <summary>
        /// Region filter for ListBuckets, from the bucket-region querystring parameter, URL-decoded.  Null when not supplied.
        /// The callback returns only buckets in this region.  S3Server does not validate region names
        /// (Amazon S3 answers an unknown region with 400 InvalidArgument, "Argument value {region} is not a valid AWS Region").
        /// </summary>
        public string BucketRegion { get; set; } = null;

        /// <summary>
        /// Key marker from the key-marker querystring parameter (ListObjectVersions and ListMultipartUploads), URL-decoded.
        /// Null when not supplied.
        /// </summary>
        public string KeyMarker { get; set; } = null;

        /// <summary>
        /// Version ID marker from the version-id-marker querystring parameter (ListObjectVersions), URL-decoded.
        /// Null when not supplied.
        /// </summary>
        public string VersionIdMarker { get; set; } = null;

        /// <summary>
        /// Upload ID marker from the upload-id-marker querystring parameter (ListMultipartUploads), URL-decoded.
        /// Null when not supplied.
        /// </summary>
        public string UploadIdMarker { get; set; } = null;

        /// <summary>
        /// Maximum number of uploads to return, from the max-uploads querystring parameter (ListMultipartUploads).
        /// Default is 1000.  Minimum value is 0.
        /// </summary>
        public int MaxUploads
        {
            get
            {
                return _MaxUploads;
            }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(MaxUploads));
                _MaxUploads = value;
            }
        }

        /// <summary>
        /// Encoding type requested for a listing, from the encoding-type querystring parameter.
        /// The only value Amazon S3 accepts is "url"; any other value on a listing request is rejected with InvalidArgument.
        /// When "url", S3Server URL-encodes the keys, prefixes, delimiters, and markers in the listing response and sets
        /// EncodingType in the response, unless the callback already set EncodingType on its result.  Null when not supplied.
        /// </summary>
        public string EncodingType { get; set; } = null;

        /// <summary>
        /// Error found while validating the request (for example an invalid max-keys value or a malformed x-amz-copy-source header).
        /// S3Server returns it to the client before invoking any handler.  Null when the request is valid.
        /// </summary>
        [JsonIgnore]
        public S3Exception ValidationError { get; private set; } = null;

        /// <summary>
        /// Set when a Signature Version 4 Authorization header lacks one of its components or has an empty one, and null otherwise.
        /// The header is not refused while the request is parsed, because a server with signature validation disabled does not
        /// use it; S3Server answers with this error when EnableSignatures is true.
        /// </summary>
        internal S3Exception AuthorizationError { get; private set; } = null;

        /// <summary>
        /// Start-after key from a ListObjectsV2 request (the <c>start-after</c> querystring parameter), URL-decoded.
        /// Null when not supplied.
        /// </summary>
        public string StartAfter { get; set; } = null;

        /// <summary>
        /// Indicates whether a ListObjectsV2 request asked for owner information (<c>fetch-owner=true</c>).
        /// Default is false.
        /// </summary>
        public bool FetchOwner { get; set; } = false;

        /// <summary>
        /// Source bucket parsed from the x-amz-copy-source header, URL-decoded.
        /// Null unless the request is a copy (ObjectCopy or ObjectUploadPartCopy).
        /// </summary>
        public string CopySourceBucket { get; set; } = null;

        /// <summary>
        /// Source object key parsed from the x-amz-copy-source header, URL-decoded.
        /// Null unless the request is a copy (ObjectCopy or ObjectUploadPartCopy).
        /// </summary>
        public string CopySourceKey { get; set; } = null;

        /// <summary>
        /// Source version ID parsed from the <c>versionId</c> parameter of the x-amz-copy-source header.
        /// Null when the header does not name a version.
        /// </summary>
        public string CopySourceVersionId { get; set; } = null;

        /// <summary>
        /// First byte of the source range from the x-amz-copy-source-range header (UploadPartCopy).
        /// Null when the header is absent.  Minimum value is 0.
        /// </summary>
        public long? CopySourceRangeStart
        {
            get
            {
                return _CopySourceRangeStart;
            }
            set
            {
                if (value != null && value.Value < 0)
                    throw new ArgumentOutOfRangeException(nameof(CopySourceRangeStart));
                _CopySourceRangeStart = value;
            }
        }

        /// <summary>
        /// Last byte (inclusive) of the source range from the x-amz-copy-source-range header (UploadPartCopy).
        /// Null when the header is absent.  Minimum value is 0.
        /// </summary>
        public long? CopySourceRangeEnd
        {
            get
            {
                return _CopySourceRangeEnd;
            }
            set
            {
                if (value != null && value.Value < 0)
                    throw new ArgumentOutOfRangeException(nameof(CopySourceRangeEnd));
                _CopySourceRangeEnd = value;
            }
        }

        /// <summary>
        /// Entity tags from the If-Match header, exactly as sent (quotes and any <c>W/</c> prefix preserved), or a single <c>*</c>.
        /// Null when the header is absent.
        /// Evaluation is the responsibility of the callback.  Per RFC 9110 section 13.2.2, evaluate in this order:
        /// If-Match (failure: 412 PreconditionFailed), then If-Unmodified-Since only when If-Match is absent (failure: 412),
        /// then If-None-Match (failure: 304 NotModified for GET and HEAD, otherwise 412),
        /// then If-Modified-Since only when If-None-Match is absent and the method is GET or HEAD (failure: 304 NotModified).
        /// If-Match uses strong comparison; If-None-Match uses weak comparison.
        /// </summary>
        public List<string> IfMatch { get; set; } = null;

        /// <summary>
        /// Entity tags from the If-None-Match header, exactly as sent (quotes and any <c>W/</c> prefix preserved), or a single <c>*</c>.
        /// Null when the header is absent.  See IfMatch for the evaluation order.
        /// </summary>
        public List<string> IfNoneMatch { get; set; } = null;

        /// <summary>
        /// Timestamp (UTC) from the If-Modified-Since header.
        /// Null when the header is absent or not a valid HTTP date (RFC 9110 requires an invalid date to be ignored).
        /// See IfMatch for the evaluation order.
        /// </summary>
        public DateTime? IfModifiedSince { get; set; } = null;

        /// <summary>
        /// Timestamp (UTC) from the If-Unmodified-Since header.
        /// Null when the header is absent or not a valid HTTP date (RFC 9110 requires an invalid date to be ignored).
        /// See IfMatch for the evaluation order.
        /// </summary>
        public DateTime? IfUnmodifiedSince { get; set; } = null;

        /// <summary>
        /// Entity tags from the x-amz-copy-source-if-match header.  Null when absent.
        /// Applies to the copy source.  A failed condition should be answered with 412 PreconditionFailed.
        /// </summary>
        public List<string> CopySourceIfMatch { get; set; } = null;

        /// <summary>
        /// Entity tags from the x-amz-copy-source-if-none-match header.  Null when absent.
        /// Applies to the copy source.  A failed condition should be answered with 412 PreconditionFailed.
        /// </summary>
        public List<string> CopySourceIfNoneMatch { get; set; } = null;

        /// <summary>
        /// Timestamp (UTC) from the x-amz-copy-source-if-modified-since header.  Null when absent or not a valid HTTP date.
        /// Applies to the copy source.  A failed condition should be answered with 412 PreconditionFailed.
        /// </summary>
        public DateTime? CopySourceIfModifiedSince { get; set; } = null;

        /// <summary>
        /// Timestamp (UTC) from the x-amz-copy-source-if-unmodified-since header.  Null when absent or not a valid HTTP date.
        /// Applies to the copy source.  A failed condition should be answered with 412 PreconditionFailed.
        /// </summary>
        public DateTime? CopySourceIfUnmodifiedSince { get; set; } = null;

        /// <summary>
        /// Indicates if the request is a service request.
        /// </summary>
        public bool IsServiceRequest
        {
            get
            {
                if (RequestType == S3RequestType.ListBuckets)
                {
                    return true;
                }
                else
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Indicates if the request is a bucket request.
        /// </summary>
        public bool IsBucketRequest
        {
            get
            {
                if (RequestType == S3RequestType.BucketDelete
                    || RequestType == S3RequestType.BucketDeleteTags
                    || RequestType == S3RequestType.BucketDeleteWebsite
                    || RequestType == S3RequestType.BucketExists
                    || RequestType == S3RequestType.BucketRead
                    || RequestType == S3RequestType.BucketReadAcl
                    || RequestType == S3RequestType.BucketReadLocation
                    || RequestType == S3RequestType.BucketReadLogging
                    || RequestType == S3RequestType.BucketReadTags
                    || RequestType == S3RequestType.BucketReadVersioning
                    || RequestType == S3RequestType.BucketReadVersions
                    || RequestType == S3RequestType.BucketReadWebsite
                    || RequestType == S3RequestType.BucketWrite
                    || RequestType == S3RequestType.BucketWriteAcl
                    || RequestType == S3RequestType.BucketWriteLogging
                    || RequestType == S3RequestType.BucketWriteTags
                    || RequestType == S3RequestType.BucketWriteVersioning
                    || RequestType == S3RequestType.BucketWriteWebsite
                    || RequestType == S3RequestType.BucketReadOwnershipControls
                    || RequestType == S3RequestType.BucketWriteOwnershipControls
                    || RequestType == S3RequestType.BucketDeleteOwnershipControls
                    || RequestType == S3RequestType.BucketReadLifecycle
                    || RequestType == S3RequestType.BucketWriteLifecycle
                    || RequestType == S3RequestType.BucketDeleteLifecycle)
                {
                    return true;
                }
                else
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Indicates if the request is an object request.
        /// </summary>
        public bool IsObjectRequest
        {
            get
            {
                if (RequestType == S3RequestType.ObjectDelete
                    || RequestType == S3RequestType.ObjectDeleteMultiple
                    || RequestType == S3RequestType.ObjectDeleteTags
                    || RequestType == S3RequestType.ObjectExists
                    || RequestType == S3RequestType.ObjectRead
                    || RequestType == S3RequestType.ObjectReadAcl
                    || RequestType == S3RequestType.ObjectReadLegalHold
                    || RequestType == S3RequestType.ObjectReadRange
                    || RequestType == S3RequestType.ObjectReadRetention
                    || RequestType == S3RequestType.ObjectReadTags
                    || RequestType == S3RequestType.ObjectRestore
                    || RequestType == S3RequestType.ObjectWrite
                    || RequestType == S3RequestType.ObjectWriteAcl
                    || RequestType == S3RequestType.ObjectWriteLegalHold
                    || RequestType == S3RequestType.ObjectWriteRetention
                    || RequestType == S3RequestType.ObjectWriteTags
                    || RequestType == S3RequestType.ObjectCopy
                    || RequestType == S3RequestType.ObjectPost)
                {
                    return true;
                }
                else
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Indicates if the request is a multipart upload request.
        /// </summary>
        public bool IsMultipartUploadRequest
        {
            get
            {
                if (RequestType == S3RequestType.BucketReadMultipartUploads
                    || RequestType == S3RequestType.ObjectAbortMultipartUpload
                    || RequestType == S3RequestType.ObjectCompleteMultipartUpload
                    || RequestType == S3RequestType.ObjectCreateMultipartUpload
                    || RequestType == S3RequestType.ObjectDeleteMultiple
                    || RequestType == S3RequestType.ObjectReadParts
                    || RequestType == S3RequestType.ObjectUploadPart
                    || RequestType == S3RequestType.ObjectUploadPartCopy)
                {
                    return true;
                }
                else
                {
                    return false;
                }
            }
        }

        /// <summary>
        /// Lists the permission typically required for this type of request.
        /// See https://docs.aws.amazon.com/AmazonS3/latest/dev/acl-overview.html for details.
        /// </summary>
        public S3PermissionType PermissionsRequired
        {
            get
            {
                switch (RequestType)
                {
                    case S3RequestType.BucketDelete:
                    case S3RequestType.BucketDeleteTags:
                    case S3RequestType.BucketDeleteWebsite:
                    case S3RequestType.BucketWrite:
                    case S3RequestType.BucketWriteLogging:
                    case S3RequestType.BucketWriteTags:
                    case S3RequestType.BucketWriteVersioning:
                    case S3RequestType.BucketWriteWebsite:
                    case S3RequestType.BucketWriteLifecycle:
                    case S3RequestType.BucketDeleteLifecycle:
                        return S3PermissionType.BucketWrite;

                    case S3RequestType.BucketExists:
                    case S3RequestType.BucketRead:
                    case S3RequestType.BucketReadLocation:
                    case S3RequestType.BucketReadLogging:
                    case S3RequestType.BucketReadTags:
                    case S3RequestType.BucketReadVersioning:
                    case S3RequestType.BucketReadVersions:
                    case S3RequestType.BucketReadWebsite:
                    case S3RequestType.BucketReadLifecycle:
                        return S3PermissionType.BucketRead;

                    case S3RequestType.BucketReadAcl:
                    case S3RequestType.BucketReadOwnershipControls:
                        return S3PermissionType.BucketReadAcp;

                    case S3RequestType.BucketWriteAcl:
                    case S3RequestType.BucketWriteOwnershipControls:
                    case S3RequestType.BucketDeleteOwnershipControls:
                        return S3PermissionType.BucketWriteAcp;

                    case S3RequestType.ObjectExists:
                    case S3RequestType.ObjectRead:
                    case S3RequestType.ObjectReadLegalHold:
                    case S3RequestType.ObjectReadRange:
                    case S3RequestType.ObjectReadRetention:
                    case S3RequestType.ObjectReadTags:
                        return S3PermissionType.ObjectRead;

                    case S3RequestType.ObjectDelete:
                    case S3RequestType.ObjectDeleteMultiple:
                    case S3RequestType.ObjectDeleteTags:
                    case S3RequestType.ObjectRestore:
                    case S3RequestType.ObjectPost:
                    case S3RequestType.ObjectWrite:
                    case S3RequestType.ObjectCopy:
                    case S3RequestType.ObjectWriteLegalHold:
                    case S3RequestType.ObjectWriteRetention:
                    case S3RequestType.ObjectWriteTags:
                        return S3PermissionType.BucketWrite;

                    case S3RequestType.ObjectReadAcl:
                        return S3PermissionType.ObjectReadAcp;

                    case S3RequestType.ObjectWriteAcl:
                        return S3PermissionType.ObjectWriteAcp;

                    case S3RequestType.ListBuckets:
                    case S3RequestType.Unknown:
                    default:
                        return S3PermissionType.NotApplicable;
                }
            }
        }

        /// <summary>
        /// List of signed headers.
        /// </summary>
        [JsonPropertyOrder(998)]
        public List<string> SignedHeaders
        {
            get
            {
                return _SignedHeaders;
            }
            set
            {
                if (value == null) _SignedHeaders = new List<string>();
                else _SignedHeaders = value;
            }
        }

        /// <summary>
        /// Stream containing the request's entity body, on every protocol.  For an HTTP/1.1 request sent with
        /// <c>Transfer-Encoding: chunked</c> the HTTP chunk framing is removed: the stream returns the body and then 0
        /// after the terminal chunk, and throws IOException if the connection ends or the framing breaks before it.  An
        /// aws-chunked body (AwsChunked) is returned with its aws-chunked framing, which the application decodes, or reads
        /// frame by frame with ReadChunk.  Forward-only; read it once, and do not mix it with ReadChunk.
        /// S3Server does not dispose this stream; the webserver owns the connection it reads from.
        /// <para>
        /// Signed payloads: when signature validation accepts a Signature Version 4 request whose x-amz-content-sha256 is a
        /// body hash (not UNSIGNED-PAYLOAD or a STREAMING-* value), this stream computes the SHA-256 of the body as it is
        /// read, without buffering it, so bodies of any size are verified.  The read that reaches the end of the body (the
        /// read that returns the last byte of the declared Content-Length, or, for a body without one, the read that returns
        /// 0) compares the hash and, when it differs, throws S3Exception with 400 XAmzContentSHA256Mismatch (Amazon S3's
        /// code, message, ClientComputedContentSHA256, and S3ComputedContentSHA256) instead of returning; a body shorter
        /// than its Content-Length throws S3Exception with IncompleteBody.  S3Server answers with that error even if the
        /// callback catches it.  The check runs only when the body is read to its end, so a callback that streams Data must
        /// read the whole body (Content-Length bytes, or until a read returns 0), and must not commit (make visible, or
        /// replace an existing object with) what it stored until that final read has returned: write to a temporary
        /// location, read to the end, then commit.  DataAsBytes, DataAsString, and ReadChunk perform the same check.
        /// </para>
        /// </summary>
        /// <exception cref="S3Exception">Thrown by a read at the end of a signed payload whose hash differs
        /// (XAmzContentSHA256Mismatch) or that ended early (IncompleteBody).</exception>
        [JsonIgnore]
        public Stream Data { get; private set; } = null;

        /// <summary>
        /// The decoded entity body as a UTF-8 string (see DataAsBytes).  Fully reads the data stream.
        /// </summary>
        /// <exception cref="S3Exception">The aws-chunked framing is malformed or ends early (IncompleteBody).</exception>
        [JsonIgnore]
        public string DataAsString
        {
            get
            {
                byte[] bytes = DataAsBytes;
                if (bytes == null) return null;
                return Encoding.UTF8.GetString(bytes);
            }
        }

        /// <summary>
        /// The decoded entity body as a byte array.  Fully reads the data stream; later reads return the same bytes.
        /// Both chunk layers are removed: the HTTP framing of a <c>Transfer-Encoding: chunked</c> request, and the
        /// aws-chunked framing of a streaming-signature body (AwsChunked), whose trailing headers are added to Trailers.
        /// S3Server reads XML request bodies (ACLs, ownership controls, tagging, lifecycle, and the others) this way, so a
        /// client may send any of them aws-chunked.  Chunk signatures, the trailer signature, and trailing checksums are
        /// not verified (see AwsChunked).  A signed payload hash is verified (see Data).  Do not mix with reading Data or
        /// ReadChunk.  A body larger than a .NET byte array holds (about 2 GiB) cannot be buffered: read Data instead.
        /// </summary>
        /// <exception cref="S3Exception">The aws-chunked framing is malformed or ends early (IncompleteBody), or a signed
        /// payload's hash differs (XAmzContentSHA256Mismatch).</exception>
        /// <exception cref="InvalidOperationException">The body's Content-Length is larger than a byte array holds.</exception>
        [JsonIgnore]
        public byte[] DataAsBytes
        {
            get
            {
                if (_DecodedBody != null) return _DecodedBody;
                if (_HttpRequest == null) return null;

                if (!_HttpRequest.ChunkedTransfer && _HttpRequest.ContentLength > _MaxBufferedBodyLength)
                    throw new InvalidOperationException(
                        "The request body is " + _HttpRequest.ContentLength + " bytes, more than a byte array holds; read S3Request.Data instead of DataAsBytes or DataAsString.");

                if (_PayloadHash != null)
                {
                    _DecodedBody = ReadVerifiedBody();
                    return _DecodedBody;
                }

                byte[] raw = _HttpRequest.DataAsBytes;
                if (raw == null || !AwsChunked)
                {
                    _DecodedBody = raw;
                    return raw;
                }

                _DecodedBody = DecodeAwsChunked(raw);
                return _DecodedBody;
            }
        }

        #endregion

        #region Private-Members

        private static IdGenerator _IdGenerator = new IdGenerator();

        private string _Header = "[S3Request] ";
        private HttpRequestBase _HttpRequest = null;
        private Action<string> _Logger = null;
        private List<string> _SignedHeaders = new List<string>();

        private Dictionary<object, object> _UserMetadata = new Dictionary<object, object>();

        private int _MaxKeys = 1000;
        private int _MaxParts = 1000;
        private int _PartNumber = 1;
        private int _PartNumberMarker = 0;
        private int _MaxUploads = 1000;
        private int? _MaxBuckets = null;
        private bool _CopySourceHeaderPresent = false;
        private long? _RangeStart = null;
        private long? _RangeEnd = null;
        private long? _RangeSuffixLength = null;
        private long? _CopySourceRangeStart = null;
        private long? _CopySourceRangeEnd = null;

        private Func<string, string> _FindMatchingBaseDomain = null;
        private HttpChunkedRequestStream _ChunkedBody = null;
        private byte[] _DecodedBody = null;
        private S3Exception _BodyError = null;
        private PayloadHashStream _PayloadHash = null;
        private static readonly PropertyInfo _BodyCompleteProperty = FindBodyCompleteProperty();

        // Array.MaxLength (byte arrays) on .NET 6 and later.
        private const long _MaxBufferedBodyLength = 0x7FFFFFC7;
        private const int _ReadChunkSize = 65536;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public S3Request()
        {
        }

        /// <summary>
        /// Instantiates the object.
        /// </summary>
        /// <param name="ctx">S3 context.</param>
        /// <param name="baseDomainFinder">Callback to invoke to find a base domain for a given hostname, used with virtual hosted style URLs.</param> 
        /// <param name="logger">Method to invoke to send log messages.</param> 
        public S3Request(S3Context ctx, Func<string, string> baseDomainFinder = null, Action<string> logger = null)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));
            if (ctx.Http == null) throw new ArgumentNullException(nameof(ctx.Http));

            _HttpRequest = ctx.Http.Request;
            _Logger = logger;
            _FindMatchingBaseDomain = baseDomainFinder;

            ParseHttpContext();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Determine if a header exists.
        /// </summary>
        /// <param name="key">Header key.</param>
        /// <returns>True if exists.</returns>
        public bool HeaderExists(string key)
        {
            if (String.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));

            if (_HttpRequest != null)
            {
                return _HttpRequest.HeaderExists(key);
            }

            return false;
        }

        /// <summary>
        /// Determine if a querystring entry exists.
        /// </summary>
        /// <param name="key">Querystring key.</param>
        /// <returns>True if exists.</returns>
        public bool QuerystringExists(string key)
        {
            if (String.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));

            if (_HttpRequest != null)
            {
                return _HttpRequest.QuerystringExists(key);
            }

            return false;
        }

        /// <summary>
        /// Retrieve a header (or querystring) value.
        /// </summary>
        /// <param name="key">Key.</param>
        /// <returns>Value.</returns>
        public string RetrieveHeaderValue(string key)
        {
            if (String.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));

            if (_HttpRequest != null)
            {
                return _HttpRequest.RetrieveHeaderValue(key);
            }

            return null;
        }

        /// <summary>
        /// Retrieve a querystring value, URL-decoded (for example, <c>a%2Fb%20c</c> is returned as <c>a/b c</c>).
        /// Use this method rather than reading <c>ctx.Http.Request.Query.Elements</c>, which holds the raw, percent-encoded values.
        /// </summary>
        /// <param name="key">Key.  Cannot be null or empty.</param>
        /// <returns>Decoded value, or null if the key is not present.</returns>
        /// <exception cref="ArgumentNullException">Thrown if key is null or empty.</exception>
        public string RetrieveQueryValue(string key)
        {
            if (String.IsNullOrEmpty(key)) throw new ArgumentNullException(nameof(key));

            if (_HttpRequest != null)
            {
                return _HttpRequest.RetrieveQueryValue(key);
            }

            return null;
        }

        private string RetrieveFirstQueryValue(params string[] keys)
        {
            if (keys == null || keys.Length < 1) return null;

            foreach (string key in keys)
            {
                if (String.IsNullOrEmpty(key)) continue;

                if (QuerystringExists(key))
                    return RetrieveQueryValue(key);
            }

            return null;
        }

        private bool QuerystringExistsAny(params string[] keys)
        {
            if (keys == null || keys.Length < 1) return false;

            foreach (string key in keys)
            {
                if (String.IsNullOrEmpty(key)) continue;
                if (QuerystringExists(key)) return true;
            }

            return false;
        }

        private bool TryRetrieveQueryInt(out int value, params string[] keys)
        {
            value = 0;
            string stringValue = RetrieveFirstQueryValue(keys);

            if (String.IsNullOrEmpty(stringValue))
                return false;

            // Parsing is lenient here; values that are invalid for the operation are rejected by ValidateQueryParameters
            // once the request type is known, because Amazon S3 ignores parameters an operation does not use.
            return Int32.TryParse(stringValue, NumberStyles.None, CultureInfo.InvariantCulture, out value);
        }

        /// <summary>
        /// Read the next chunk of the request body, from the innermost chunk layer the application has not been given
        /// decoded.  For an aws-chunked body (AwsChunked), this is the next aws-chunked frame, read from the de-framed
        /// body, whether or not the request also used <c>Transfer-Encoding: chunked</c>; Chunk.Metadata holds the text after
        /// ';' (for example <c>chunk-signature=...</c>), and after the final frame Trailers holds the trailing headers.
        /// Otherwise, for a <c>Transfer-Encoding: chunked</c> body, this is the next HTTP chunk.
        /// Otherwise (a body sent with Content-Length), this is the next block of up to 64 KiB of Data, and the final chunk
        /// is an empty chunk with IsFinal true.
        /// Continue until Chunk.IsFinal is true.  Do not mix with reading Data.  Not thread-safe.
        /// S3Server does not verify chunk signatures, the trailer signature, or trailing checksums (see AwsChunked).  A
        /// signed payload hash is verified (see Data): reading the final chunk throws XAmzContentSHA256Mismatch when the
        /// body's hash differs, so do not commit what was stored until the final chunk has been returned.
        /// </summary>
        /// <returns>Chunk.</returns>
        /// <exception cref="IOException">The body ended or its framing broke before the final chunk.</exception>
        /// <exception cref="S3Exception">The body exceeded a size limit S3Server enforces (EntityTooLarge).</exception>
        public Task<Chunk> ReadChunk()
        {
            return ReadChunk(CancellationToken.None);
        }

        /// <summary>
        /// Read the next chunk of the request body.  See ReadChunk().
        /// </summary>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Chunk.</returns>
        /// <exception cref="IOException">The body ended or its framing broke before the final chunk.</exception>
        /// <exception cref="S3Exception">The body exceeded a size limit S3Server enforces (EntityTooLarge), the trailers
        /// after the final aws-chunked frame are not the ones x-amz-trailer names (MalformedTrailerError, as Amazon S3
        /// answers; store nothing), or a signed payload's hash differs (XAmzContentSHA256Mismatch; store nothing).</exception>
        /// <exception cref="OperationCanceledException">The token was canceled.</exception>
        public async Task<Chunk> ReadChunk(CancellationToken token)
        {
            if (_HttpRequest == null) throw new InvalidOperationException("HTTP context not supplied in the S3 request object.");

            if (AwsChunked && Data != null)
            {
                try
                {
                    Chunk awsChunk = await AwsChunkReader.ReadAsync(Data, Trailers, token).ConfigureAwait(false);

                    // Consume the HTTP terminal chunk behind the final aws-chunked frame, so the webserver sees a complete
                    // body and can keep the connection alive.
                    if (awsChunk.IsFinal && _ChunkedBody != null)
                    {
                        byte[] drain = new byte[256];
                        while (await _ChunkedBody.ReadAsync(drain, 0, drain.Length, token).ConfigureAwait(false) > 0) { }
                    }

                    if (awsChunk.IsFinal) CheckTrailers();
                    return awsChunk;
                }
                catch (IOException)
                {
                    if (_BodyError == null && (_ChunkedBody == null || _ChunkedBody.Failure == null))
                        _BodyError = new S3Exception(new Error(ErrorCode.IncompleteBody));
                    throw;
                }
            }

            if (_ChunkedBody != null)
            {
                Chunk httpChunk = await _ChunkedBody.ReadChunkAsync(token).ConfigureAwait(false);
                if (_PayloadHash != null)
                {
                    _PayloadHash.Observe(httpChunk.Data);
                    if (httpChunk.IsFinal) _PayloadHash.Complete();
                }

                return httpChunk;
            }

            if (!_HttpRequest.ChunkedTransfer && (_HttpRequest.Protocol == HttpProtocol.Http1 || _PayloadHash != null))
            {
                // A body sent with Content-Length has no chunks; return Data (which verifies a signed payload) in blocks.
                Chunk block = new Chunk();
                if (Data == null)
                {
                    block.Data = Array.Empty<byte>();
                    block.Length = 0;
                    block.IsFinal = true;
                    return block;
                }

                byte[] buffer = new byte[_ReadChunkSize];
                int read = await Data.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
                if (read < buffer.Length) Array.Resize(ref buffer, Math.Max(read, 0));
                block.Data = buffer;
                block.Length = buffer.Length;
                block.IsFinal = read < 1;
                return block;
            }

            return await _HttpRequest.ReadChunk(token).ConfigureAwait(false);
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Record the error S3Server answers with when reading the body fails.
        /// </summary>
        /// <param name="error">Error.</param>
        internal void SetBodyError(S3Exception error)
        {
            if (_BodyError == null) _BodyError = error;
        }

        /// <summary>
        /// Verify the body against the x-amz-content-sha256 hash the client signed as it is read (see Data).  An empty body
        /// sent with Content-Length is verified at once.
        /// </summary>
        /// <param name="expected">The signed payload hash: 64 hexadecimal digits.</param>
        /// <exception cref="S3Exception">The body is empty and the hash is not the empty body's (XAmzContentSHA256Mismatch).</exception>
        internal void VerifyPayloadHash(string expected)
        {
            if (_PayloadHash != null || String.IsNullOrEmpty(expected)) return;

            long? declared = null;
            if (_HttpRequest != null && _HttpRequest.Protocol == HttpProtocol.Http1 && !_HttpRequest.ChunkedTransfer)
                declared = Math.Max(_HttpRequest.ContentLength, 0);

            _PayloadHash = new PayloadHashStream(Data, expected, declared, SetBodyError);
            Data = _PayloadHash;

            if (declared != null && declared.Value == 0) _PayloadHash.Complete();
        }

        /// <summary>
        /// Read and discard the rest of an HTTP/1.1 request body nobody has read, so the client finishes writing it and
        /// reads the response instead of a TCP reset when the webserver closes the connection.  Stops at maxBytes or after
        /// timeoutMs.  Never throws.
        /// </summary>
        /// <param name="maxBytes">Most bytes to read; 0 or less does nothing.</param>
        /// <param name="timeoutMs">Longest time to spend, in milliseconds; 0 or less does nothing.</param>
        /// <returns>Number of bytes discarded.</returns>
        internal async Task<long> DrainUnreadBodyAsync(long maxBytes, int timeoutMs)
        {
            if (maxBytes < 1 || timeoutMs < 1 || _HttpRequest == null) return 0;
            if (_DecodedBody != null) return 0;

            if (_HttpRequest.ChunkedTransfer)
            {
                // Only a chunked body S3Server reads chunk by chunk can be drained; a broken framing cannot.
                if (!TransferChunked || _ChunkedBody == null || _ChunkedBody.Finished) return 0;
                if (_ChunkedBody.Failure != null && _ChunkedBody.Failure.Error != null
                    && _ChunkedBody.Failure.Error.Code == ErrorCode.IncompleteBody) return 0;
            }

            return await DrainUnreadBodyAsync(_HttpRequest, maxBytes, timeoutMs, _Logger).ConfigureAwait(false);
        }

        /// <summary>
        /// Read and discard the rest of an HTTP/1.1 request body, for a request with no S3Request (see the instance method).
        /// A body sent with Content-Length is read from the webserver's stream, which ends at Content-Length; a chunked body
        /// through the webserver's chunk reader, only while the webserver reports it incomplete.  Never throws.
        /// </summary>
        /// <param name="request">HTTP request.  Null does nothing.</param>
        /// <param name="maxBytes">Most bytes to read; 0 or less does nothing.</param>
        /// <param name="timeoutMs">Longest time to spend, in milliseconds; 0 or less does nothing.</param>
        /// <param name="logger">Logger, or null.</param>
        /// <returns>Number of bytes discarded.</returns>
        internal static async Task<long> DrainUnreadBodyAsync(HttpRequestBase request, long maxBytes, int timeoutMs, Action<string> logger)
        {
            if (maxBytes < 1 || timeoutMs < 1) return 0;
            if (request == null || request.Protocol != HttpProtocol.Http1 || request.Data == null) return 0;

            bool chunked = request.ChunkedTransfer;
            if (!chunked && request.ContentLength <= 0) return 0;

            // The application may have read a chunked body through Http.Request directly; reading past its terminal
            // chunk would consume the connection's next request.  Drain only when the webserver says it is incomplete.
            if (chunked && !IsWebserverBodyIncomplete(request)) return 0;

            long discarded = 0;
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);

            try
            {
                using (CancellationTokenSource cts = new CancellationTokenSource(timeoutMs))
                {
                    if (chunked)
                    {
                        while (discarded < maxBytes && DateTime.UtcNow < deadline)
                        {
                            // The webserver's chunk reader continues from the last whole chunk read, and marks the body
                            // complete at the terminal chunk.
                            Chunk chunk = await request.ReadChunk(cts.Token).ConfigureAwait(false);
                            if (chunk == null) break;
                            if (chunk.Data != null) discarded += chunk.Data.Length;
                            if (chunk.IsFinal) break;
                        }
                    }
                    else
                    {
                        // The webserver bounds this stream at Content-Length, so it never reads into a next request.
                        byte[] buffer = new byte[_ReadChunkSize];
                        while (discarded < maxBytes && DateTime.UtcNow < deadline)
                        {
                            int want = (int)Math.Min(buffer.Length, maxBytes - discarded);
                            int read = await request.Data.ReadAsync(buffer, 0, want, cts.Token).ConfigureAwait(false);
                            if (read < 1) break;
                            discarded += read;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                logger?.Invoke("[S3Request] stopped discarding the unread request body after " + discarded + " bytes: " + e.Message);
            }

            return discarded;
        }

        /// <summary>
        /// Read the form fields of a browser-based POST upload up to the file part, and expose the file part as PostFile.
        /// Sets Key from the key field, and PostFieldsResolved, with ${filename} replaced by the file's base name.
        /// </summary>
        /// <param name="maxFieldsSize">Largest number of body bytes accepted before the file content.</param>
        /// <param name="maxFileSize">Largest file accepted.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="S3Exception">The form is malformed, too large before the file, or lacks the key or file.</exception>
        internal async Task ParsePostFormAsync(long maxFieldsSize, long maxFileSize, CancellationToken token)
        {
            string boundary = MultipartBoundary(ContentType);
            if (String.IsNullOrEmpty(boundary) || Data == null)
                throw new S3Exception(new Error(ErrorCode.MalformedPOSTRequest));

            byte[] partDelimiter = Encoding.ASCII.GetBytes("\r\n--" + boundary);
            string firstDelimiter = "--" + boundary;
            PostFormReader reader = new PostFormReader(Data);
            int maxLine = 16384;

            try
            {
                // Preamble, then the first boundary.
                while (true)
                {
                    string line = await reader.ReadLineAsync(maxLine, token).ConfigureAwait(false);
                    if (line == null) throw new S3Exception(new Error(ErrorCode.MalformedPOSTRequest));
                    if (line == firstDelimiter) break;
                    if (line == firstDelimiter + "--") throw NoFile();
                    CheckPreData(reader.Consumed, maxFieldsSize);
                }

                while (true)
                {
                    string name = null;
                    string fileName = null;
                    string partContentType = null;

                    while (true)
                    {
                        string header = await reader.ReadLineAsync(maxLine, token).ConfigureAwait(false);
                        if (header == null) throw new S3Exception(new Error(ErrorCode.MalformedPOSTRequest));
                        CheckPreData(reader.Consumed, maxFieldsSize);
                        if (header.Length == 0) break;

                        int colon = header.IndexOf(':');
                        if (colon < 1) continue;
                        string headerName = header.Substring(0, colon).Trim();
                        string headerValue = header.Substring(colon + 1).Trim();

                        if (headerName.Equals("Content-Disposition", StringComparison.OrdinalIgnoreCase))
                        {
                            name = DispositionParameter(headerValue, "name");
                            fileName = DispositionParameter(headerValue, "filename");
                        }
                        else if (headerName.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                        {
                            partContentType = headerValue;
                        }
                    }

                    if (name != null && name.Equals("file", StringComparison.OrdinalIgnoreCase))
                    {
                        CheckPreData(reader.Consumed, maxFieldsSize);
                        PostFileName = fileName;
                        PostFileBaseName = FileBaseName(fileName);
                        PostFileContentType = partContentType;
                        PostFile = new PostFileStream(reader, partDelimiter, maxFileSize, SetBodyError);
                        break;
                    }

                    // A field: its value runs to the next delimiter.
                    int index;
                    while ((index = reader.IndexOf(partDelimiter)) < 0)
                    {
                        CheckPreData(reader.Consumed + reader.Available - partDelimiter.Length, maxFieldsSize);
                        if (!await reader.FillMoreAsync(token).ConfigureAwait(false))
                            throw new S3Exception(new Error(ErrorCode.MalformedPOSTRequest));
                    }

                    CheckPreData(reader.Consumed + index, maxFieldsSize);
                    string value = reader.TakeString(index);
                    reader.Skip(partDelimiter.Length);
                    if (name != null) PostFields.Add(name, value);

                    string rest = await reader.ReadLineAsync(maxLine, token).ConfigureAwait(false);
                    if (rest == null || rest.StartsWith("--", StringComparison.Ordinal)) throw NoFile();
                }
            }
            catch (IOException)
            {
                if (BodyError != null) throw BodyError;
                throw new S3Exception(new Error(ErrorCode.MalformedPOSTRequest));
            }

            string key = PostFields["key"];
            if (key == null)
            {
                Error noKey = new Error(ErrorCode.InvalidArgument);
                noKey.Message = "Bucket POST must contain a field named 'key'.  If it is specified, please check the order of the fields.";
                noKey.ArgumentName = "key";
                noKey.ArgumentValue = "";
                throw new S3Exception(noKey);
            }

            // Amazon S3 replaces ${filename} in every field with the base name of the file the user chose.
            foreach (string field in PostFields.AllKeys)
            {
                if (field == null) continue;
                foreach (string v in PostFields.GetValues(field) ?? new string[0])
                    PostFieldsResolved.Add(field, ReplaceFileName(v));
            }

            Key = ReplaceFileName(key);
        }

        private string ReplaceFileName(string value)
        {
            if (value == null) return null;
            return value.Replace("${filename}", PostFileBaseName ?? "");
        }

        /// <summary>
        /// The part of a filename after its last '/' or '\'.
        /// </summary>
        internal static string FileBaseName(string fileName)
        {
            if (fileName == null) return null;
            int slash = Math.Max(fileName.LastIndexOf('/'), fileName.LastIndexOf('\\'));
            return slash >= 0 ? fileName.Substring(slash + 1) : fileName;
        }

        #endregion

        #region Private-Post-Form-Methods

        private static S3Exception NoFile()
        {
            Error error = new Error(ErrorCode.InvalidArgument);
            error.Message = "POST requires exactly one file upload per request.";
            error.ArgumentName = "file";
            error.ArgumentValue = "0";
            return new S3Exception(error);
        }

        private static void CheckPreData(long bytes, long max)
        {
            if (bytes <= max) return;
            Error error = new Error(ErrorCode.MaxPostPreDataLengthExceeded);
            error.MaxPostPreDataLengthBytes = max;
            throw new S3Exception(error);
        }

        /// <summary>
        /// The boundary parameter of a multipart/form-data Content-Type, or null.
        /// </summary>
        internal static string MultipartBoundary(string contentType)
        {
            if (!IsMultipartFormData(contentType)) return null;
            foreach (string part in contentType.Split(';'))
            {
                string trimmed = part.Trim();
                if (trimmed.StartsWith("boundary=", StringComparison.OrdinalIgnoreCase))
                {
                    string value = trimmed.Substring(9).Trim();
                    if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"') value = value.Substring(1, value.Length - 2);
                    return value.Length > 0 ? value : null;
                }
            }

            return null;
        }

        /// <summary>
        /// Whether a Content-Type is multipart/form-data.
        /// </summary>
        internal static bool IsMultipartFormData(string contentType)
        {
            if (String.IsNullOrEmpty(contentType)) return false;
            string media = contentType.Split(';')[0].Trim();
            return media.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase);
        }

        private static string DispositionParameter(string disposition, string parameter)
        {
            int i = 0;
            while (i < disposition.Length)
            {
                int semicolon = disposition.IndexOf(';', i);
                if (semicolon < 0) return null;
                i = semicolon + 1;
                while (i < disposition.Length && disposition[i] == ' ') i++;

                int equals = disposition.IndexOf('=', i);
                if (equals < 0) return null;
                string name = disposition.Substring(i, equals - i).Trim();
                i = equals + 1;

                string value;
                if (i < disposition.Length && disposition[i] == '"')
                {
                    StringBuilder sb = new StringBuilder();
                    i++;
                    // Browsers send a quoted value as is (a quote in a filename as %22), without backslash escapes, so
                    // C:\fakepath\a.txt keeps its backslashes.
                    while (i < disposition.Length && disposition[i] != '"')
                    {
                        sb.Append(disposition[i]);
                        i++;
                    }

                    i++;
                    value = sb.ToString();
                }
                else
                {
                    int end = disposition.IndexOf(';', i);
                    if (end < 0) end = disposition.Length;
                    value = disposition.Substring(i, end - i).Trim();
                    i = end;
                }

                if (name.Equals(parameter, StringComparison.OrdinalIgnoreCase)) return value;
            }

            return null;
        }

        /// <summary>
        /// For a request of type Unsupported, whether Amazon S3 accepts its method on the subresource (501 NotImplemented)
        /// or not (405 MethodNotAllowed).
        /// </summary>
        internal bool UnsupportedMethodAccepted { get; private set; } = false;

        /// <summary>
        /// The error S3Server answers with when reading the body failed (a truncated or malformed chunked body, or one
        /// over a size limit), or null.
        /// </summary>
        internal S3Exception BodyError
        {
            get
            {
                if (_ChunkedBody != null && _ChunkedBody.Failure != null) return _ChunkedBody.Failure;
                return _BodyError;
            }
        }

        /// <summary>
        /// Number of de-framed body bytes read so far from a Transfer-Encoding: chunked body, or null for other bodies.
        /// </summary>
        internal long? ChunkedBytesRead
        {
            get
            {
                if (_ChunkedBody == null) return null;
                return _ChunkedBody.BytesRead;
            }
        }

        /// <summary>
        /// Limit the number of bytes a Transfer-Encoding: chunked body may return.  No effect on other bodies.
        /// </summary>
        /// <param name="maxBytes">Maximum bytes.</param>
        internal void LimitChunkedBody(long maxBytes)
        {
            if (_ChunkedBody != null) _ChunkedBody.MaxBytes = maxBytes;
        }

        #endregion

        #region Private-Methods

        private static bool IsWebserverBodyIncomplete(HttpRequestBase request)
        {
            try
            {
                if (_BodyCompleteProperty == null) return false;
                if (!_BodyCompleteProperty.DeclaringType.IsInstanceOfType(request)) return false;
                object complete = _BodyCompleteProperty.GetValue(request);
                return complete is bool done && !done;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static PropertyInfo FindBodyCompleteProperty()
        {
            try
            {
                Type type = typeof(WatsonWebserver.HttpRequest);
                PropertyInfo property = type.GetProperty("IsRequestBodyComplete", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (property == null || property.PropertyType != typeof(bool)) return null;
                return property;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private byte[] ReadVerifiedBody()
        {
            using (MemoryStream body = new MemoryStream())
            {
                byte[] buffer = new byte[_ReadChunkSize];
                while (true)
                {
                    int read = Data.Read(buffer, 0, buffer.Length);
                    if (read < 1) break;
                    body.Write(buffer, 0, read);
                }

                return body.ToArray();
            }
        }

        private byte[] DecodeAwsChunked(byte[] raw)
        {
            if (raw.Length == 0) return raw;

            using (MemoryStream source = new MemoryStream(raw, false))
            using (MemoryStream decoded = new MemoryStream())
            {
                try
                {
                    while (true)
                    {
                        Chunk chunk = AwsChunkReader.ReadAsync(source, Trailers, CancellationToken.None).GetAwaiter().GetResult();
                        if (chunk.Data != null && chunk.Data.Length > 0) decoded.Write(chunk.Data, 0, chunk.Data.Length);
                        if (chunk.IsFinal) break;
                    }
                }
                catch (IOException e)
                {
                    S3Exception incomplete = new S3Exception(new Error(ErrorCode.IncompleteBody), e);
                    SetBodyError(incomplete);
                    throw incomplete;
                }

                CheckTrailers();
                return decoded.ToArray();
            }
        }

        /// <summary>
        /// After the final aws-chunked frame of a request that names its trailers in x-amz-trailer: the trailers must be
        /// exactly those (besides x-amz-trailer-signature).  A missing or different trailer is 400 MalformedTrailerError,
        /// as on Amazon S3.  Without x-amz-trailer, trailers are not checked.
        /// </summary>
        private void CheckTrailers()
        {
            string declared = RetrieveHeaderValue("x-amz-trailer");
            if (String.IsNullOrWhiteSpace(declared)) return;

            HashSet<string> named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in declared.Split(','))
            {
                if (!String.IsNullOrWhiteSpace(name)) named.Add(name.Trim());
            }

            bool ok = true;
            foreach (string name in named)
            {
                if (String.IsNullOrEmpty(Trailers[name])) ok = false;
            }

            foreach (string name in Trailers.AllKeys)
            {
                if (name == null || name.Equals("x-amz-trailer-signature", StringComparison.OrdinalIgnoreCase)) continue;
                if (!named.Contains(name)) ok = false;
            }

            if (ok) return;
            S3Exception malformed = new S3Exception(new Error(ErrorCode.MalformedTrailerError));
            SetBodyError(malformed);
            throw malformed;
        }

        /// <summary>
        /// A Signature Version 4 presigned URL carries its authentication in the query (X-Amz-Algorithm, X-Amz-Credential,
        /// X-Amz-SignedHeaders, X-Amz-Signature), not in an Authorization header.  Set the access key, region, signed
        /// headers, and signature from it, as ParseAuthorizationHeader does for the header form, so the secret key can
        /// be looked up and the signature verified.  The values are read URL-decoded: X-Amz-Credential arrives as
        /// <c>access%2Fdate%2Fregion%2Fs3%2Faws4_request</c>.
        /// </summary>
        private void ParseV4QueryAuthentication()
        {
            string algorithm = RetrieveFirstQueryValue("X-Amz-Algorithm", "x-amz-algorithm");
            string credential = RetrieveFirstQueryValue("X-Amz-Credential", "x-amz-credential");
            if (String.IsNullOrEmpty(algorithm) && String.IsNullOrEmpty(credential)) return;

            SignatureVersion = S3SignatureVersion.Version4;

            if (!String.IsNullOrEmpty(credential))
            {
                // <access key>/<yyyyMMdd>/<region>/<service>/aws4_request; the access key is everything before the scope.
                string[] parts = credential.Split('/');
                if (parts.Length >= 5)
                {
                    AccessKey = String.Join("/", parts, 0, parts.Length - 4).Trim();
                    Region = parts[parts.Length - 3].Trim();
                }
            }

            string signedHeaders = RetrieveFirstQueryValue("X-Amz-SignedHeaders", "x-amz-signedheaders");
            if (!String.IsNullOrEmpty(signedHeaders))
            {
                foreach (string header in signedHeaders.Split(';'))
                {
                    string trimmed = header.Trim();
                    if (trimmed.Length > 0) SignedHeaders.Add(trimmed);
                }

                SignedHeaders.Sort();
            }

            string signature = RetrieveFirstQueryValue("X-Amz-Signature", "x-amz-signature");
            if (!String.IsNullOrEmpty(signature)) Signature = signature.Trim();

            _Logger?.Invoke(_Header + "V4 query authentication, region " + Region + ", signed headers " + String.Join(";", SignedHeaders));
        }

        private void ParseHttpContext()
        {
            if (_HttpRequest == null) throw new InvalidOperationException("HTTP context not supplied in the S3 request object.");

            #region Initialize

            // Record the HTTP layer before anything else looks at the body: Watson hands an HTTP/1.1 chunked body over as the
            // connection stream, framing included, and only its chunk reader removes the framing.
            TransferChunked = _HttpRequest.ChunkedTransfer && HeaderContainsToken("transfer-encoding", "chunked");
            Chunked = _HttpRequest.ChunkedTransfer;
            Region = null;
            Hostname = _HttpRequest.Destination.Hostname;
            RequestType = S3RequestType.Unknown;
            RequestStyle = S3RequestStyle.Unknown;
            Bucket = null;
            Key = null;
            Authorization = null;
            AccessKey = null;

            if (TransferChunked && _HttpRequest.Data != null)
            {
                _ChunkedBody = new HttpChunkedRequestStream(_HttpRequest);
                Data = _ChunkedBody;
            }
            else
            {
                Data = _HttpRequest.Data;
            }

            #endregion

            #region Set-Parameters-from-Querystring

            if (_HttpRequest.Query != null && _HttpRequest.Query.Elements != null && _HttpRequest.Query.Elements.Count > 0)
            {
                AccessKey = RetrieveFirstQueryValue("awsaccesskeyid", "AWSAccessKeyId");
                ContinuationToken = RetrieveQueryValue("continuation-token");
                StartAfter = RetrieveQueryValue("start-after");
                FetchOwner = String.Equals(RetrieveQueryValue("fetch-owner"), "true", StringComparison.OrdinalIgnoreCase);
                Delimiter = RetrieveQueryValue("delimiter");
                Expires = RetrieveFirstQueryValue("expires", "Expires");
                Marker = RetrieveQueryValue("marker");
                Prefix = RetrieveQueryValue("prefix");
                Signature = RetrieveFirstQueryValue("signature", "Signature");
                UploadId = RetrieveFirstQueryValue("uploadid", "uploadId", "UploadId");
                VersionId = RetrieveFirstQueryValue("versionid", "versionId", "VersionId");

                if (TryRetrieveQueryInt(out int maxKeys, "max-keys"))
                {
                    MaxKeys = maxKeys;
                }

                if (TryRetrieveQueryInt(out int maxParts, "max-parts", "maxParts", "MaxParts"))
                {
                    MaxParts = maxParts;
                }

                if (TryRetrieveQueryInt(out int partNum, "partnumber", "partNumber", "PartNumber"))
                {
                    PartNumber = partNum;
                    if (partNum >= 1 && partNum <= 10000) RequestedPartNumber = partNum;
                }

                if (TryRetrieveQueryInt(out int partNumMarker, "part-number-marker", "partNumberMarker", "PartNumberMarker"))
                {
                    PartNumberMarker = partNumMarker;
                }

                if (TryRetrieveQueryInt(out int maxUploads, "max-uploads"))
                {
                    MaxUploads = maxUploads;
                }

                if (TryRetrieveQueryInt(out int maxBuckets, "max-buckets") && maxBuckets >= 1 && maxBuckets <= 10000)
                {
                    MaxBuckets = maxBuckets;
                }

                BucketRegion = RetrieveQueryValue("bucket-region");

                KeyMarker = RetrieveQueryValue("key-marker");
                VersionIdMarker = RetrieveQueryValue("version-id-marker");
                UploadIdMarker = RetrieveQueryValue("upload-id-marker");

                string encodingType = RetrieveQueryValue("encoding-type");
                if (!String.IsNullOrEmpty(encodingType)) EncodingType = encodingType;

                if (!String.IsNullOrEmpty(AccessKey)
                    && !String.IsNullOrEmpty(Expires)
                    && !String.IsNullOrEmpty(Signature))
                {
                    SignatureVersion = S3SignatureVersion.Version2;
                }
                else if (_HttpRequest.Headers == null || !HeaderExists("authorization"))
                {
                    ParseV4QueryAuthentication();
                }
            }

            #endregion

            #region Set-Values-From-Headers

            if (_HttpRequest.Headers != null && _HttpRequest.Headers.Count > 0)
            {
                if (HeaderExists("authorization"))
                {
                    _Logger?.Invoke(_Header + "processing Authorization header");
                    Authorization = RetrieveHeaderValue("authorization");

                    try
                    {
                        ParseAuthorizationHeader();
                    }
                    catch (S3Exception e)
                    {
                        Defer(e);
                    }
                }

                if (HeaderExists("range"))
                {
                    string rangeHeaderValue = RetrieveHeaderValue("range");

                    if (!String.IsNullOrEmpty(rangeHeaderValue))
                    {
                        long? start = null;
                        long? end = null;
                        long? suffixLength = null;

                        if (TryParseRangeHeader(rangeHeaderValue, out start, out end, out suffixLength))
                        {
                            RangeStart = start;
                            RangeEnd = end;
                            RangeSuffixLength = suffixLength;
                        }
                        else
                        {
                            // RFC 9110 section 14.2: a server may ignore a Range header it cannot or will not satisfy.
                            // Amazon S3 serves the full object in this case, so the request routes as ObjectRead.
                            _Logger?.Invoke(_Header + "ignoring unsupported or malformed Range header: " + rangeHeaderValue);
                        }
                    }
                }

                if (_HttpRequest.Method == HttpMethod.PUT && HeaderExists("x-amz-copy-source"))
                {
                    _CopySourceHeaderPresent = true;

                    try
                    {
                        ParseCopySourceHeader(RetrieveHeaderValue("x-amz-copy-source"));

                        if (HeaderExists("x-amz-copy-source-range"))
                            ParseCopySourceRangeHeader(RetrieveHeaderValue("x-amz-copy-source-range"));
                    }
                    catch (S3Exception e)
                    {
                        Defer(e);
                    }
                }

                IfMatch = ConditionalHeaderParser.ParseEntityTagList(RetrieveHeaderValueIfExists("if-match"));
                IfNoneMatch = ConditionalHeaderParser.ParseEntityTagList(RetrieveHeaderValueIfExists("if-none-match"));
                IfModifiedSince = ConditionalHeaderParser.ParseHttpDate(RetrieveHeaderValueIfExists("if-modified-since"));
                IfUnmodifiedSince = ConditionalHeaderParser.ParseHttpDate(RetrieveHeaderValueIfExists("if-unmodified-since"));
                CopySourceIfMatch = ConditionalHeaderParser.ParseEntityTagList(RetrieveHeaderValueIfExists("x-amz-copy-source-if-match"));
                CopySourceIfNoneMatch = ConditionalHeaderParser.ParseEntityTagList(RetrieveHeaderValueIfExists("x-amz-copy-source-if-none-match"));
                CopySourceIfModifiedSince = ConditionalHeaderParser.ParseHttpDate(RetrieveHeaderValueIfExists("x-amz-copy-source-if-modified-since"));
                CopySourceIfUnmodifiedSince = ConditionalHeaderParser.ParseHttpDate(RetrieveHeaderValueIfExists("x-amz-copy-source-if-unmodified-since"));

                if (HeaderExists("content-md5")) ContentMd5 = RetrieveHeaderValue("content-md5");
                if (HeaderExists("x-amz-checksum-algorithm")) ChecksumAlgorithm = RetrieveHeaderValue("x-amz-checksum-algorithm");
                if (HeaderExists("x-amz-checksum-type")) ChecksumType = RetrieveHeaderValue("x-amz-checksum-type");
                if (HeaderExists("content-type")) ContentType = RetrieveHeaderValue("content-type");
                if (HeaderExists("host")) Host = RetrieveHeaderValue("host");

                if (HeaderExists("x-amz-content-sha256"))
                {
                    ContentSha256 = RetrieveHeaderValue("x-amz-content-sha256");
                    if (!String.IsNullOrEmpty(ContentSha256))
                    {
                        // The webserver's own ChunkedTransfer flag is left alone: setting it for a Content-Length body made
                        // the webserver treat the body as never complete and close the connection after every response.
                        if (ContentSha256.IndexOf("streaming", StringComparison.OrdinalIgnoreCase) >= 0)
                            Chunked = true;

                        if (ContentSha256.StartsWith("STREAMING-", StringComparison.OrdinalIgnoreCase))
                            AwsChunked = true;
                    }
                }

                if (HeaderContainsToken("content-encoding", "aws-chunked"))
                {
                    AwsChunked = true;
                    Chunked = true;
                }

                string decodedLength = RetrieveHeaderValueIfExists("x-amz-decoded-content-length");
                if (!String.IsNullOrEmpty(decodedLength)
                    && Int64.TryParse(decodedLength.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long decoded))
                {
                    DecodedContentLength = decoded;
                }

                if (HeaderExists("date"))
                    Date = RetrieveHeaderValue("date");

                if (HeaderExists("x-amz-date"))
                    Date = RetrieveHeaderValue("x-amz-date");

                if (HeaderExists("x-amz-request-id"))
                    RequestId = RetrieveHeaderValue("x-amz-request-id");

                if (HeaderExists("x-amz-id-2"))
                    TraceId = RetrieveHeaderValue("x-amz-id-2");
            }

            #endregion

            #region Set-Region-Bucket-Style-and-Key

            if (!String.IsNullOrEmpty(Hostname)
                && !String.IsNullOrEmpty(_HttpRequest.Url.RawWithoutQuery))
            {
                ParseHostnameAndUrl();
            }

            #endregion

            #region Set-RequestType

            SetRequestType();

            #endregion

            #region Validate

            try
            {
                ValidateQueryParameters();
            }
            catch (S3Exception e)
            {
                Defer(e);
            }

            #endregion
        }

        private void Defer(S3Exception e)
        {
            if (ValidationError == null) ValidationError = e;
        }

        private void ValidateQueryParameters()
        {
            switch (RequestType)
            {
                case S3RequestType.ListBuckets:
                    ValidateMaxBuckets();
                    break;

                case S3RequestType.ObjectPost:
                    if (!IsMultipartFormData(ContentType))
                    {
                        // Recorded from Amazon S3 for a text/plain and an application/x-www-form-urlencoded body.
                        Error notMultipart = new Error(ErrorCode.PreconditionFailed);
                        notMultipart.Condition = "Bucket POST must be of the enclosure-type multipart/form-data";
                        throw new S3Exception(notMultipart);
                    }
                    break;

                // Amazon S3 words the negative-value error differently per operation; these match it exactly.
                case S3RequestType.BucketRead:
                    ValidateInt("max-keys", "maxKeys", "Argument maxKeys must be an integer between 0 and 2147483647", true, "max-keys");
                    ValidateEncodingType();
                    break;

                case S3RequestType.BucketReadVersions:
                    ValidateInt("max-keys", "max-keys", "max-keys cannot be negative", false, "max-keys");
                    ValidateEncodingType();
                    break;

                case S3RequestType.BucketReadMultipartUploads:
                    ValidateInt("max-uploads", "max-uploads", "Argument max-uploads must be an integer between 0 and 2147483647", true, "max-uploads");
                    ValidateEncodingType();
                    break;

                case S3RequestType.ObjectReadParts:
                    ValidateInt("max-parts", "max-parts", "Argument max-parts must be an integer between 0 and 2147483647", true, "max-parts", "maxParts", "MaxParts");
                    ValidateInt("part-number-marker", "part-number-marker", "Argument part-number-marker must be an integer between 0 and 2147483647", true, "part-number-marker", "partNumberMarker", "PartNumberMarker");
                    break;

                case S3RequestType.ObjectRead:
                case S3RequestType.ObjectReadRange:
                case S3RequestType.ObjectExists:
                    // Recorded from Amazon S3: any Range header with any partNumber value is rejected, before the part number
                    // itself is validated and before conditional headers or the key's existence are considered.
                    if (HeaderExists("range") && QuerystringExistsAny("partnumber", "partNumber", "PartNumber"))
                    {
                        Error both = new Error(ErrorCode.InvalidRequest);
                        both.Message = "Cannot specify both Range header and partNumber query parameter";
                        throw new S3Exception(both);
                    }

                    ValidatePartNumber();
                    break;

                case S3RequestType.ObjectUploadPart:
                case S3RequestType.ObjectUploadPartCopy:
                    ValidatePartNumber();
                    break;

                case S3RequestType.BucketWrite:
                    ValidateObjectOwnershipHeader();
                    break;
            }
        }

        /// <summary>
        /// CreateBucket's x-amz-object-ownership header, when present, must name an ObjectOwnershipEnum value; Amazon S3
        /// refuses anything else (an empty value included) with 400 InvalidArgument naming the header.
        /// </summary>
        private void ValidateObjectOwnershipHeader()
        {
            if (!HeaderExists("x-amz-object-ownership")) return;

            string value = RetrieveHeaderValue("x-amz-object-ownership") ?? "";
            if (value == "BucketOwnerEnforced" || value == "BucketOwnerPreferred" || value == "ObjectWriter") return;

            Error invalid = new Error(ErrorCode.InvalidArgument);
            invalid.Message = "Invalid x-amz-object-ownership header: " + value;
            invalid.ArgumentName = "x-amz-object-ownership";
            throw new S3Exception(invalid);
        }

        private void ValidateInt(string name, string negativeArgumentName, string negativeMessage, bool negativeIncludesValue, params string[] keys)
        {
            string raw = RetrieveFirstQueryValue(keys);
            if (String.IsNullOrEmpty(raw)) return;

            if (Int64.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long parsed)
                && parsed >= Int32.MinValue
                && parsed <= Int32.MaxValue)
            {
                if (parsed < 0 && negativeArgumentName != null)
                    throw InvalidArgument(negativeMessage, negativeArgumentName, negativeIncludesValue ? raw : null);

                return;
            }

            throw InvalidArgument("Provided " + name + " not an integer or within integer range", name, raw);
        }

        private void ValidateMaxBuckets()
        {
            // Recorded from Amazon S3: an empty value is ignored; a non-integer and an out-of-range integer get different messages.
            string raw = RetrieveQueryValue("max-buckets");
            if (String.IsNullOrEmpty(raw)) return;

            if (!Int64.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long parsed)
                || parsed < Int32.MinValue
                || parsed > Int32.MaxValue)
            {
                throw InvalidArgument("Provided max-buckets not an integer or within integer range", "max-buckets", raw);
            }

            if (parsed < 1 || parsed > 10000)
                throw InvalidArgument("Argument max-buckets must be an integer between 1 and 10000", "max-buckets", raw);
        }

        private void ValidatePartNumber()
        {
            string raw = RetrieveFirstQueryValue("partnumber", "partNumber", "PartNumber");
            if (raw == null) return;

            if (!Int32.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int value) || value < 1 || value > 10000)
                throw InvalidArgument("Part number must be an integer between 1 and 10000, inclusive", "partNumber", raw);
        }

        private void ValidateEncodingType()
        {
            if (EncodingType == null) return;
            if (!EncodingType.Equals("url", StringComparison.OrdinalIgnoreCase))
                throw InvalidArgument("Invalid Encoding Method specified in Request", "encoding-type", EncodingType);
            EncodingType = "url";
        }

        private void ParseAuthorizationHeader()
        {
            string logMessage = "";
            if (String.IsNullOrEmpty(Authorization)) return;
            try
            {
                #region Retrieve-Outer-Values

                // [encryption] [values]
                string[] valsOuter = Authorization.Split(new[] { ' ' }, 2);
                if (valsOuter.Length < 2)
                    throw InvalidArgument("Authorization header is invalid -- one and only one ' ' (space) required", "Authorization", Authorization);

                logMessage += _Header + "Authorization header : " + Authorization + Environment.NewLine;
                logMessage += _Header + "Outer header values  :" + Environment.NewLine;
                for (int i = 0; i < valsOuter.Length; i++)
                {
                    logMessage += "  " + i + ": " + valsOuter[i].Trim() + Environment.NewLine;
                }

                #endregion

                if (valsOuter[0].Equals("AWS"))
                {
                    #region Signature-V2

                    // see https://docs.aws.amazon.com/AmazonS3/latest/dev/RESTAuthentication.html#ConstructingTheAuthenticationHeader
                    // Authorization: AWS AWSAccessKeyId:Signature

                    string[] valsInner = valsOuter[1].Split(':');

                    logMessage += _Header + "Inner header values" + Environment.NewLine;
                    for (int i = 0; i < valsInner.Length; i++)
                    {
                        logMessage += "  " + i + ": " + valsInner[i].Trim() + Environment.NewLine;
                    }

                    if (valsInner.Length != 2 || String.IsNullOrWhiteSpace(valsInner[1]))
                        throw InvalidArgument("AWS authorization header is invalid.  Expected AwsAccessKeyId:signature", "Authorization", Authorization);

                    SignatureVersion = S3SignatureVersion.Version2;
                    AccessKey = valsInner[0].Trim();
                    Signature = valsInner[1].Trim();

                    logMessage +=
                        _Header + "Signature version    : " + SignatureVersion.ToString() + Environment.NewLine +
                        _Header + "Access key           : " + AccessKey + Environment.NewLine +
                        _Header + "Signature            : " + Signature;

                    return;

                    #endregion
                }
                else if (valsOuter[0].Equals("AWS4-HMAC-SHA256"))
                {
                    #region Signature-V4

                    // see https://docs.aws.amazon.com/AmazonS3/latest/API/sigv4-auth-using-authorization-header.html
                    // 
                    // AWS4-HMAC-SHA256 Credential=access/20190418/us-east-1/s3/aws4_request, SignedHeaders=content-length;content-type;host;user-agent;x-amz-content-sha256;x-amz-date;x-amz-decoded-content-length, Signature=66946e06895806f4e32d32217c1a02313b9d9235b759f3a690742c8f9971daa0
                    //
                    // valsOuter[0] AWS4-HMAC-SHA256
                    // valsOuter[1] everything else...

                    SignatureVersion = S3SignatureVersion.Version4;

                    string[] keyValuePairs = valsOuter[1].Split(',');
                    List<string> keyValuePairsTrimmed = new List<string>();

                    logMessage += _Header + "Inner header values" + Environment.NewLine;

                    for (int i = 0; i < keyValuePairs.Length; i++)
                    {
                        string currKey = keyValuePairs[i];
                        if (String.IsNullOrEmpty(currKey)) continue;

                        currKey = currKey.Trim();
                        keyValuePairsTrimmed.Add(currKey);

                        logMessage += i + ": " + keyValuePairs[i].Trim() + Environment.NewLine;
                    }

                    AuthorizationError = CheckV4Components(keyValuePairsTrimmed);

                    foreach (string currKey in keyValuePairsTrimmed)
                    {
                        if (currKey.StartsWith("Credential="))
                        {
                            #region Credentials

                            string credentialString = currKey.Replace("Credential=", "").Trim();
                            string[] credentialVals = credentialString.Split('/');
                            if (credentialVals.Length < 5)
                            {
                                throw AuthorizationError ?? AuthorizationHeaderMalformed(
                                    "the Credential is mal-formed; expecting \"<YOUR-AKID>/YYYYMMDD/REGION/SERVICE/aws4_request\".");
                            }

                            AccessKey = credentialVals[0].Trim();
                            Region = credentialVals[2].Trim();

                            #endregion
                        }
                        else if (currKey.StartsWith("SignedHeaders="))
                        {
                            #region Signed-Headers

                            string signedHeadersString = currKey.Replace("SignedHeaders=", "").Trim();
                            string[] signedHeaderVals = signedHeadersString.Split(';');
                            if (signedHeaderVals != null && signedHeaderVals.Length > 0)
                            {
                                foreach (string currSignedHeader in signedHeaderVals)
                                {
                                    SignedHeaders.Add(currSignedHeader.Trim());
                                }

                                SignedHeaders.Sort();
                            }

                            #endregion
                        }
                        else if (currKey.StartsWith("Signature="))
                        {
                            #region Signature

                            Signature = currKey.Replace("Signature=", "").Trim();

                            #endregion
                        }
                        else if (currKey.StartsWith("Expires="))
                        {
                            #region Expires

                            Expires = currKey.Replace("Expires=", "").Trim();

                            #endregion
                        }
                    }

                    logMessage +=
                        _Header + "Signature version    : " + SignatureVersion.ToString() + Environment.NewLine +
                        _Header + "Access key           : " + AccessKey + Environment.NewLine +
                        _Header + "Region               : " + Region + Environment.NewLine +
                        _Header + "Signature            : " + Signature;

                    return;

                    #endregion
                }
                else
                {
                    throw InvalidArgument("Unsupported Authorization Type", "Authorization", Authorization);
                }
            }
            finally
            {
                _Logger?.Invoke(logMessage);
            }
        }

        /// <summary>
        /// Amazon S3's 400 AuthorizationHeaderMalformed for a Signature Version 4 header that lacks one of its three components
        /// or has an empty one, or null when all three are present.
        /// </summary>
        private static S3Exception CheckV4Components(List<string> components)
        {
            foreach (string name in new[] { "Credential=", "SignedHeaders=", "Signature=" })
            {
                if (!components.Exists(c => c.StartsWith(name, StringComparison.Ordinal)))
                    return AuthorizationHeaderMalformed("the authorization header requires three components: Credential, SignedHeaders, and Signature.");
            }

            foreach (string component in components)
            {
                if (component.Equals("Credential=") || component.Equals("SignedHeaders=") || component.Equals("Signature="))
                    return AuthorizationHeaderMalformed("the authorization component \"" + component + "\" is malformed.");
            }

            return null;
        }

        private static S3Exception AuthorizationHeaderMalformed(string detail)
        {
            Error error = new Error(ErrorCode.AuthorizationHeaderMalformed);
            error.Message = "The authorization header is malformed; " + detail;
            return new S3Exception(error);
        }

        private void ParseHostnameAndUrl()
        {
            // The webserver builds an HTTP/1.1 request's URL from the address it is bound to, not from the Host header, so
            // the hostname the client addressed (and so any bucket in it) comes from the Host header.
            string hostHeaderName = HostWithoutPort(Host);
            if (!String.IsNullOrEmpty(hostHeaderName))
            {
                Hostname = hostHeaderName;
            }
            else
            {
                string fullUrl = _HttpRequest.Url.Full;
                Uri uri;
                if (!Uri.TryCreate(fullUrl, UriKind.Absolute, out uri))
                {
                    // A wildcard bind address (*, +, 0.0.0.0) does not make a valid URI.
                    uri = new Uri(ReplaceWildcardHostname(fullUrl, "localhost"));
                }

                Hostname = uri.Host.Trim('[', ']');
            }

            _Logger?.Invoke(_Header + "parsing URL " + _HttpRequest.Url.Full);

            if (IsIpAddress(Hostname))
            {
                RequestStyle = S3RequestStyle.PathStyle;
                _Logger?.Invoke(_Header + "supplied hostname is an IP address");
            }
            else
            {
                if (_FindMatchingBaseDomain == null)
                {
                    // assume path style
                    RequestStyle = S3RequestStyle.PathStyle;
                    _Logger?.Invoke(_Header + "no base domain finder specified, request assumed to have bucket in URL");
                }
                else
                {
                    // assume virtual hosted style
                    BaseDomain = _FindMatchingBaseDomain(Hostname);
                    if (String.IsNullOrEmpty(BaseDomain))
                    {
                        RequestStyle = S3RequestStyle.PathStyle;
                        _Logger?.Invoke(_Header + "base hostname not found, assumed to have bucket in URL");
                    }
                    else
                    {
                        string tempBaseDomain = BaseDomain.TrimStart('.');
                        string temp = null;

                        if (Hostname.EndsWith("." + tempBaseDomain, StringComparison.OrdinalIgnoreCase))
                            temp = Hostname.Substring(0, Hostname.Length - tempBaseDomain.Length - 1);
                        else if (!Hostname.Equals(tempBaseDomain, StringComparison.OrdinalIgnoreCase))
                            temp = ReplaceLastOccurrence(Hostname, tempBaseDomain, "").TrimEnd('.');

                        if (String.IsNullOrEmpty(temp))
                        {
                            // The bare base domain (s3.example.com itself) names no bucket: the request is path-style,
                            // as Amazon S3 treats s3.amazonaws.com.
                            RequestStyle = S3RequestStyle.PathStyle;
                            _Logger?.Invoke(_Header + "hostname " + Hostname + " is the base domain, request is path-style");
                        }
                        else
                        {
                            RequestStyle = S3RequestStyle.VirtualHostedStyle;
                            Bucket = temp;
                            _Logger?.Invoke(_Header + "bucket " + Bucket + " found in hostname " + Hostname);
                        }
                    }
                }
            }

            string rawUrl = _HttpRequest.Url.RawWithoutQuery;

            rawUrl = rawUrl.TrimStart('/');

            switch (RequestStyle)
            {
                case S3RequestStyle.VirtualHostedStyle:
                    Key = WebUtility.UrlDecode(rawUrl);
                    break;

                case S3RequestStyle.PathStyle:
                    string[] valsInner = rawUrl.Split(new[] { '/' }, 2);
                    if (valsInner.Length > 0) Bucket = WebUtility.UrlDecode(valsInner[0]);
                    if (valsInner.Length > 1) Key = WebUtility.UrlDecode(valsInner[1]);
                    break;
            }

            _Logger?.Invoke(_Header +
                "parsed URL:" + Environment.NewLine +
                "  Full URL      : " + _HttpRequest.Url.Full + Environment.NewLine +
                "  Raw URL       : " + _HttpRequest.Url.RawWithoutQuery + Environment.NewLine +
                "  Hostname      : " + Hostname + Environment.NewLine +
                "  Base domain   : " + BaseDomain + Environment.NewLine +
                "  Bucket name   : " + Bucket + Environment.NewLine +
                "  Style         : " + RequestStyle.ToString() + Environment.NewLine +
                "  Object key    : " + Key + Environment.NewLine +
                "  Region        : " + Region);

            return;
        }

        /// <summary>
        /// Reclassify a suffix range request (bytes=-N) as ObjectRead.
        /// Used when S3ServerSettings.RouteSuffixRangesToReadRange is false.
        /// </summary>
        internal void RouteSuffixRangeAsObjectRead()
        {
            if (RequestType == S3RequestType.ObjectReadRange
                && _RangeStart == null
                && _RangeSuffixLength != null)
            {
                RequestType = S3RequestType.ObjectRead;
            }
        }

        private string RetrieveHeaderValueIfExists(string key)
        {
            if (!HeaderExists(key)) return null;
            return RetrieveHeaderValue(key);
        }

        private bool HeaderContainsToken(string header, string token)
        {
            if (_HttpRequest == null || _HttpRequest.Headers == null) return false;

            string value = RetrieveHeaderValueIfExists(header);
            if (String.IsNullOrEmpty(value)) return false;

            foreach (string part in value.Split(','))
            {
                if (String.Equals(part.Trim(), token, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        internal static bool TryParseRangeHeader(string header, out long? start, out long? end, out long? suffixLength)
        {
            start = null;
            end = null;
            suffixLength = null;

            if (String.IsNullOrWhiteSpace(header)) return false;

            string value = header.Trim();
            if (!value.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;

            value = value.Substring(6).Trim();
            if (value.IndexOf(',') >= 0) return false;

            int dash = value.IndexOf('-');
            if (dash < 0 || dash != value.LastIndexOf('-')) return false;

            string first = value.Substring(0, dash).Trim();
            string last = value.Substring(dash + 1).Trim();

            if (first.Length == 0 && last.Length == 0) return false;

            if (first.Length == 0)
            {
                if (!Int64.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out long suffix)) return false;
                suffixLength = suffix;
                return true;
            }

            if (!Int64.TryParse(first, NumberStyles.None, CultureInfo.InvariantCulture, out long firstPos)) return false;

            if (last.Length == 0)
            {
                start = firstPos;
                return true;
            }

            if (!Int64.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out long lastPos)) return false;
            if (lastPos < firstPos) return false;

            start = firstPos;
            end = lastPos;
            return true;
        }

        private void ParseCopySourceHeader(string header)
        {
            if (String.IsNullOrWhiteSpace(header))
                throw InvalidArgument("Copy Source must mention the source bucket and key: sourcebucket/sourcekey", "x-amz-copy-source", header ?? "");

            string value = header.Trim();
            string query = null;

            // Split the query on the raw value, since a literal '?' in a key is sent percent-encoded.
            int queryIndex = value.IndexOf('?');
            if (queryIndex >= 0)
            {
                query = value.Substring(queryIndex + 1);
                value = value.Substring(0, queryIndex);
            }

            // Decode before splitting: some clients (including the AWS SDK for .NET) percent-encode the slash
            // between the bucket and the key.  Bucket names cannot contain '/', so the first '/' is the separator.
            value = Uri.UnescapeDataString(value).TrimStart('/');

            int slash = value.IndexOf('/');
            if (slash <= 0 || slash == value.Length - 1)
                throw InvalidArgument("Invalid copy source object key", "x-amz-copy-source", header);

            string bucket = value.Substring(0, slash);
            string key = value.Substring(slash + 1);

            CopySourceBucket = bucket;
            CopySourceKey = key;

            if (!String.IsNullOrEmpty(query))
            {
                foreach (string pair in query.Split('&'))
                {
                    if (String.IsNullOrEmpty(pair)) continue;

                    int equals = pair.IndexOf('=');
                    string name = equals >= 0 ? pair.Substring(0, equals) : pair;
                    string val = equals >= 0 ? pair.Substring(equals + 1) : null;

                    if (name.Equals("versionId", StringComparison.OrdinalIgnoreCase))
                    {
                        if (String.IsNullOrEmpty(val))
                            throw InvalidArgument("Version id cannot be the empty string", "x-amz-copy-source", "");

                        CopySourceVersionId = Uri.UnescapeDataString(val);
                    }
                }
            }
        }

        private void ParseCopySourceRangeHeader(string header)
        {
            long? start;
            long? end;
            long? suffixLength;

            if (!TryParseRangeHeader(header, out start, out end, out suffixLength)
                || start == null
                || end == null)
            {
                throw InvalidArgument(
                    "The x-amz-copy-source-range value must be of the form bytes=first-last where first and last are the zero-based offsets of the first and last bytes to copy",
                    "x-amz-copy-source-range",
                    header);
            }

            CopySourceRangeStart = start;
            CopySourceRangeEnd = end;
        }

        private static S3Exception InvalidArgument(string message, string argumentName, string argumentValue)
        {
            Error error = new Error(ErrorCode.InvalidArgument);
            error.Message = message;
            error.ArgumentName = argumentName;
            error.ArgumentValue = argumentValue;
            return new S3Exception(error);
        }

        private void SetRequestType()
        {
            RouteByMethod();
            ApplySubresourceRouting();
        }

        private void RouteByMethod()
        {
            switch (_HttpRequest.Method)
            {
                case HttpMethod.HEAD:
                    #region HEAD

                    if (String.IsNullOrEmpty(Bucket) && String.IsNullOrEmpty(Key))
                        RequestType = S3RequestType.ServiceExists;
                    if (!String.IsNullOrEmpty(Bucket) && String.IsNullOrEmpty(Key))
                        RequestType = S3RequestType.BucketExists;
                    else if (!String.IsNullOrEmpty(Bucket) && !String.IsNullOrEmpty(Key))
                        RequestType = S3RequestType.ObjectExists;
                    break;

                #endregion

                case HttpMethod.GET:
                    #region GET

                    if (String.IsNullOrEmpty(Bucket) && String.IsNullOrEmpty(Key))
                    {
                        RequestType = RequestType = S3RequestType.ListBuckets;
                    }
                    else if (!String.IsNullOrEmpty(Bucket) && String.IsNullOrEmpty(Key))
                    {
                        if (QuerystringExists("acl"))
                            RequestType = S3RequestType.BucketReadAcl;
                        else if (QuerystringExists("location"))
                            RequestType = S3RequestType.BucketReadLocation;
                        else if (QuerystringExists("logging"))
                            RequestType = S3RequestType.BucketReadLogging;
                        else if (QuerystringExists("tagging"))
                            RequestType = S3RequestType.BucketReadTags;
                        else if (QuerystringExists("uploads"))
                            RequestType = S3RequestType.BucketReadMultipartUploads;
                        else if (QuerystringExists("versions"))
                            RequestType = S3RequestType.BucketReadVersions;
                        else if (QuerystringExists("versioning"))
                            RequestType = S3RequestType.BucketReadVersioning;
                        else if (QuerystringExists("website"))
                            RequestType = S3RequestType.BucketReadWebsite;
                        else if (QuerystringExists("ownershipControls"))
                            RequestType = S3RequestType.BucketReadOwnershipControls;
                        else if (QuerystringExists("lifecycle"))
                            RequestType = S3RequestType.BucketReadLifecycle;
                        else
                            RequestType = S3RequestType.BucketRead;
                    }
                    else if (!String.IsNullOrEmpty(Bucket) && !String.IsNullOrEmpty(Key))
                    {
                        if (QuerystringExists("acl"))
                            RequestType = S3RequestType.ObjectReadAcl;
                        else if (QuerystringExists("legal-hold"))
                            RequestType = S3RequestType.ObjectReadLegalHold;
                        else if (QuerystringExistsAny("uploadid", "uploadId", "UploadId"))
                            RequestType = S3RequestType.ObjectReadParts;
                        else if (QuerystringExists("retention"))
                            RequestType = S3RequestType.ObjectReadRetention;
                        else if (QuerystringExists("tagging"))
                            RequestType = S3RequestType.ObjectReadTags;
                        else if (HeaderExists("range") && (_RangeStart != null || _RangeSuffixLength != null))
                            RequestType = S3RequestType.ObjectReadRange;
                        else
                            RequestType = S3RequestType.ObjectRead;
                    }
                    break;

                #endregion

                case HttpMethod.PUT:
                    #region PUT

                    if (!String.IsNullOrEmpty(Bucket) && String.IsNullOrEmpty(Key))
                    {
                        if (QuerystringExists("acl"))
                            RequestType = S3RequestType.BucketWriteAcl;
                        else if (QuerystringExists("logging"))
                            RequestType = S3RequestType.BucketWriteLogging;
                        else if (QuerystringExists("tagging"))
                            RequestType = S3RequestType.BucketWriteTags;
                        else if (QuerystringExists("versioning"))
                            RequestType = S3RequestType.BucketWriteVersioning;
                        else if (QuerystringExists("website"))
                            RequestType = S3RequestType.BucketWriteWebsite;
                        else if (QuerystringExists("ownershipControls"))
                            RequestType = S3RequestType.BucketWriteOwnershipControls;
                        else if (QuerystringExists("lifecycle"))
                            RequestType = S3RequestType.BucketWriteLifecycle;
                        else
                            RequestType = S3RequestType.BucketWrite;
                    }
                    else if (!String.IsNullOrEmpty(Bucket) && !String.IsNullOrEmpty(Key))
                    {
                        if (QuerystringExists("tagging"))
                            RequestType = S3RequestType.ObjectWriteTags;
                        else if (QuerystringExists("acl"))
                            RequestType = S3RequestType.ObjectWriteAcl;
                        else if (QuerystringExists("legal-hold"))
                            RequestType = S3RequestType.ObjectWriteLegalHold;
                        else if (QuerystringExists("retention"))
                            RequestType = S3RequestType.ObjectWriteRetention;
                        else if (QuerystringExistsAny("partnumber", "partNumber", "PartNumber") && QuerystringExistsAny("uploadid", "uploadId", "UploadId"))
                            RequestType = _CopySourceHeaderPresent ? S3RequestType.ObjectUploadPartCopy : S3RequestType.ObjectUploadPart;
                        else if (_CopySourceHeaderPresent)
                            RequestType = S3RequestType.ObjectCopy;
                        else
                            RequestType = S3RequestType.ObjectWrite;
                    }
                    break;

                #endregion

                case HttpMethod.POST:
                    #region POST

                    if (!String.IsNullOrEmpty(Bucket))
                    {
                        if (QuerystringExists("delete"))
                            RequestType = S3RequestType.ObjectDeleteMultiple;
                        else if (String.IsNullOrEmpty(Key) && S3Subresources.Find(S3Subresources.Bucket, (name) => QuerystringExists(name)) == null)
                            RequestType = S3RequestType.ObjectPost;

                        if (!String.IsNullOrEmpty(Key))
                        {
                            if (QuerystringExists("restore"))
                                RequestType = S3RequestType.ObjectRestore;
                            if (QuerystringExists("select")
                                && QuerystringExists("select-type")
                                && RetrieveQueryValue("select-type").Equals("2"))
                            {
                                RequestType = S3RequestType.ObjectSelectContent;
                            }
                            if (QuerystringExistsAny("uploadid", "uploadId", "UploadId"))
                                RequestType = S3RequestType.ObjectCompleteMultipartUpload;
                            if (QuerystringExists("uploads"))
                                RequestType = S3RequestType.ObjectCreateMultipartUpload;
                        }
                    }
                    break;

                #endregion

                case HttpMethod.DELETE:
                    #region DELETE

                    if (!String.IsNullOrEmpty(Bucket) && String.IsNullOrEmpty(Key))
                    {
                        if (QuerystringExists("acl"))
                            RequestType = S3RequestType.BucketDeleteAcl;
                        else if (QuerystringExists("tagging"))
                            RequestType = S3RequestType.BucketDeleteTags;
                        else if (QuerystringExists("website"))
                            RequestType = S3RequestType.BucketDeleteWebsite;
                        else if (QuerystringExists("ownershipControls"))
                            RequestType = S3RequestType.BucketDeleteOwnershipControls;
                        else if (QuerystringExists("lifecycle"))
                            RequestType = S3RequestType.BucketDeleteLifecycle;
                        else
                            RequestType = S3RequestType.BucketDelete;
                    }
                    else if (!String.IsNullOrEmpty(Bucket) && !String.IsNullOrEmpty(Key))
                    {
                        if (QuerystringExists("acl"))
                            RequestType = S3RequestType.ObjectDeleteAcl;
                        else if (QuerystringExists("tagging"))
                            RequestType = S3RequestType.ObjectDeleteTags;
                        else if (QuerystringExistsAny("uploadid", "uploadId", "UploadId"))
                            RequestType = S3RequestType.ObjectAbortMultipartUpload;
                        else
                            RequestType = S3RequestType.ObjectDelete;
                    }
                    break;

                    #endregion
            }
        }

        /// <summary>
        /// A request that routed to a plain bucket or object operation, or to nothing, but names an Amazon S3 subresource
        /// is not that operation: DELETE /bucket?cors must never delete the bucket.  Mark it Unsupported instead.
        /// </summary>
        private void ApplySubresourceRouting()
        {
            if (String.IsNullOrEmpty(Bucket)) return;

            bool objectScope = !String.IsNullOrEmpty(Key);
            string method = _HttpRequest.Method.ToString().ToUpperInvariant();

            switch (RequestType)
            {
                case S3RequestType.BucketRead:
                case S3RequestType.BucketWrite:
                case S3RequestType.BucketDelete:
                case S3RequestType.BucketExists:
                case S3RequestType.ObjectRead:
                case S3RequestType.ObjectReadRange:
                case S3RequestType.ObjectWrite:
                case S3RequestType.ObjectDelete:
                case S3RequestType.ObjectExists:
                case S3RequestType.ObjectCopy:
                case S3RequestType.Unknown:
                    break;

                default:
                    return;
            }

            Func<string, bool> exists = (name) => QuerystringExists(name);

            if (!objectScope)
            {
                string bucketSubresource = S3Subresources.Find(S3Subresources.Bucket, exists);
                if (bucketSubresource == null) return;

                MarkUnsupported(bucketSubresource, S3Subresources.Accepts(S3Subresources.Bucket, bucketSubresource, method));
                return;
            }

            string objectSubresource = S3Subresources.Find(S3Subresources.Object, exists);
            if (objectSubresource != null)
            {
                MarkUnsupported(objectSubresource, S3Subresources.Accepts(S3Subresources.Object, objectSubresource, method));
                return;
            }

            // Amazon S3 applies a bucket subresource named on an object request to the bucket and ignores the key:
            // GET /bucket/key?versioning returns the bucket's versioning configuration, and DELETE /bucket/key?cors
            // deletes the bucket's CORS configuration and leaves the object.  Route it as that bucket request.
            string bucketOnObject = S3Subresources.Find(S3Subresources.Bucket, exists);
            if (bucketOnObject == null) return;

            _Logger?.Invoke(_Header + "bucket subresource " + bucketOnObject + " on an object request; routing as a bucket request");
            Key = null;
            RequestType = S3RequestType.Unknown;
            RouteByMethod();
            ApplySubresourceRouting();
        }

        private void MarkUnsupported(string subresource, bool methodAccepted)
        {
            RequestType = S3RequestType.Unsupported;
            UnsupportedSubresource = subresource;
            UnsupportedMethodAccepted = methodAccepted;
        }

        /// <summary>
        /// The host name of a Host header value: the port removed, and the brackets of an IPv6 literal removed.
        /// </summary>
        internal static string HostWithoutPort(string host)
        {
            if (String.IsNullOrEmpty(host)) return null;
            host = host.Trim();

            if (host.StartsWith("[", StringComparison.Ordinal))
            {
                int close = host.IndexOf(']');
                if (close < 0) return host.Trim('[');
                return host.Substring(1, close - 1);
            }

            int colon = host.IndexOf(':');
            if (colon >= 0)
            {
                // More than one colon without brackets is a bare IPv6 literal, which has no port.
                if (host.IndexOf(':', colon + 1) >= 0) return host;
                return host.Substring(0, colon);
            }

            return host;
        }

        private static bool IsIpAddress(string val)
        {
            if (String.IsNullOrEmpty(val)) throw new ArgumentNullException(nameof(val));
            return IPAddress.TryParse(val, out _);
        }

        internal static string ReplaceWildcardHostname(string url, string replacement)
        {
            // Match protocol prefix then wildcard hostname
            foreach (string wildcard in new[] { "*", "+", "0.0.0.0" })
            {
                string pattern = "://" + wildcard;
                int idx = url.IndexOf(pattern);
                if (idx >= 0)
                {
                    return url.Substring(0, idx + 3) + replacement + url.Substring(idx + 3 + wildcard.Length);
                }
            }
            return url;
        }

        private static string ReplaceLastOccurrence(string src, string find, string replace)
        {
            int place = src.LastIndexOf(find);

            if (place == -1)
                return src;

            string result = src.Remove(place, find.Length).Insert(place, replace);
            return result;
        }

        #endregion
    }
}
