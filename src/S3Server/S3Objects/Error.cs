namespace S3ServerLibrary.S3Objects
{
    using System;
    using System.Collections.Generic;
    using System.Reflection;
    using System.Text.Json.Serialization;
    using System.Xml.Serialization;

    /// <summary>
    /// Amazon S3 error.
    /// </summary>
    [XmlRoot(ElementName = "Error", IsNullable = true)]
    public class Error
    {
        #region Public-Members

        /// <summary>
        /// Error code.  Sets the default Message and HttpStatusCode.  Not sent when CustomCode is set.
        /// </summary>
        [XmlIgnore]
        public ErrorCode Code { get; set; } = ErrorCode.InternalError;

        /// <summary>
        /// An Amazon S3 error code that ErrorCode does not list, sent in the Code element in place of Code.  Use it to answer
        /// with any S3 error without waiting for a library release: set Message and HttpStatusCode as well (or use the
        /// Error(string, int, string) constructor), because the defaults follow Code.  Null (the default) sends Code.
        /// </summary>
        [XmlIgnore]
        public string CustomCode { get; set; } = null;

        /// <summary>
        /// The code sent in the Code element: CustomCode when set, otherwise the Amazon S3 name of Code (NoSuchTagSetError is
        /// sent as NoSuchTagSet, the code Amazon S3 uses).  Setting it, as XML deserialization does, sets Code when the value
        /// names an ErrorCode member and CustomCode otherwise.
        /// </summary>
        [XmlElement(ElementName = "Code")]
        [JsonIgnore]
        public string WireCode
        {
            get
            {
                if (!String.IsNullOrEmpty(CustomCode)) return CustomCode;
                if (Code == ErrorCode.NoSuchTagSetError) return "NoSuchTagSet";
                return NameOf(Code);
            }
            set
            {
                if (value != null && _CodesByName.TryGetValue(value, out ErrorCode code))
                {
                    Code = code;
                    CustomCode = null;
                }
                else
                {
                    CustomCode = value;
                }
            }
        }

        /// <summary>
        /// Message associated with the error.
        /// </summary>
        [XmlElement(ElementName = "Message")]
        public string Message
        {
            get
            {
                if (_Message != null) return _Message;
                if (!String.IsNullOrEmpty(CustomCode)) return null;
                switch (Code)
                {
                    case ErrorCode.AccessDenied:
                        return "Access Denied";
                    case ErrorCode.AccountProblem:
                        return "There is a problem with your AWS account that prevents the operation from completing successfully.";
                    case ErrorCode.AllAccessDisabled:
                        return "All access to this Amazon S3 resource has been disabled.";
                    case ErrorCode.AmbiguousGrantByEmailAddress:
                        return "The email address you provided is associated with more than one account.";
                    case ErrorCode.AuthorizationHeaderMalformed:
                        return "The authorization header you provided is invalid.";
                    case ErrorCode.AuthorizationQueryParametersError:
                        return "The query-string authentication parameters you provided are missing or malformed.";
                    case ErrorCode.ConditionalRequestConflict:
                        return "The conditional request cannot succeed due to a conflicting operation against this resource.";
                    case ErrorCode.MalformedTrailerError:
                        return "The request contained trailing data that was not well-formed or did not conform to our published schema.";
                    case ErrorCode.AccessControlListNotSupported:
                        return "The bucket does not allow ACLs";
                    case ErrorCode.NoSuchTagSet:
                        return "The TagSet does not exist";
                    case ErrorCode.XAmzContentSHA256Mismatch:
                        return "The provided 'x-amz-content-sha256' header does not match what was computed.";
                    case ErrorCode.BadDigest:
                        return "The Content-MD5 you specified did not match what we received.";
                    case ErrorCode.BucketAlreadyExists:
                        return "The requested bucket name is not available. The bucket namespace is shared by all users of the system. Please select a different name and try again.";
                    case ErrorCode.BucketAlreadyOwnedByYou:
                        return "The bucket you tried to create already exists, and you own it.";
                    case ErrorCode.BucketNotEmpty:
                        return "The bucket you tried to delete is not empty.";
                    case ErrorCode.CredentialsNotSupported:
                        return "This request does not support credentials.";
                    case ErrorCode.CrossLocationLoggingProhibited:
                        return "Cross-location logging not allowed. Buckets in one geographic location cannot log information to a bucket in another location.";
                    case ErrorCode.EntityTooSmall:
                        return "Your proposed upload is smaller than the minimum allowed size";
                    case ErrorCode.EntityTooLarge:
                        return "Your proposed upload exceeds the maximum allowed size";
                    case ErrorCode.ExpiredToken:
                        return "The provided token has expired.";
                    case ErrorCode.IllegalVersioningConfigurationException:
                        return "Indicates that the versioning configuration specified in the request is invalid.";
                    case ErrorCode.IncompleteBody:
                        return "You did not provide the number of bytes specified by the Content-Length HTTP header.";
                    case ErrorCode.IncorrectNumberOfFilesInPostRequest:
                        return "POST requires exactly one file upload per request.";
                    case ErrorCode.InlineDataTooLarge:
                        return "Inline data exceeds the maximum allowed size.";
                    case ErrorCode.InternalError:
                        return "We encountered an internal error. Please try again.";
                    case ErrorCode.InvalidAccessKeyId:
                        return "The AWS Access Key Id you provided does not exist in our records.";
                    case ErrorCode.InvalidAddressingHeader:
                        return "You must specify the Anonymous role.";
                    case ErrorCode.InvalidArgument:
                        return "Invalid Argument.";
                    case ErrorCode.InvalidBucketName:
                        return "The specified bucket is not valid.";
                    case ErrorCode.InvalidBucketState:
                        return "The request is not valid with the current state of the bucket.";
                    case ErrorCode.InvalidDigest:
                        return "The Content-MD5 you specified was invalid.";
                    case ErrorCode.InvalidEncryptionAlgorithmError:
                        return "The encryption request you specified is not valid. The valid value is AES256.";
                    case ErrorCode.InvalidLocationConstraint:
                        return "The specified location constraint is not valid.";
                    case ErrorCode.InvalidObjectState:
                        return "The operation is not valid for the current state of the object.";
                    case ErrorCode.GlacierExpeditedRetrievalNotAvailable:
                        return "Expedited retrievals are currently not available. Try again later.";
                    case ErrorCode.InvalidPart:
                        return "One or more of the specified parts could not be found.  The part may not have been uploaded, or the specified entity tag may not match the part's entity tag.";
                    case ErrorCode.InvalidPartOrder:
                        return "The list of parts was not in ascending order. Parts must be ordered by part number.";
                    case ErrorCode.InvalidPayer:
                        return "All access to this object has been disabled.";
                    case ErrorCode.InvalidPolicyDocument:
                        return "The content of the form does not meet the conditions specified in the policy document.";
                    case ErrorCode.InvalidRange:
                        return "The requested range is not satisfiable";
                    case ErrorCode.InvalidRequest:
                        return "Your request is invalid.";
                    case ErrorCode.InvalidSecurity:
                        return "The provided security credentials are not valid.";
                    case ErrorCode.InvalidSOAPRequest:
                        return "The SOAP request body is invalid.";
                    case ErrorCode.InvalidStorageClass:
                        return "The storage class you specified is not valid";
                    case ErrorCode.InvalidTag:
                        return "The tag provided was not a valid tag. This error can occur if the tag did not pass input validation.";
                    case ErrorCode.InvalidTargetBucketForLogging:
                        return "The target bucket for logging does not exist, is not owned by you, or does not have the appropriate grants for the log-delivery group.";
                    case ErrorCode.InvalidToken:
                        return "The provided token is malformed or otherwise invalid.";
                    case ErrorCode.InvalidURI:
                        return "Couldn't parse the specified URI.";
                    case ErrorCode.KeyTooLongError:
                        return "Your key is too long";
                    case ErrorCode.MalformedACLError:
                        return "The XML you provided was not well-formed or did not validate against our published schema";
                    case ErrorCode.MalformedPOSTRequest:
                        return "The body of your POST request is not well-formed multipart/form-data.";
                    case ErrorCode.MalformedXML:
                        return "The XML you provided was not well-formed or did not validate against our published schema";
                    case ErrorCode.MaxMessageLengthExceeded:
                        return "Your request was too big.";
                    case ErrorCode.MaxPostPreDataLengthExceededError:
                        return "Your POST request fields preceding the upload file were too large.";
                    case ErrorCode.MetadataTooLarge:
                        return "Your metadata headers exceed the maximum allowed metadata size.";
                    case ErrorCode.MethodNotAllowed:
                        return "The specified method is not allowed against this resource.";
                    case ErrorCode.MissingAttachment:
                        return "A SOAP attachment was expected, but none were found.";
                    case ErrorCode.MissingContentLength:
                        return "You must provide the Content-Length HTTP header.";
                    case ErrorCode.MissingRequestBodyError:
                        return "Request Body is empty";
                    case ErrorCode.MissingSecurityElement:
                        return "The SOAP 1.1 request is missing a security element.";
                    case ErrorCode.MissingSecurityHeader:
                        return "Your request is missing a required header.";
                    case ErrorCode.NoLoggingStatusForKey:
                        return "There is no such thing as a logging status subresource for a key.";
                    case ErrorCode.NoSuchBucket:
                        return "The specified bucket does not exist";
                    case ErrorCode.NoSuchBucketPolicy:
                        return "The bucket policy does not exist";
                    case ErrorCode.NoSuchKey:
                        return "The specified key does not exist.";
                    case ErrorCode.NoSuchLifecycleConfiguration:
                        return "The lifecycle configuration does not exist";
                    case ErrorCode.NoSuchTagSetError:
                        return "The TagSet does not exist.";
                    case ErrorCode.NoSuchUpload:
                        return "The specified upload does not exist. The upload ID may be invalid, or the upload may have been aborted or completed.";
                    case ErrorCode.NoSuchVersion:
                        return "The version ID specified in the request does not match an existing version.";
                    case ErrorCode.NotImplemented:
                        return "A header you provided implies functionality that is not implemented";
                    case ErrorCode.NotModified:
                        return "Not Modified";
                    case ErrorCode.InvalidPartNumber:
                        return "The requested partnumber is not satisfiable";
                    case ErrorCode.OwnershipControlsNotFoundError:
                        return "The bucket ownership controls were not found";
                    case ErrorCode.MaxPostPreDataLengthExceeded:
                        return "Your POST request fields preceeding the upload file was too large.";
                    case ErrorCode.NotSignedUp:
                        return "Your account is not signed up for the Amazon S3 service.";
                    case ErrorCode.ObjectAlreadyInActiveTierError:
                        return "This action is not allowed against this storage tier.";
                    case ErrorCode.OperationAborted:
                        return "A conflicting conditional operation is currently in progress against this resource. Try again.";
                    case ErrorCode.PermanentRedirect:
                        return "The bucket you are attempting to access must be addressed using the specified endpoint. Send all future requests to this endpoint.";
                    case ErrorCode.PreconditionFailed:
                        return "At least one of the pre-conditions you specified did not hold";
                    case ErrorCode.Redirect:
                        return "Temporary redirect.";
                    case ErrorCode.RestoreAlreadyInProgress:
                        return "Object restore is already in progress.";
                    case ErrorCode.RequestIsNotMultiPartContent:
                        return "Bucket POST must be of the enclosure-type multipart/form-data.";
                    case ErrorCode.RequestTimeout:
                        return "Your socket connection to the server was not read from or written to within the timeout period.";
                    case ErrorCode.RequestTimeTooSkewed:
                        return "The difference between the request time and the current time is too large.";
                    case ErrorCode.RequestTorrentOfBucketError:
                        return "Requesting the torrent file of a bucket is not permitted.";
                    case ErrorCode.SignatureDoesNotMatch:
                        return "The request signature we calculated does not match the signature you provided. Check your key and signing method.";
                    case ErrorCode.ServiceUnavailable:
                        return "Reduce your request rate.";
                    case ErrorCode.SlowDown:
                        return "Reduce your request rate.";
                    case ErrorCode.TemporaryRedirect:
                        return "You are being redirected to the bucket while DNS updates.";
                    case ErrorCode.TokenRefreshRequired:
                        return "The provided token must be refreshed.";
                    case ErrorCode.TooManyBuckets:
                        return "You have attempted to create more buckets than allowed.";
                    case ErrorCode.UnexpectedContent:
                        return "This request does not support content.";
                    case ErrorCode.UnresolvableGrantByEmailAddress:
                        return "The email address you provided does not match any account on record.";
                    case ErrorCode.UserKeyMustBeSpecified:
                        return "The bucket POST must contain the specified field name. If it is specified, check the order of the fields.";
                    case ErrorCode.ServerSideEncryptionConfigurationNotFoundError:
                        return "The server side encryption configuration was not found.";
                    default:
                        return "An error of an unknown type was encountered.";
                }
            }
            set
            {
                _Message = value;
            }
        }

        /// <summary>
        /// Object key.
        /// </summary>
        [XmlElement(ElementName = "Key")]
        public string Key { get; set; } = null;

        /// <summary>
        /// The version identifier for the resource.
        /// </summary>
        [XmlElement(ElementName = "VersionId")]
        public string VersionId { get; set; } = null;

        /// <summary>
        /// Bucket name, as Amazon S3 includes for NoSuchBucket.
        /// Populated automatically from the request for NoSuchBucket when not set.  Omitted when null or empty.
        /// </summary>
        [XmlElement(ElementName = "BucketName")]
        public string BucketName { get; set; } = null;

        /// <summary>
        /// Upload ID, as Amazon S3 includes for NoSuchUpload.
        /// Populated automatically from the request for NoSuchUpload when not set.  Omitted when null or empty.
        /// </summary>
        [XmlElement(ElementName = "UploadId")]
        public string UploadId { get; set; } = null;

        /// <summary>
        /// Name of the invalid argument, as Amazon S3 includes for InvalidArgument (for example max-keys or partNumber).
        /// Omitted when null or empty.
        /// </summary>
        [XmlElement(ElementName = "ArgumentName")]
        public string ArgumentName { get; set; } = null;

        /// <summary>
        /// Value of the invalid argument, as Amazon S3 includes for InvalidArgument.
        /// Omitted when null (an empty string is serialized, as Amazon S3 does for an empty value).
        /// </summary>
        [XmlElement(ElementName = "ArgumentValue")]
        public string ArgumentValue { get; set; } = null;

        /// <summary>
        /// Name of the condition that failed, as Amazon S3 includes for PreconditionFailed (for example If-Match).
        /// Omitted when null or empty.
        /// </summary>
        [XmlElement(ElementName = "Condition")]
        public string Condition { get; set; } = null;

        /// <summary>
        /// The Range header value that could not be satisfied, as Amazon S3 includes for InvalidRange.
        /// Populated automatically from the request for InvalidRange when not set.  Omitted when null or empty.
        /// </summary>
        [XmlElement(ElementName = "RangeRequested")]
        public string RangeRequested { get; set; } = null;

        /// <summary>
        /// Size of the object, as Amazon S3 includes for InvalidRange.
        /// Omitted when null.  Minimum value is 0.
        /// </summary>
        [XmlElement(ElementName = "ActualObjectSize")]
        public long? ActualObjectSize
        {
            get
            {
                return _ActualObjectSize;
            }
            set
            {
                if (value != null && value.Value < 0) throw new ArgumentOutOfRangeException(nameof(ActualObjectSize));
                _ActualObjectSize = value;
            }
        }

        /// <summary>
        /// The part number requested, as Amazon S3 includes for InvalidPartNumber.
        /// Populated automatically from the request for InvalidPartNumber when not set.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "PartNumberRequested")]
        public int? PartNumberRequested { get; set; } = null;

        /// <summary>
        /// Number of parts in the object, as Amazon S3 includes for InvalidPartNumber (1 for an object uploaded in one request).
        /// Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "ActualPartCount")]
        public int? ActualPartCount { get; set; } = null;

        /// <summary>
        /// The HTTP method that is not allowed, as Amazon S3 includes for MethodNotAllowed.  Omitted when null or empty.
        /// </summary>
        [XmlElement(ElementName = "Method")]
        public string Method { get; set; } = null;

        /// <summary>
        /// The kind of resource the method is not allowed on (for example CORS or VERSIONING), as Amazon S3 includes for
        /// MethodNotAllowed.  Omitted when null or empty.
        /// </summary>
        [XmlElement(ElementName = "ResourceType")]
        public string ResourceType { get; set; } = null;

        /// <summary>
        /// The largest number of bytes accepted before the file part of a POST upload, as Amazon S3 includes for
        /// MaxPostPreDataLengthExceeded.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "MaxPostPreDataLengthBytes")]
        public long? MaxPostPreDataLengthBytes { get; set; } = null;

        /// <summary>
        /// The size of the upload, as Amazon S3 includes for EntityTooSmall and EntityTooLarge.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "ProposedSize")]
        public long? ProposedSize { get; set; } = null;

        /// <summary>
        /// The smallest size allowed, as Amazon S3 includes for EntityTooSmall.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "MinSizeAllowed")]
        public long? MinSizeAllowed { get; set; } = null;

        /// <summary>
        /// The largest size allowed, as Amazon S3 includes for EntityTooLarge.  Omitted when null.
        /// </summary>
        [XmlElement(ElementName = "MaxSizeAllowed")]
        public long? MaxSizeAllowed { get; set; } = null;

        /// <summary>
        /// The request header naming functionality that is not implemented, as Amazon S3 includes for NotImplemented (for
        /// example Transfer-Encoding).  Omitted when null or empty.
        /// </summary>
        [XmlElement(ElementName = "Header")]
        public string Header { get; set; } = null;

        /// <summary>
        /// The name of the required header a request is missing, as Amazon S3 includes for MissingSecurityHeader (for example
        /// x-amz-acl).  Omitted when null or empty.
        /// </summary>
        [XmlElement(ElementName = "MissingHeaderName")]
        public string MissingHeaderName { get; set; } = null;

        /// <summary>
        /// The X-Amz-Expires value of an expired Signature Version 4 presigned URL, as Amazon S3 includes for AccessDenied
        /// ("Request has expired").  Sent as the X-Amz-Expires element.  Omitted when null or empty.
        /// </summary>
        [XmlElement(ElementName = "X-Amz-Expires")]
        public string AmzExpires { get; set; } = null;

        /// <summary>
        /// When an expired presigned URL expired, in ISO 8601 (yyyy-MM-ddTHH:mm:ssZ), as Amazon S3 includes for AccessDenied
        /// ("Request has expired").  Omitted when null or empty.
        /// </summary>
        [XmlElement(ElementName = "Expires")]
        public string Expires { get; set; } = null;

        /// <summary>
        /// The server's time when it refused an expired presigned URL, in ISO 8601 (yyyy-MM-ddTHH:mm:ssZ), as Amazon S3
        /// includes for AccessDenied ("Request has expired").  Omitted when null or empty.
        /// </summary>
        [XmlElement(ElementName = "ServerTime")]
        public string ServerTime { get; set; } = null;

        /// <summary>
        /// The x-amz-content-sha256 value the client sent, as Amazon S3 includes for XAmzContentSHA256Mismatch.  Omitted when
        /// null or empty.
        /// </summary>
        [XmlElement(ElementName = "ClientComputedContentSHA256")]
        public string ClientComputedContentSHA256 { get; set; } = null;

        /// <summary>
        /// The SHA-256 of the body as received (lowercase hexadecimal), as Amazon S3 includes for XAmzContentSHA256Mismatch.
        /// Omitted when null or empty.
        /// </summary>
        [XmlElement(ElementName = "S3ComputedContentSHA256")]
        public string S3ComputedContentSHA256 { get; set; } = null;

        /// <summary>
        /// Unique identifier for the request.
        /// </summary>
        [XmlElement(ElementName = "RequestId")]
        public string RequestId { get; set; } = null;

        /// <summary>
        /// The resource incident to the request.
        /// </summary>
        [XmlElement(ElementName = "Resource")]
        public string Resource { get; set; } = null;

        /// <summary>
        /// Host identifier.
        /// </summary>
        [XmlElement(ElementName = "HostId")]
        public string HostId { get; set; } = null;

        /// <summary>
        /// HTTP status code.  Defaults to the status Amazon S3 sends for Code (500 when CustomCode is set); set it to answer
        /// with another status, for example for a CustomCode.  Not serialized into the error body.
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when set outside 100 to 599.</exception>
        [XmlIgnore]
        public int HttpStatusCode
        {
            get
            {
                if (_HttpStatusCode != null) return _HttpStatusCode.Value;
                if (!String.IsNullOrEmpty(CustomCode)) return 500;
                switch (Code)
                {
                    case ErrorCode.AccessDenied:
                        return 403;
                    case ErrorCode.AccountProblem:
                        return 403;
                    case ErrorCode.AllAccessDisabled:
                        return 403;
                    case ErrorCode.AmbiguousGrantByEmailAddress:
                        return 400;
                    case ErrorCode.AuthorizationHeaderMalformed:
                        return 400;
                    case ErrorCode.AuthorizationQueryParametersError:
                        return 400;
                    case ErrorCode.ConditionalRequestConflict:
                        return 409;
                    case ErrorCode.MalformedTrailerError:
                        return 400;
                    case ErrorCode.AccessControlListNotSupported:
                        return 400;
                    case ErrorCode.NoSuchTagSet:
                        return 404;
                    case ErrorCode.XAmzContentSHA256Mismatch:
                        return 400;
                    case ErrorCode.BadDigest:
                        return 400;
                    case ErrorCode.BucketAlreadyExists:
                        return 409;
                    case ErrorCode.BucketAlreadyOwnedByYou:
                        return 409;
                    case ErrorCode.BucketNotEmpty:
                        return 409;
                    case ErrorCode.CredentialsNotSupported:
                        return 400;
                    case ErrorCode.CrossLocationLoggingProhibited:
                        return 403;
                    case ErrorCode.EntityTooSmall:
                        return 400;
                    case ErrorCode.EntityTooLarge:
                        return 400;
                    case ErrorCode.ExpiredToken:
                        return 400;
                    case ErrorCode.IllegalVersioningConfigurationException:
                        return 400;
                    case ErrorCode.IncompleteBody:
                        return 400;
                    case ErrorCode.IncorrectNumberOfFilesInPostRequest:
                        return 400;
                    case ErrorCode.InlineDataTooLarge:
                        return 400;
                    case ErrorCode.InternalError:
                        return 500;
                    case ErrorCode.InvalidAccessKeyId:
                        return 403;
                    case ErrorCode.InvalidAddressingHeader:
                        return 400;
                    case ErrorCode.InvalidArgument:
                        return 400;
                    case ErrorCode.InvalidBucketName:
                        return 400;
                    case ErrorCode.InvalidBucketState:
                        return 409;
                    case ErrorCode.InvalidDigest:
                        return 400;
                    case ErrorCode.InvalidEncryptionAlgorithmError:
                        return 400;
                    case ErrorCode.InvalidLocationConstraint:
                        return 400;
                    case ErrorCode.InvalidObjectState:
                        return 403;
                    case ErrorCode.GlacierExpeditedRetrievalNotAvailable:
                        return 503;
                    case ErrorCode.InvalidPart:
                        return 400;
                    case ErrorCode.InvalidPartOrder:
                        return 400;
                    case ErrorCode.InvalidPayer:
                        return 403;
                    case ErrorCode.InvalidPolicyDocument:
                        return 400;
                    case ErrorCode.InvalidRange:
                        return 416;
                    case ErrorCode.InvalidRequest:
                        return 400;
                    case ErrorCode.InvalidSecurity:
                        return 403;
                    case ErrorCode.InvalidSOAPRequest:
                        return 400;
                    case ErrorCode.InvalidStorageClass:
                        return 400;
                    case ErrorCode.InvalidTag:
                        return 400;
                    case ErrorCode.InvalidTargetBucketForLogging:
                        return 400;
                    case ErrorCode.InvalidToken:
                        return 400;
                    case ErrorCode.InvalidURI:
                        return 400;
                    case ErrorCode.KeyTooLongError:
                        return 400;
                    case ErrorCode.MalformedACLError:
                        return 400;
                    case ErrorCode.MalformedPOSTRequest:
                        return 400;
                    case ErrorCode.MalformedXML:
                        return 400;
                    case ErrorCode.MaxMessageLengthExceeded:
                        return 400;
                    case ErrorCode.MaxPostPreDataLengthExceededError:
                        return 400;
                    case ErrorCode.MetadataTooLarge:
                        return 400;
                    case ErrorCode.MethodNotAllowed:
                        return 405;
                    case ErrorCode.MissingAttachment:
                        return 400;
                    case ErrorCode.MissingContentLength:
                        return 411;
                    case ErrorCode.MissingRequestBodyError:
                        return 400;
                    case ErrorCode.MissingSecurityElement:
                        return 400;
                    case ErrorCode.MissingSecurityHeader:
                        return 400;
                    case ErrorCode.NoLoggingStatusForKey:
                        return 400;
                    case ErrorCode.NoSuchBucket:
                        return 404;
                    case ErrorCode.NoSuchBucketPolicy:
                        return 404;
                    case ErrorCode.NoSuchKey:
                        return 404;
                    case ErrorCode.NoSuchLifecycleConfiguration:
                        return 404;
                    case ErrorCode.NoSuchTagSetError:
                        return 404;
                    case ErrorCode.NoSuchUpload:
                        return 404;
                    case ErrorCode.NoSuchVersion:
                        return 404;
                    case ErrorCode.NotImplemented:
                        return 501;
                    case ErrorCode.NotModified:
                        return 304;
                    case ErrorCode.InvalidPartNumber:
                        return 416;
                    case ErrorCode.OwnershipControlsNotFoundError:
                        return 404;
                    case ErrorCode.MaxPostPreDataLengthExceeded:
                        return 400;
                    case ErrorCode.NotSignedUp:
                        return 403;
                    case ErrorCode.ObjectAlreadyInActiveTierError:
                        return 403;
                    case ErrorCode.OperationAborted:
                        return 409;
                    case ErrorCode.PermanentRedirect:
                        return 301;
                    case ErrorCode.PreconditionFailed:
                        return 412;
                    case ErrorCode.Redirect:
                        return 307;
                    case ErrorCode.RestoreAlreadyInProgress:
                        return 409;
                    case ErrorCode.RequestIsNotMultiPartContent:
                        return 400;
                    case ErrorCode.RequestTimeout:
                        return 400;
                    case ErrorCode.RequestTimeTooSkewed:
                        return 403;
                    case ErrorCode.RequestTorrentOfBucketError:
                        return 400;
                    case ErrorCode.SignatureDoesNotMatch:
                        return 403;
                    case ErrorCode.ServiceUnavailable:
                        return 503;
                    case ErrorCode.SlowDown:
                        return 503;
                    case ErrorCode.TemporaryRedirect:
                        return 307;
                    case ErrorCode.TokenRefreshRequired:
                        return 400;
                    case ErrorCode.TooManyBuckets:
                        return 400;
                    case ErrorCode.UnexpectedContent:
                        return 400;
                    case ErrorCode.UnresolvableGrantByEmailAddress:
                        return 400;
                    case ErrorCode.UserKeyMustBeSpecified:
                        return 400;
                    case ErrorCode.ServerSideEncryptionConfigurationNotFoundError:
                        return 400;
                    default:
                        return 500;
                }
            }
            set
            {
                if (value < 100 || value > 599) throw new ArgumentOutOfRangeException(nameof(HttpStatusCode));
                _HttpStatusCode = value;
            }
        }

        #endregion

        #region Private-Members

        private string _Message = null;
        private long? _ActualObjectSize = null;
        private int? _HttpStatusCode = null;

        private static readonly Dictionary<ErrorCode, string> _NamesByCode = BuildNames();
        private static readonly Dictionary<string, ErrorCode> _CodesByName = BuildCodes();

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public Error()
        {

        }

        /// <summary>
        /// Instantiate.
        /// </summary>
        /// <param name="error">ErrorCode.</param>
        /// <param name="key">Key.</param>
        /// <param name="versionId">Version ID.</param>
        /// <param name="requestId">Request ID.</param>
        /// <param name="resource">Resource.</param>
        public Error(ErrorCode error, string key = null, string versionId = null, string requestId = null, string resource = null)
        {
            Code = error;
            Key = key;
            VersionId = versionId;
            RequestId = requestId;
            Resource = resource;
        }

        /// <summary>
        /// Instantiate an error with an Amazon S3 code that ErrorCode does not list (see CustomCode), for example
        /// new Error("SlowDown", 503, "Please reduce your request rate.").  A code that ErrorCode lists sets Code instead,
        /// and the status and message given still apply.
        /// </summary>
        /// <param name="code">Error code sent in the Code element.  Cannot be null or empty.</param>
        /// <param name="httpStatusCode">HTTP status code, 100 to 599.</param>
        /// <param name="message">Message, or null to send none (for a listed code, null keeps the default message).</param>
        /// <exception cref="ArgumentNullException">Thrown when code is null or empty.</exception>
        /// <exception cref="ArgumentOutOfRangeException">Thrown when httpStatusCode is outside 100 to 599.</exception>
        public Error(string code, int httpStatusCode, string message = null)
        {
            if (String.IsNullOrEmpty(code)) throw new ArgumentNullException(nameof(code));
            WireCode = code;
            HttpStatusCode = httpStatusCode;
            if (message != null) Message = message;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeKey()
        {
            return !String.IsNullOrEmpty(Key);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeVersionId()
        {
            return !String.IsNullOrEmpty(VersionId);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeBucketName()
        {
            return !String.IsNullOrEmpty(BucketName);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeUploadId()
        {
            return !String.IsNullOrEmpty(UploadId);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeArgumentName()
        {
            return !String.IsNullOrEmpty(ArgumentName);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeArgumentValue()
        {
            return ArgumentValue != null;
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeCondition()
        {
            return !String.IsNullOrEmpty(Condition);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeRangeRequested()
        {
            return !String.IsNullOrEmpty(RangeRequested);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeActualObjectSize()
        {
            return ActualObjectSize != null;
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializePartNumberRequested()
        {
            return PartNumberRequested != null;
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeActualPartCount()
        {
            return ActualPartCount != null;
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeMethod()
        {
            return !String.IsNullOrEmpty(Method);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeResourceType()
        {
            return !String.IsNullOrEmpty(ResourceType);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeMaxPostPreDataLengthBytes()
        {
            return MaxPostPreDataLengthBytes != null;
        }

        /// <summary>
        /// Whether ProposedSize is serialized.
        /// </summary>
        /// <returns>True when set.</returns>
        public bool ShouldSerializeProposedSize()
        {
            return ProposedSize != null;
        }

        /// <summary>
        /// Whether MinSizeAllowed is serialized.
        /// </summary>
        /// <returns>True when set.</returns>
        public bool ShouldSerializeMinSizeAllowed()
        {
            return MinSizeAllowed != null;
        }

        /// <summary>
        /// Whether MaxSizeAllowed is serialized.
        /// </summary>
        /// <returns>True when set.</returns>
        public bool ShouldSerializeMaxSizeAllowed()
        {
            return MaxSizeAllowed != null;
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeHeader()
        {
            return !String.IsNullOrEmpty(Header);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeMissingHeaderName()
        {
            return !String.IsNullOrEmpty(MissingHeaderName);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeAmzExpires()
        {
            return !String.IsNullOrEmpty(AmzExpires);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeExpires()
        {
            return !String.IsNullOrEmpty(Expires);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeServerTime()
        {
            return !String.IsNullOrEmpty(ServerTime);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeClientComputedContentSHA256()
        {
            return !String.IsNullOrEmpty(ClientComputedContentSHA256);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeS3ComputedContentSHA256()
        {
            return !String.IsNullOrEmpty(S3ComputedContentSHA256);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeRequestId()
        {
            return !String.IsNullOrEmpty(RequestId);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeResource()
        {
            return !String.IsNullOrEmpty(Resource);
        }

        /// <summary>
        /// Helper method for XML serialization.
        /// </summary>
        /// <returns>Boolean.</returns>
        public bool ShouldSerializeHostId()
        {
            return !String.IsNullOrEmpty(HostId);
        }

        #endregion

        #region Private-Methods

        private static string NameOf(ErrorCode code)
        {
            if (_NamesByCode.TryGetValue(code, out string name)) return name;
            return code.ToString();
        }

        private static Dictionary<ErrorCode, string> BuildNames()
        {
            Dictionary<ErrorCode, string> ret = new Dictionary<ErrorCode, string>();
            foreach (FieldInfo field in typeof(ErrorCode).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                XmlEnumAttribute attr = field.GetCustomAttribute<XmlEnumAttribute>();
                ret[(ErrorCode)field.GetValue(null)] = attr != null && !String.IsNullOrEmpty(attr.Name) ? attr.Name : field.Name;
            }

            return ret;
        }

        private static Dictionary<string, ErrorCode> BuildCodes()
        {
            Dictionary<string, ErrorCode> ret = new Dictionary<string, ErrorCode>(StringComparer.Ordinal);
            foreach (FieldInfo field in typeof(ErrorCode).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                XmlEnumAttribute attr = field.GetCustomAttribute<XmlEnumAttribute>();
                string name = attr != null && !String.IsNullOrEmpty(attr.Name) ? attr.Name : field.Name;
                if (!ret.ContainsKey(name)) ret[name] = (ErrorCode)field.GetValue(null);
            }

            return ret;
        }

        #endregion
    }
}
