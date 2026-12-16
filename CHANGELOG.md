# Change Log

## Current Version

v8.6.0 (2026-12-16)

Three gaps in how requests are authenticated and parsed. A minor release because it adds a setting and changes answers; see "Changed".

Added

- The `x-amz-*` query parameters of a Signature Version 4 presigned URL act as the request headers they stand for, as on Amazon S3. Presigners such as the AWS SDK for JavaScript v3 move `x-amz-meta-*`, `x-amz-checksum-*`, `x-amz-acl`, `x-amz-tagging`, `x-amz-storage-class`, `x-amz-copy-source`, and others into the query; S3Server ignored them, so a callback never saw the metadata, checksum, or ACL the URL was signed with. They are added to the request's headers before it is parsed, so `S3Request` properties, routing (`CopyObject`), and `RetrieveHeaderValue` see them. The signed query value replaces an unsigned header of the same name. The parameters of the signature itself, and `x-amz-content-sha256`, `x-amz-decoded-content-length`, and `x-amz-trailer`, are not copied
- `S3ServerSettings.ApplyPresignedQueryHeaders` (default `true`). Set it to `false` behind a gateway that verifies presigned URLs and rewrites `x-amz-*` headers but forwards the original query string
- `ErrorCode.InvalidTag` (400), appended so existing values keep their numbers

Fixed

- An `Authorization` header that could not be parsed was `500 InternalError`. It is now Amazon S3's `400`: `AuthorizationHeaderMalformed` for a Signature Version 4 header with a malformed credential, and `InvalidArgument` (with `ArgumentName` and `ArgumentValue`) for another authorization type (`Bearer`, `Basic`), a header without a space, or a malformed Signature Version 2 header. Codes and messages were recorded from Amazon S3 (us-west-1) on 2026-12-16
- With `EnableSignatureV2`, a path-style request for a bucket failed with `403 SignatureDoesNotMatch` from clients that request `/bucket` and sign `/bucket/`, as botocore (boto3 and the AWS CLI) does: CreateBucket, HeadBucket, ListObjects, ListObjectsV2, the bucket subresources, DeleteBucket, and presigned bucket URLs. A signature over either form is accepted

Changed

- With `EnableSignatures`, a Signature Version 4 header that lacks `Credential`, `SignedHeaders`, or `Signature` is `400 AuthorizationHeaderMalformed`, as on Amazon S3; before, `403 AccessDenied`. With signatures disabled such a header is still ignored
- A callback that verifies checksums now sees the one a presigned URL carries. The AWS SDK for JavaScript v3 adds the CRC32 of an empty body to a presigned PutObject by default, which then does not match an upload with content, as on Amazon S3; presign with `requestChecksumCalculation: "WHEN_REQUIRED"`

v8.5.1 (2026-12-13)

Fixed

- A signed payload sent with `Content-Length` is verified on the read that reaches the declared length. In 8.5.0 the check ran only on a read that returned 0, so a callback that read exactly `Content-Length` bytes and stopped (a common pattern) never triggered it, and a body that did not match its `x-amz-content-sha256` was accepted. On a mismatch, that read now throws `XAmzContentSHA256Mismatch` and its bytes are not returned. Bodies without a declared length (`Transfer-Encoding: chunked`) are still verified on the read that returns 0

Tests

- A callback that reads exactly `Content-Length` bytes of a 200 KB body and stops: a matching body is read whole, and a mismatched one fails before the callback finishes (fails on 8.5.0)

v8.5.0 (2026-12-13)

Three defects found by an application adopting 8.4.0, fixed across the library, tests, and documentation, with the new answers checked against Amazon S3 (us-west-1) on 2026-12-13. A minor release because the fixes add public API; nothing is removed. See "Changed" for behavior that moves to match Amazon S3.

Added

- `ErrorCode.XAmzContentSHA256Mismatch` (400, "The provided 'x-amz-content-sha256' header does not match what was computed."), appended so existing values keep their numbers
- `Error.ClientComputedContentSHA256` and `Error.S3ComputedContentSHA256`, sent with `XAmzContentSHA256Mismatch` as Amazon S3 sends them (omitted when empty)
- `OperationLimitsSettings.UnreadBodyDrainMaxBytes` (default 64 MiB) and `OperationLimitsSettings.UnreadBodyDrainTimeoutMs` (default 5000, at most 300000): how much of an unread HTTP/1.1 request body S3Server reads and discards before it sends a response; 0 disables

Fixed

- A Signature Version 4 request whose `x-amz-content-sha256` is a body hash was verified by reading the whole body into one byte array, so a body over 2 GiB (the .NET array limit) was answered `500 InternalError`, silently when no `Logger` was set. The signature is now checked over the `x-amz-content-sha256` value (the last line of the canonical request) without reading the body, and the body is verified as it streams: `S3Request.Data` hashes what the callback reads, and the read that reaches the end of the body throws `S3Exception` with `400 XAmzContentSHA256Mismatch` instead of returning 0, so the callback never sees a successful end of a body that does not match; a body shorter than its `Content-Length` throws `IncompleteBody`. `DataAsBytes`, `DataAsString` (and so every XML body S3Server parses), and `ReadChunk` perform the same check. A callback that catches the error and returns is still answered with it, and a callback exception thrown after a body failure is answered with the body's error, not `500`.
- An empty body whose signed hash is not the empty body's is `400 XAmzContentSHA256Mismatch` before any callback
- Every error S3Server answers is logged through `S3ServerSettings.Logger`: `answering <status> <code> for request <id> (<method> <path>)`, with the whole exception for each `500 InternalError` (from a callback, a hook, or S3Server). Exceptions while sending an error response, and exceptions the webserver catches outside the request handler (`ExceptionEncountered`), are logged too; before, an exception while sending an error escaped unlogged
- Early refusals no longer reset the connection. When a response is sent before an HTTP/1.1 request's body was read (`EntityTooLarge` on the declared size, a refused signature, a POST over its policy's `content-length-range`, `RejectChunkedTransferEncoding`, a parse failure, or a hook or callback that answers without reading), the webserver closed the connection with unread bytes, the operating system sent a TCP reset, and clients still writing (.NET `HttpClient`, the AWS SDKs, curl) reported a reset instead of the error. S3Server now reads and discards the rest of the body first, up to `UnreadBodyDrainMaxBytes` or `UnreadBodyDrainTimeoutMs` (64 MiB or 5 seconds by default, the bound Switchboard 7.3.0 uses). A response that echoes the request body, HTTP/2 and HTTP/3 requests, and a chunked body the application read through `Http.Request` directly are not drained
- Default messages Amazon S3 sends differently, confirmed against Amazon S3: `MalformedXML` "The XML you provided was not well-formed or did not validate against our published schema" (no period, as `MalformedACLError` already had it), `AccessDenied` "Access Denied", `NoSuchBucket` "The specified bucket does not exist", `NoSuchBucketPolicy` "The bucket policy does not exist", `MissingRequestBodyError` "Request Body is empty", `NotImplemented` "A header you provided implies functionality that is not implemented", `KeyTooLongError` "Your key is too long", `InvalidStorageClass` "The storage class you specified is not valid", `InvalidDigest` "The Content-MD5 you specified was invalid.", `InvalidPartOrder` "The list of parts was not in ascending order. Parts must be ordered by part number.", `NoSuchUpload` "The specified upload does not exist. The upload ID may be invalid, or the upload may have been aborted or completed.", `InvalidAccessKeyId` "The AWS Access Key Id you provided does not exist in our records.", `SignatureDoesNotMatch` "The request signature we calculated does not match the signature you provided. Check your key and signing method.", and `RequestTimeTooSkewed` "The difference between the request time and the current time is too large."
- An empty XML body was `500 InternalError` for PutObjectTagging, PutBucketTagging, DeleteObjects, PutBucketVersioning, PutBucketLogging, PutBucketWebsite, PutObjectLegalHold, PutObjectRetention, SelectObjectContent, and CompleteMultipartUpload. It is now refused before the callback: `400 MissingRequestBodyError` "Request Body is empty" (Amazon S3's answer for PutObjectTagging and DeleteObjects), and for CompleteMultipartUpload `400 InvalidRequest` "You must specify at least one part" (Amazon S3's answer)
- `S3Request.ReadChunk` on a body sent with `Content-Length` (no chunk layer) returns the body in blocks of up to 64 KiB, ending with an empty final chunk; before, it parsed the body as HTTP chunk framing
- `S3Request.DataAsBytes` on a body larger than a byte array holds throws `InvalidOperationException` saying to read `Data` instead
- The README's `MaxPutObjectSize` default is 128 MiB, as the code has it (it said 5 GB)

Changed

- `x-amz-content-sha256` values that are neither 64 hexadecimal digits nor one of `UNSIGNED-PAYLOAD`, `STREAMING-UNSIGNED-PAYLOAD-TRAILER`, `STREAMING-AWS4-HMAC-SHA256-PAYLOAD[-TRAILER]`, and `STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD[-TRAILER]` are `400 InvalidArgument` with Amazon S3's message, `ArgumentName` and `ArgumentValue`; before, they were hashed against the body and answered `403 SignatureDoesNotMatch`. Uppercase hexadecimal is accepted, as on Amazon S3
- A body whose hash differs from `x-amz-content-sha256` is `400 XAmzContentSHA256Mismatch`, and the callback runs until it reads the end of the body; before, the body was hashed before the callback and the request answered `403 SignatureDoesNotMatch`. A callback that streams the body must read it to the end and must not commit what it stored until the final read returns (see `S3Request.Data` and the README)
- The default messages listed under "Fixed"; an application that compares messages sees Amazon S3's text
- `Logging.SignatureV4Validation` also logs the canonical request S3Server signed

Not changed

- A header-signed SigV4 request without `x-amz-content-sha256` is still signed over the body's hash, so its body is read into memory to verify the signature (and must be under 2 GiB). Amazon S3 requires the header; refusing it could break generic SigV4 signers
- Payload hashes are verified only when `EnableSignatures` is true, as before

Tests

- Signed payloads through `Data`, `ReadChunk`, and `DataAsBytes`, with and without `Transfer-Encoding: chunked`: matching bodies, mismatches failing the final read, callbacks that catch or wrap the error, UploadPart, a tagging body, invalid and uppercase hashes, an empty body, and a signed body over 2 GiB streamed and verified. 500 and 4xx logging, with and without a Logger. Early refusals with a 16 MiB body, each 20 times on new connections: EntityTooLarge, SignatureDoesNotMatch, a POST over `content-length-range`, `RejectChunkedTransferEncoding`, an `AuthenticatedRequestHandler` refusal, and a raw client that writes its whole body before reading (all fail without the drain). The confirmed default messages and empty XML bodies. Compatibility scenarios, run against Amazon S3: `XAmzContentSHA256Mismatch` with both hashes and nothing stored, an empty body mismatch, invalid and uppercase hashes, MalformedXML and MissingRequestBodyError on tagging, AccessDenied and SignatureDoesNotMatch messages, and messages on the existing NoSuchKey, NoSuchUpload, MalformedXML, MalformedACLError, MethodNotAllowed, NotImplemented, PreconditionFailed, InvalidRange, and EntityTooSmall scenarios

v8.4.0 (2026-12-12)

Amazon S3 answers found by an application adopting 8.3.3. A minor release because the multipart checksum fixes add public API; nothing is removed. See "Changed" for behavior that moves to match Amazon S3.

Added

- `ChecksumAlgorithmEnum.CRC64NVME`
- `Part.ChecksumCRC64NVME` (the parts of a `CompleteMultipartUpload` request and of a `ListPartsResult`)
- `CompleteMultipartUploadResult.ChecksumCRC64NVME` and `CompleteMultipartUploadResult.ChecksumType`
- `ListPartsResult.ChecksumType` and `Upload.ChecksumType` (ListMultipartUploads), next to their existing `ChecksumAlgorithm`
- `InitiateMultipartUploadResult.ChecksumAlgorithm` and `InitiateMultipartUploadResult.ChecksumType`, sent as the `x-amz-checksum-algorithm` and `x-amz-checksum-type` response headers of CreateMultipartUpload, as Amazon S3 sends them
- `S3Request.ChecksumAlgorithm` and `S3Request.ChecksumType`, from the `x-amz-checksum-algorithm` and `x-amz-checksum-type` request headers (CreateMultipartUpload; CompleteMultipartUpload sends `x-amz-checksum-type`)
- `Grantee` implements `IXmlSerializable` (`GetSchema`, `ReadXml`, `WriteXml`), and `Grant.GranteeInXsiNamespace` (for deserialization only; always null)

Fixed

- A POST form whose credential names another service is answered with Amazon S3's message, `incorrect service "ec2". This endpoint belongs to "s3".`, without the "Error parsing the X-Amz-Credential parameter;" prefix, which presigned URLs keep
- An unknown POST policy operator is `400 InvalidPolicyDocument` "Invalid Policy: Invalid Condition: unknown operation '<op>'.", as 8.3.1 had it (8.3.3 said "Invalid Simple-Condition"). "Invalid Simple-Condition" stays only for an object condition without exactly one property
- The default `EntityTooLarge` and `EntityTooSmall` messages are Amazon S3's: "Your proposed upload exceeds the maximum allowed size" and "Your proposed upload is smaller than the minimum allowed size" (no "object", no final period), as LocalStack's AWS-validated POST and multipart answers have them
- `EntityTooLarge` carries `ProposedSize` and `MaxSizeAllowed` as Amazon S3's does: a PutObject over `OperationLimits.MaxPutObjectSize` reports the declared size and the limit; a POST file over the policy's `content-length-range` reports the file's size and the policy maximum. S3Server counts (and discards) the rest of an oversized POST file to learn its size, up to `MaxPutObjectSize`, the most it reads for any file; past that, and for a `Transfer-Encoding: chunked` PutObject without a declared size, the rest of the body is left unread as before and only `MaxSizeAllowed` is sent. A POST file over `MaxPutObjectSize` now carries `MaxSizeAllowed`
- ACL grantees are written as Amazon S3 writes them, `<Grantee xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:type="CanonicalUser">` (or `Group`, or `AmazonCustomerByEmail`), for every `Grantee` including a plain one; before, a `CanonicalUser` was written with a generated `p4:type` prefix and a plain `Grantee` with no type. Request bodies are read with `xsi:type` under any prefix (including `p4:type`), and with the `<xsi:Grantee>` element the AWS SDK for .NET sends, whose grantee was dropped before. A grantee without `xsi:type` is `Group` when it has only a `URI`, `AmazonCustomerByEmail` when it has only an `EmailAddress`, and otherwise `CanonicalUser`; an unknown `xsi:type` is `400 MalformedACLError`
- `AmazonCustomerByEmail` no longer shares the `Group` XML type name
- A `PUT ?versioning` body without `Status` is `400 IllegalVersioningConfigurationException` "The Versioning element must be specified", as Amazon S3 answers; before, the callback received `Suspended`

Changed

- Parsed ACL grantees are `Grantee` instances whatever their `xsi:type` (before, an `xsi:type` the serializer knew produced a `CanonicalUser` or `Group` instance). Check `Grantee.GranteeType`
- `CompleteMultipartUploadResult` writes `ETag` after `Key` and before the checksums, in Amazon S3's order

Not changed, after checking Amazon S3

- A `Status` other than `Enabled` or `Suspended` (for example `Disabled` or `enabled`), or an `MfaDelete` other than `Enabled` or `Disabled`, stays `400 MalformedXML` before the callback: LocalStack's AWS-validated snapshot of `test_bucket_versioning_crud` (recorded 2026-02-21) has Amazon S3 answering `Status` `Disabled` and `enabled` with `MalformedXML`, and only a configuration without `Status` with `IllegalVersioningConfigurationException`

Documented

- S3Server has no chunk signature verifier. The seed signature of a `STREAMING-AWS4-HMAC-SHA256-PAYLOAD[-TRAILER]` request is verified, but chunk signatures, the trailer signature, and trailing checksums are not verified anywhere: not in `ReadChunk`, nor in `DataAsBytes`/`DataAsString`, so not for the XML bodies S3Server decodes before calling a callback (ACL, ownership controls, lifecycle, tagging, versioning, DeleteObjects, CompleteMultipartUpload, and the others). See `S3Request.AwsChunked` and the README

Tests

- Versioning bodies without `Status`, with unknown `Status` and `MfaDelete` values, not well-formed, with another root, and from the AWS SDK; grantee XML for each type, round trips, the `xsi`, `p4`, and untyped forms bare and namespaced, an unknown `xsi:type`, and the AWS SDK reading and writing ACLs; CreateMultipartUpload checksum headers both ways, CompleteMultipartUpload, ListParts, and ListMultipartUploads CRC64NVME and `ChecksumType` through the AWS SDK, element order and omission; `EntityTooLarge` and `EntityTooSmall` messages and sizes for PutObject, chunked PutObject, POST files over the policy (counted, and past `MaxPutObjectSize`) and `PostPolicy.Evaluate`; the exact POST `incorrect service` and unknown-operator messages. Compatibility scenarios for the grantee `xsi:type`, versioning without `Status` and with `Disabled`, CreateMultipartUpload with CRC64NVME `FULL_OBJECT` through ListParts and ListMultipartUploads, and POST `ec2` credentials, `content-length-range` sizes, and an unknown operator

v8.3.3 (2026-12-12)

Answers checked against Amazon S3 (us-west-1) on 2026-12-12. Two 8.3.1 behaviors are reversed to match Amazon S3; see "Changed".

Fixed

- An aws-chunked body whose request names trailers in `x-amz-trailer` but that lacks one of them, or carries a different or extra trailer, is answered `400 MalformedTrailerError` (with Amazon S3's message) and the write fails, so nothing is stored. `ReadChunk` throws it after the final frame, and `DataAsBytes`/`DataAsString` throw it when decoding. A request without `x-amz-trailer` is not checked
- The default `InvalidPart` message is Amazon S3's: "One or more of the specified parts could not be found.  The part may not have been uploaded, or the specified entity tag may not match the part's entity tag." (two spaces after "found.")
- A Signature Version 4 presigned URL with `X-Amz-Expires=0` is `403 AccessDenied` "Request has expired", not `400`
- A POST form's malformed `x-amz-credential` is `400 InvalidArgument` ("the Credential is mal-formed; expecting \"<YOUR-AKID>/YYYYMMDD/REGION/SERVICE/aws4_request\".", `ArgumentName` `x-amz-credential`), and a credential naming another service, terminator, or an invalid region or date is `400 InvalidArgument` naming `x-amz-credential`, as Amazon S3 answers forms (presigned URLs keep `400 AuthorizationQueryParametersError`). A missing or malformed `x-amz-date` is `400 InvalidArgument` naming `x-amz-date`
- An unknown policy operator is refused with the message "Invalid Policy: Invalid Simple-Condition: unknown operation 'sounds-like'." (8.4.0 restores "Invalid Condition", Amazon S3's wording)

Changed

- A POST form's `x-amz-date` no longer has to fall on the credential scope date: Amazon S3 accepts another day (8.3.1 refused it)
- An object policy condition with more or fewer than one property is refused when the policy is decoded, `400 InvalidPolicyDocument` "Invalid Policy: Invalid Simple-Condition: Simple-Conditions must have exactly one property specified.", as Amazon S3 answers (8.3.1 split it into one condition per property)
- Policy conditions are checked after `${filename}` substitution, as Amazon S3 does: pass `S3Request.PostFieldsResolved` to `PostPolicy.Evaluate` (8.3.1 documented `PostFields`)

Tests

- MalformedTrailerError for a missing, different, or extra trailer (ReadChunk) and for an ACL body (DataAsBytes), the InvalidPart message, a callback sending MalformedTrailerError, `X-Amz-Expires=0`, the `ec2` service message, POST credential and `x-amz-date` errors as `InvalidArgument`, a POST `x-amz-date` a day after the scope date accepted, two-property object conditions, and conditions checked after substitution. Compatibility scenarios for `X-Amz-Expires=0`, the `ec2` message, a missing trailer, and a POST without `Content-Type` (stored as `binary/octet-stream`)

v8.3.2 (2026-12-12)

Republishes 8.3.1 with the right binaries. The S3Server 8.3.0 and 8.3.1 packages on nuget.org were packed from stale build output and contain the 8.2.1 library under the new version numbers; they are unlisted. 8.3.2 contains everything described for 8.3.0 and 8.3.1 below. No code change from 8.3.1.

v8.3.1 (2026-12-12)

Fixes to browser-based POST uploads and their policies. Additive: no public API is removed; see "Changed".

Fixed

- `${filename}` is replaced by the base name of the file, the part of the part's filename after the last `/` or `\`, as AWS documents; before, the whole filename was used, so a path became part of the key
- A quoted `filename=` in the file part's `Content-Disposition` is read as browsers send it, without backslash escapes: `C:\fakepath\a.txt` is no longer read as `C:fakepatha.txt`
- `${filename}` is replaced in every form field, as AWS does, not only in `key`: the new `S3Request.PostFieldsResolved` has the substituted values (for example `Content-Disposition`, `success_action_redirect` and `x-amz-meta-*`), and the `success_action_redirect` and `success_action_status` S3Server answers with are taken from it. `PostFields` keeps the values as sent, which policy conditions are checked against (boto3 writes `{"key": "uploads/${filename}"}` into the policy)
- `PostPolicy.Parse` turns every property of an object condition into its own `eq` condition; before, `{"acl": "private", "bucket": "b"}` checked `acl` only. An empty object is `400 InvalidPolicyDocument`
- A Signature Version 4 POST is checked as presigned URLs are, before the secret key is looked up: `x-amz-date` must be present and well formed, and the credential scope must have a `yyyyMMdd` date equal to the day of `x-amz-date`, a valid region name, the `s3` service and the `aws4_request` terminator; a violation is `400 AuthorizationQueryParametersError` with the presigned checks' message. The region-name check (letters, digits and hyphens) now applies to presigned URLs too
- A policy condition with an operator other than `eq`, `starts-with` or `content-length-range` is refused with `400 InvalidPolicyDocument` ("Invalid Policy: Invalid Condition: unknown operation '...'.") when the policy is decoded; before, it failed later as `AccessDenied`
- `PostPolicyCondition.ToString` escapes quotes, backslashes and control characters, so the condition quoted in "Policy Condition failed" messages is valid JSON
- The policy's `content-length-range` is enforced while `PostFile` streams, whether or not the application calls `Evaluate`: past the tightest maximum, reading fails and the request is answered `400 EntityTooLarge` with `MaxSizeAllowed`; a file that ends below the largest minimum is `400 EntityTooSmall` with `ProposedSize` and `MinSizeAllowed`

Added

- `S3Request.PostFileBaseName`, `S3Request.PostFieldsResolved`
- `PostPolicy.GetContentLengthRange(out long? minimum, out long? maximum)`
- `Error.ProposedSize`, `Error.MinSizeAllowed`, `Error.MaxSizeAllowed`, written when set; `PostPolicy.Evaluate` fills them for `EntityTooSmall` and `EntityTooLarge`

Changed

- A POST whose policy has `content-length-range` now fails while the file is read when the file is outside it, even if the application does not evaluate the policy
- A policy with an unknown condition operator, or an empty object condition, is refused when decoded

Tests

- `PostUploads` suite: base names (Windows path, forward-slash path, mixed), substitution in every field and the redirect, object conditions with several properties, unknown operators, escaped `ToString`, SigV4 POST scope and `x-amz-date` errors, and streaming `content-length-range` (signed and unsigned forms). Compatibility scenario for a browser's `C:\fakepath` filename

v8.3.0 (2026-12-12)

Bucket lifecycle callbacks, new error codes and errors with any code, aws-chunked decoding of the ACL, ownership controls, and lifecycle bodies, and Amazon S3's answers for mixed authentication, malformed presigned credentials, expired presigned URLs, and plain chunked uploads. Additive minor release: no public API is removed; see "Changed" for behavior that differs from 8.2.1. The Amazon S3 answers below come from LocalStack's AWS-validated snapshots, the AWS documentation, and recorded Amazon S3 responses.

Added

- Bucket lifecycle configuration: `Bucket.ReadLifecycle` (`Func<S3Context, Task<LifecycleConfiguration>>`; return null to answer `404 NoSuchLifecycleConfiguration`, "The lifecycle configuration does not exist", with `BucketName`), `Bucket.WriteLifecycle` (`Func<S3Context, LifecycleConfiguration, Task>`) and `Bucket.DeleteLifecycle` (`Func<S3Context, Task>`, answered `204`) for `GET`, `PUT` and `DELETE /bucket?lifecycle`; request types `BucketReadLifecycle` (bucket read permission), `BucketWriteLifecycle` and `BucketDeleteLifecycle` (bucket write permission). Without a callback the request is still answered `501 NotImplemented` or reaches `DefaultRequestHandler`
- Lifecycle models serialized as Amazon S3 does: `LifecycleConfiguration` (`Rules`, `TransitionDefaultMinimumObjectSize`, `DefaultTransitionMinimumObjectSize`, `Validate()`), `LifecycleRule` (`ID`, legacy `Prefix`, `Filter`, `Status`, `Transitions`, `Expiration`, `NoncurrentVersionTransitions`, `NoncurrentVersionExpiration`, `AbortIncompleteMultipartUpload`), `LifecycleRuleFilter` (`Prefix`, `Tag`, `ObjectSizeGreaterThan`, `ObjectSizeLessThan`, `And`), `LifecycleRuleAndOperator`, `LifecycleExpiration` (`Date`, `Days`, `ExpiredObjectDeleteMarker`), `LifecycleTransition`, `NoncurrentVersionExpiration`, `NoncurrentVersionTransition`, `AbortIncompleteMultipartUpload` and `LifecycleRuleStatusEnum`. Dates are written as `2030-01-01T00:00:00.000Z`
- Before `Bucket.WriteLifecycle` runs, S3Server answers an empty body with `400 MissingRequestBodyError`, a body that is not a lifecycle configuration with `400 MalformedXML`, and applies `LifecycleConfiguration.Validate()` with Amazon S3's errors: `MalformedXML` for no rules, both or neither of `Prefix` and `Filter`, a filter with more than one condition outside `And`, more than one form of expiration, an empty `NoncurrentVersionExpiration` or `AbortIncompleteMultipartUpload`, or an unknown `Status`; `InvalidArgument` for an `ID` over 255 characters or used twice, `Days` below 1, or a `Date` that is not midnight UTC (`ArgumentName` `Date`); `InvalidRequest` for duplicate tag keys in `And`. The `x-amz-transition-default-minimum-object-size` header (`all_storage_classes_128K`, the default, or `varies_by_storage_class`) is passed in `TransitionDefaultMinimumObjectSize` and sent on the PUT and GET responses; another value is answered `400 InvalidRequest`
- `ErrorCode.ConditionalRequestConflict` (`409`), `ErrorCode.MalformedTrailerError` (`400`), `ErrorCode.AccessControlListNotSupported` (`400`) and `ErrorCode.NoSuchTagSet` (`404`, with `BucketName`), with Amazon S3's messages, appended to the enumeration so existing values keep their numbers
- Errors with any code, status and message, so a callback can send an Amazon S3 error S3Server does not list: `new Error(string code, int httpStatusCode, string message = null)`, `Error.CustomCode` (sent as `Code` in place of the `ErrorCode`), and a setter on `Error.HttpStatusCode` (100 to 599) that overrides the code's status. A code that names an `ErrorCode` member sets `Code` instead and keeps its default message. `Error.WireCode` is the code as sent; reading an error document with an unlisted code fills `CustomCode`. Telemetry records `CustomCode` as `error.type`
- `Error.Header`, `Error.MissingHeaderName`, `Error.AmzExpires` (`X-Amz-Expires`), `Error.Expires` and `Error.ServerTime`, written before `RequestId` when set
- `S3ServerSettings.RejectChunkedTransferEncoding` (default `false`): when true, a PutObject or UploadPart sent with plain HTTP `Transfer-Encoding: chunked` (not aws-chunked) is answered as Amazon S3 does, `501 NotImplemented` ("A header you provided implies functionality that is not implemented", `Header` `Transfer-Encoding`), before any callback runs. aws-chunked bodies inside HTTP chunking, and chunked bodies of other requests, are still accepted

Fixed

- `S3Request.DataAsBytes` and `DataAsString` return the decoded body: aws-chunked framing (`Content-Encoding: aws-chunked` or a `STREAMING-*` `x-amz-content-sha256`) is removed, with or without HTTP chunking around it, and `Trailers` is filled. PutBucketAcl, PutObjectAcl, PutBucketOwnershipControls, PutBucketLifecycleConfiguration and the other XML bodies S3Server reads are therefore accepted from SDKs that send them aws-chunked, where before they were answered `MalformedXML` or `MalformedACLError`. A malformed aws-chunked body is answered `400 IncompleteBody`
- A request with both query authentication (presigned `X-Amz-Algorithm`, `X-Amz-Credential` or `X-Amz-Signature`, or Signature Version 2 `Signature`) and an `Authorization` header is answered as Amazon S3 does: `400 InvalidArgument`, "Only one auth mechanism allowed; only the X-Amz-Algorithm query parameter, Signature query string parameter or the Authorization header should be specified", with `ArgumentName` `Authorization` and `ArgumentValue` the header
- A Signature Version 4 presigned URL whose credential scope does not name the `s3` service, does not end in `aws4_request`, has a malformed date, or has a date other than the date of `X-Amz-Date` is answered with Amazon S3's `400 AuthorizationQueryParametersError` and message, not `403`
- An expired presigned URL is answered `403 AccessDenied` with Amazon S3's message "Request has expired" for Signature Version 2 too, and both versions now carry `Expires` and `ServerTime` (and `X-Amz-Expires` for Version 4), as Amazon S3 sends them
- `NoSuchTagSetError` is sent as Amazon S3's `NoSuchTagSet` (with `BucketName`), which the AWS SDKs recognize; the enumeration member is kept for binary compatibility
- PutBucketOwnershipControls with an empty body is answered `400 MissingRequestBodyError`, not `MalformedXML`
- PutBucketAcl and PutObjectAcl follow Amazon S3: no body and no `x-amz-acl` or `x-amz-grant-*` header is `400 MissingSecurityHeader` (`MissingHeaderName` `x-amz-acl`); `x-amz-acl` together with a grant header is `400 InvalidRequest` ("Specifying both Canned ACLs and Header Grants is not allowed"); an ACL header together with a body is `400 UnexpectedContent`; a policy without `Owner` is `400 MalformedACLError`. A request whose ACL comes from headers reaches `WriteAcl` with a null policy, as before
- CreateBucket with an invalid or empty `x-amz-object-ownership` header is answered `400 InvalidArgument` ("Invalid x-amz-object-ownership header: X", `ArgumentName` `x-amz-object-ownership`) before `Bucket.Write` runs
- The default message of `NoSuchLifecycleConfiguration` is Amazon S3's, "The lifecycle configuration does not exist"

Changed

- `S3Request.DataAsBytes` and `DataAsString` decode aws-chunked bodies (see Fixed). An application that decoded the framing itself from these properties now receives the decoded body; `Data` and `ReadChunk` are unchanged
- `Error.Code` is no longer serialized directly: it is `[XmlIgnore]`, and `WireCode` carries the `Code` element. The XML is the same except that `NoSuchTagSetError` is sent as `NoSuchTagSet`. `Error.HttpStatusCode` is `[XmlIgnore]` and settable
- The empty-body, conflicting-header, and unknown-owner ACL cases above, and the empty ownership controls body, are answered with Amazon S3's codes rather than `MalformedXML` or `MalformedACLError`. An unknown `ObjectOwnership` value in the ownership controls body is still `MalformedXML`, which is what Amazon S3 answers
- `?lifecycle` requests are routed to the new callbacks; before, they were always `Unsupported`

Tests

- New suites `BucketLifecycle`, `ErrorCodes` and `AclAndOwnershipBodies`, and new cases in `SignatureV4` (mixed authentication, credential scope service, terminal, date and format, expired-URL elements), `SignatureV2` (expired message, mixed authentication) and `ChunkedRequestBodies` (chunked ACL and ownership bodies, `RejectChunkedTransferEncoding` for PutObject and UploadPart, aws-chunked still accepted). Compatibility scenarios for plain chunked uploads, mixed authentication, the presigned credential scope errors, `MissingSecurityHeader`, `UnexpectedContent` and `NoSuchLifecycleConfiguration`; the reference server sets `RejectChunkedTransferEncoding`
- The Test.Server sample implements the lifecycle callbacks

v8.2.1 (2026-12-12)

Fixes Signature Version 4 presigned URLs. No public API is removed or changed.

Fixed

- Signature Version 4 presigned URLs (query-string authentication: `X-Amz-Algorithm`, `X-Amz-Credential`, `X-Amz-Date`, `X-Amz-Expires`, `X-Amz-SignedHeaders`, `X-Amz-Signature`, as produced by `aws s3 presign`, boto3 `generate_presigned_url`, and the AWS SDKs' presigners) are verified. Before, S3Request read the access key, region, signed headers, and signature only from an `Authorization` header, so for a presigned URL `S3Request.AccessKey` was null and `SignatureVersion` was `Unknown`; `Service.GetSecretKey` therefore found no secret and every presigned URL was refused with `403 AccessDenied`. S3Request now sets `AccessKey`, `Region`, `SignedHeaders`, `Signature`, and `SignatureVersion` (`Version4`) from the URL-decoded query parameters when there is no `Authorization` header, and S3Server verifies the signature over `X-Amz-Date`, the canonical query without `X-Amz-Signature`, and `UNSIGNED-PAYLOAD` (or the `x-amz-content-sha256` header when the client sends one), as Amazon S3 does
- Presigned URL parameters are checked before the secret key is looked up, with Amazon S3's errors: a missing parameter, an `X-Amz-Algorithm` other than `AWS4-HMAC-SHA256`, a malformed `X-Amz-Credential` or `X-Amz-Date`, or an `X-Amz-Expires` that is not 1 to 604800 seconds is answered with `400 AuthorizationQueryParametersError`; an expired URL with `403 AccessDenied` ("Request has expired"), and one whose `X-Amz-Date` is more than 15 minutes ahead of the server's clock with `403 AccessDenied` ("Request is not valid yet")

Added

- `ErrorCode.AuthorizationQueryParametersError` (`400`), appended to the enumeration so existing values keep their numbers

Tests

- `SignatureV4` suite: presigned GET and PUT from the AWS SDK for .NET, a presigned GET built independently of the signature library with a key needing encoding (space, `+`, `~`, non-ASCII) and a `response-content-disposition` override, and rejections for a tampered signature, the wrong secret, another path, an unknown access key, an expired URL, a URL dated in the future, `X-Amz-Expires` over seven days, an unsupported algorithm, a missing `X-Amz-Date`, and a malformed credential; none reaches the object callback

v8.2.0 (2026-12-12)

Chunked request bodies, ListBuckets paging, part reads, ownership controls, subresource routing, Host-header virtual hosting, browser-based POST uploads, and two signature fixes. Every Amazon S3 behavior below was recorded from Amazon S3 (us-west-1). Additive minor release: no public API is removed; see "Changed" for behavior that differs from 8.1.5.

Fixed

- Request bodies sent with HTTP/1.1 `Transfer-Encoding: chunked` reach the application without their HTTP framing. `S3Request.Data` is now the entity body on every protocol, as documented: it returns the body, returns 0 after the terminal chunk (so the response is no longer held until the client gives up), and throws `IOException` if the connection ends or the framing breaks first. Previously `Data` was the raw connection stream for these requests, so an application that streamed it stored the framing (`d\r\nhello chunked\r\n0\r\n\r\n`) and never saw the end of the body
- `ReadChunk()` returns the innermost chunk layer: for an `aws-chunked` body sent inside HTTP chunking (the AWS SDK for JavaScript v3 sends a stream `Body` this way), it now returns the `aws-chunked` frames rather than HTTP chunks whose data was still `aws-chunked` framing. Single-layer bodies return the same chunks as before
- `S3Context.Dispose` no longer disposes the request body stream (`Http.Request.Data`). For a chunked request that stream is the connection, and the context is disposed before the error response of a failed callback is sent, so the client got no answer at all. The webserver owns the stream
- A chunked body without `x-amz-decoded-content-length` is now held to `OperationLimits.MaxPutObjectSize` while the application reads it (`400 EntityTooLarge`); before, its `Content-Length` of 0 always passed the check
- A chunked body that is truncated or malformed while the application reads it is answered with `400 IncompleteBody`, not `500 InternalError`
- S3Server no longer sets the webserver's `ChunkedTransfer` flag on Content-Length streaming-signature uploads, which made the webserver treat their body as never complete
- A request naming an Amazon S3 subresource S3Server does not route is no longer handled as the plain bucket or object operation. Before, `DELETE /bucket?cors` called `Bucket.Delete` (deleting the bucket), `GET /bucket?policy` called `Bucket.Read`, and `PUT /bucket/key?restore` called `Object.Write`. Such requests now get the new request type `Unsupported`, reach `DefaultRequestHandler` when one is set, and are otherwise answered with `501 NotImplemented`, or with Amazon S3's `405 MethodNotAllowed` (with `Method` and `ResourceType`) when Amazon S3 does not accept the method on the subresource (for example `DELETE /bucket?versioning`). Unknown querystring parameters are still ignored (`GET /bucket?foo` is a ListObjects), as on Amazon S3
- A bucket subresource named on an object request is the bucket request, with `Key` null, as on Amazon S3: `GET /bucket/key?versioning` reaches `Bucket.ReadVersioning`, and `DELETE /bucket/key?website` reaches `Bucket.DeleteWebsite` and leaves the object. Before, these read, overwrote, or deleted the object
- A GET naming an object subresource (`acl`, `tagging`, `legal-hold`, `retention`, `uploadId`) with a `Range` header now routes to that subresource instead of `Object.ReadRange`
- Virtual-hosted-style requests are recognized from the `Host` header. Before, the hostname passed to `Service.FindMatchingBaseDomain` came from the request URL, which the webserver builds from the address it is bound to, so a server bound to a specific address or name (not a wildcard) treated every request as path-style
- Signature Version 4 requests signed with `x-amz-content-sha256: STREAMING-UNSIGNED-PAYLOAD-TRAILER` (the AWS SDKs' default for uploads with a trailing checksum, such as the JavaScript SDK v3 with a stream body) are verified; before, S3Server hashed the body instead of using the literal and rejected them with `SignatureDoesNotMatch`
- Signature Version 2 (header and presigned URL) is verified over the URL-decoded values of the subresources in the canonical resource (for example `response-content-disposition` and `response-content-type`), as Amazon S3 and botocore sign them. Before, the values were verified still URL-encoded, so a presigned URL from botocore or the AWS CLI with a response override was rejected with `SignatureDoesNotMatch`, and one signed over the encoded values (which Amazon S3 rejects) was accepted
- A request to the bare base domain (the `Host` is the base domain itself, as `s3.amazonaws.com` is for Amazon S3) is path-style: `GET /` is ListBuckets and `PUT /bucket` is CreateBucket. Before, it was virtual-hosted-style with an empty or wrong bucket name. `S3Request.BaseDomain` is still set

Added

- `S3Request.TransferChunked`: the request used HTTP/1.1 `Transfer-Encoding: chunked`
- `S3Request.AwsChunked`: the body is `aws-chunked` (`Content-Encoding: aws-chunked`, or `x-amz-content-sha256` starting with `STREAMING-`)
- `S3Request.DecodedContentLength`: `x-amz-decoded-content-length`, parsed
- `S3Request.Trailers`: the trailing headers of an `aws-chunked` body (for example `x-amz-checksum-crc32`), filled once `ReadChunk()` returns the final chunk
- `S3Request.ReadChunk(CancellationToken)`
- `S3Request.Chunked` keeps its meaning (either layer) and now also turns on for `Content-Encoding: aws-chunked`
- ListBuckets paging and filtering: `S3Request.MaxBuckets` (`max-buckets`, 1 to 10000) and `S3Request.BucketRegion` (`bucket-region`); `S3Request.ContinuationToken` and `S3Request.Prefix` are now documented for ListBuckets too. An invalid `max-buckets` is answered with Amazon S3's `400 InvalidArgument` before the callback runs; an empty value is ignored, as on Amazon S3
- `ListAllMyBucketsResult.Prefix` and `ListAllMyBucketsResult.ContinuationToken`, serialized after `Buckets` in Amazon S3's order and omitted when null
- `Bucket.BucketRegion` and `Bucket.BucketArn`, serialized after `CreationDate` and omitted when null
- Part reads (GetObject and HeadObject with `partNumber`): `S3Request.RequestedPartNumber` (null when absent, unlike `PartNumber`, which defaults to 1); `S3Object.PartsCount`, `S3Object.ContentRangeStart`, and on `ObjectMetadata` `PartsCount`, `ContentRangeStart` and `TotalSize` (not serialized). When the callback sets the part's offset and the object's total size, the response is `206` with `Content-Range`, and `x-amz-mp-parts-count` is sent when `PartsCount` is set, as Amazon S3 does
- `ErrorCode.InvalidPartNumber` (`416`, "The requested partnumber is not satisfiable") with `Error.PartNumberRequested` (filled from the request when not set) and `Error.ActualPartCount`
- `partNumber` together with a `Range` header on GetObject or HeadObject is answered with Amazon S3's `400 InvalidRequest` ("Cannot specify both Range header and partNumber query parameter") before any callback runs
- Bucket ownership controls: `Bucket.ReadOwnershipControls`, `Bucket.WriteOwnershipControls` and `Bucket.DeleteOwnershipControls` callbacks, request types `BucketReadOwnershipControls`, `BucketWriteOwnershipControls` and `BucketDeleteOwnershipControls` (bucket ACP permissions), models `OwnershipControls`, `OwnershipControlsRule` and `ObjectOwnershipEnum`, and `ErrorCode.OwnershipControlsNotFoundError` (`404`, with `BucketName` filled from the request)
- `S3RequestType.Unsupported` and `S3Request.UnsupportedSubresource`; `Error.Method` and `Error.ResourceType` for `MethodNotAllowed`
- Browser-based POST uploads (Amazon S3 `PostObject`, as produced by boto3 `generate_presigned_post` and the JavaScript SDK's `createPresignedPost`): request type `ObjectPost` for `POST /bucket` (or `POST /` virtual-hosted) with a `multipart/form-data` body and no subresource, and the `Object.Post` callback returning `PostObjectResult` (`ETag`, `VersionId`, `Location`). S3Server reads the fields before the file part into `S3Request.PostFields` (names matched without regard to case; fields after the file are ignored), exposes the file part as the streamed `S3Request.PostFile` with `PostFileName` and `PostFileContentType`, sets `Key` with `${filename}` replaced, verifies the policy signature (SigV4, and SigV2 with `EnableSignatureV2`) when signatures are enabled, and decodes the policy into `S3Request.PostPolicy` (`PostPolicy`, `PostPolicyCondition`). `PostPolicy.Evaluate` checks expiration, conditions, and extra fields with Amazon S3's messages. The response follows `success_action_redirect` (303) or `success_action_status` (200, 201 with a `PostResponse` body, otherwise 204), as Amazon S3 does
- `OperationLimitsSettings.MaxPostFormFieldsSize` (default 20480, Amazon S3's limit) and `ErrorCode.MaxPostPreDataLengthExceeded` with `Error.MaxPostPreDataLengthBytes`, the code Amazon S3 sends (`MaxPostPreDataLengthExceededError` is kept)

Changed

- `POST /bucket` without a subresource is now `ObjectPost`: a `multipart/form-data` body without an `Object.Post` callback is answered `501 NotImplemented`, and any other body `412 PreconditionFailed` (Amazon S3's answer); it was `400 InvalidRequest`
- `S3Request.Hostname` is the `Host` header's hostname without its port (brackets removed from an IPv6 literal), falling back to the URL's host only when there is no `Host` header; it was the URL's host, usually the bind address

Tests

- New ServerApi suites: `ChunkedRequestBody`, `ListBucketsPaging`, `PartNumberRead`, `SubresourceRouting`, `VirtualHosting`, `PostObject` (including forms recorded from boto3 `generate_presigned_post` for SigV4 and SigV2), plus SigV2 response-override cases in the `SignatureV2` suite
- New Compatibility scenarios, recorded against Amazon S3 (us-west-1) on 2026-12-12 and passing against both Amazon S3 and S3Server: part reads, subresource routing and `405 MethodNotAllowed`, ListBuckets `max-buckets` and element order, `aws-chunked` inside `Transfer-Encoding: chunked` signed with `STREAMING-UNSIGNED-PAYLOAD-TRAILER`, and POST uploads (201, 204, 303, missing key, missing file, non-multipart body)
- Compatibility failure output redacts the access key ID and string to sign that Amazon S3 signature errors echo

v8.1.5

Updates Watson to 8.0.4. No S3Server API is removed or changed.

- Dependency update: Watson 8.0.2 to 8.0.4, which fixes these server problems:
  - With HTTP/2 enabled, a client canceling one request could drop its whole connection, failing every other request on it
  - With HTTP/3 enabled, `Start()` could leave HTTP/3 unresponsive until the server was restarted
  - Calling `Stop()` and then `Start()` could leave the server marked as not listening
  - `RequestAborted` and `RequestorDisconnected` could each be raised twice for one request

v8.1.4

Updates Watson to 8.0.2, which disposes response streams however a send ends. No S3Server API is removed or changed.

- Dependency update: Watson 7.2.2 to 8.0.2. It also brings `System.Text.Json` 10.0.16, which resolves [GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg) and [GHSA-mr7c-36pq-2g89](https://github.com/advisories/GHSA-mr7c-36pq-2g89)
- `S3Response.Send(long, Stream)` leaves the request body stream (`ctx.Http.Request.Data`) open, matching Watson: it belongs to the connection. Every other stream is still disposed
- Watson 8 is a major version. Check its [upgrade notes](https://github.com/dotnet/WatsonWebserver/blob/main/CHANGELOG.md#upgrading-to-800) if you use Watson directly. Within S3Server, `PreserveWebserverDefaultHeaders = true` now sends only the CORS headers by default, because Watson no longer has `Accept`, `Accept-Language`, `Accept-Charset`, `Cache-Control`, or `Host` defaults; add any you need to `Webserver.Headers.DefaultHeaders`
- Tests: streams sent from `PreRequestHandler`, and request body echo over a kept-alive connection

v8.1.3

Fixes a stream leak. No public API is removed or changed.

- Fix: S3Server now always disposes the `S3Object.Data` stream returned by `Object.Read` and `Object.ReadRange`, and any stream passed to `S3Response.Send(long, Stream)`. Previously the stream was disposed only after a complete, non-empty response, so it leaked, along with any lock or file handle released on its disposal, when:
  - the object or range was zero bytes long
  - the client disconnected, or reading the stream failed, partway through the response
  - S3Server rejected the range after the callback returned (`InvalidRange`, or a suffix range without `S3Object.TotalSize`)
- Tests: new `ResponseStreamDisposal` cases cover each of these outcomes

v8.1.2

NuGet packaging fixes. No code changes.

v8.1.1

Dependency refresh. No public API is removed or changed, and no response behavior changes.

Dependencies

- Watson 7.1.0 to 7.2.2
- `System.Diagnostics.DiagnosticSource` (`netstandard2.1` only) 8.0.1 to 10.0.12

Test tooling

- Touchstone (Core, Cli, XunitAdapter, NunitAdapter) 0.1.12 to 0.2.0
- AWSSDK.S3 4.0.102.1 to 4.0.104.1, RestWrapper 3.2.0 to 3.3.1
- Microsoft.NET.Test.Sdk 18.9.0 to 18.10.1, coverlet.collector 10.0.1 to 10.1.0
- NUnit 4.6.1 to 5.0.0, NUnit.Analyzers 4.14.0 to 4.15.0, NUnit3TestAdapter 6.2.0 to 6.3.0
- All suites pass unchanged on `net8.0` and `net10.0` under the console, xUnit, and NUnit runners

v8.1.0

Built-in observability. S3Server now emits metrics and traces so an operator can see, from dashboards and traces alone, which S3 operations are slow or failing and whether the time went to signature validation, the application's storage callback, XML serialization, or sending the response. No public API is removed or changed, and no exporter or SDK dependency is added.

Telemetry

- A `System.Diagnostics.Metrics.Meter` and a `System.Diagnostics.ActivitySource`, both named `S3Server`, emit OpenTelemetry-shaped instruments. A host subscribes to them (Radiant, the OpenTelemetry SDK, `dotnet-counters`); when nothing subscribes, S3Server creates no per-request telemetry state
- Metrics: `s3server.requests` and `s3server.request.duration` by operation and outcome, `s3server.requests.active`, `s3server.stage.duration` per pipeline stage, `s3server.callback.invocations` and `s3server.callback.duration` per callback, `s3server.signature.validations` and `s3server.signature.duration` by version and outcome, `s3server.errors` by error type and stage, `s3server.object.size`, `s3server.lifecycle.events`, and the `s3server.build.info`, `s3server.config.*`, and `s3server.listening` gauges. All attributes are bounded; bucket names, object keys, and request IDs never appear on metrics
- Spans: `S3 {operation}` per request (with `aws.request_id`, `aws.s3.bucket`, opt-in `aws.s3.key`, status code, handler, and error type), `stage:{stage}` children, and `callback {callback}` children. Spans nest under Watson's server span, join an inbound W3C `traceparent`, and set `Error` status with an exception event on 5xx failures. Application callbacks run with `Activity.Current` set to their callback span, so their own spans nest beneath it
- New `S3ServerSettings.Telemetry` (`S3ServerTelemetrySettings`): `Enable`, `EnableMetrics`, `EnableTraces`, `MeterName`, `ActivitySourceName`, `IncludeBucketNames` (default true), `IncludeObjectKeys` (default false)
- New `S3ServerTelemetryNames` holds every meter, source, instrument, span, attribute, and attribute-value name as a constant
- On .NET 9 and later, duration and size histograms advise explicit bucket boundaries; for `net8.0` and `netstandard2.1` hosts, TELEMETRY.md shows the equivalent view
- Instrumentation is best-effort and never changes a response

Documentation and assets

- New TELEMETRY.md: meter and source names, configuration, how to subscribe, the metrics and spans catalogs, histogram buckets, recommended PromQL alerts, and the dashboard map. It is included in the NuGet package
- New Grafana dashboard `assets/grafana/s3server.json` (overview, operations, pipeline stages, callbacks, signatures, errors, objects)

Dependencies

- `netstandard2.1` now references `System.Diagnostics.DiagnosticSource` 8.0.1 explicitly (it was already a transitive dependency through Watson). `net8.0` and `net10.0` use the inbox assembly

Tests

- New `Telemetry` suite (17 cases) using an in-memory `MeterListener` and `ActivityListener`: request, stage, callback, and size metrics; span hierarchy and attributes; callback `S3Exception` and unexpected-exception paths; missing objects; validation, malformed XML, default handler, unhandled, pre-request-handler, and post-request-handler paths; every signature outcome exercised by real clients; W3C trace propagation through Watson; active-request accounting under concurrency; lifecycle and config gauges; metric attribute bounds; the disabled and no-listener paths
- `S3TestServer` accepts an optional `configure` action applied to the settings before the server is constructed

v8.0.1

Two response-body fixes found by Less3's compatibility suite after it moved to 8.0.0. No public API is removed or changed.

Response bodies

- A `DeleteMarker` in a ListObjectVersions response now contains exactly `Key`, `VersionId`, `IsLatest`, `LastModified`, and `Owner`, as Amazon S3 sends. Previously it also carried an empty `ETag` marked `xsi:nil` and a `StorageClass`. This applies whether the result is built with `Entries`, `Versions`, or `DeleteMarkers`
- `VersionedEntity.ETag` and `VersionedEntity.Owner` are omitted when null instead of being written as `xsi:nil` elements. `VersionedEntity.ShouldSerializeStorageClass()` is now virtual, and `DeleteMarker` overrides it to return `false`
- Per-key `Error` entries in a DeleteObjects `DeleteResult` are now written as `Key`, `VersionId`, `Code`, `Message`, the order in Amazon S3's DeleteObjects documentation. A standalone error body still starts with `Code`. Request-level members of `Error` (`RequestId`, `Resource`, `HostId`, `BucketName`, and the other detail elements) are no longer written inside a `DeleteResult` entry, where Amazon S3 does not send them
- `DeleteResult.Errors` is unchanged as a `List<Error>`, and setting it to `null` now stores an empty list. It is serialized through the new `DeleteResult.XmlErrors` property (`DeleteErrorCollection` of `DeleteError`), which is a serialization surface only, like `ListVersionsResult.XmlEntries`

Tests

- Added serialization tests for the delete marker shape (through `Entries` and `DeleteMarkers`, with and without an owner), the unchanged `Version` shape, interleaved versions and delete markers, `DeleteResult` error element order, round-trips, and a standalone `Error`
- Added wire tests through S3Server for the ListObjectVersions delete marker shape and for DeleteObjects per-key errors, including parsing by the AWS SDK for .NET
- Not recorded against Amazon S3 in this release: the delete marker element order follows the order S3Server already wrote, and the DeleteResult error order follows the Amazon S3 documentation. No Compatibility scenario was added, because a delete marker needs a versioned bucket and the scenarios never change bucket settings

v8.0.0

S3Server's responses now match Amazon S3 in the details 7.4.0 left out. Every behavior below was recorded from Amazon S3 (us-west-1), and a new compatibility suite enforces it. This is a major version because several changes alter existing behavior; see "Breaking changes" and "Migrating from 7.x".

Request validation

- Querystring parameters are validated only by the operations that use them, as Amazon S3 does. 7.4.0 rejected an invalid `max-keys` or `partNumber` on any request; now, for example, `GET /bucket/key?max-keys=abc` returns the object. The operations and parameters are: `max-keys` (ListObjects, ListObjectsV2, ListObjectVersions), `max-uploads` (ListMultipartUploads), `max-parts` and `part-number-marker` (ListParts), `partNumber` (GetObject, HeadObject, UploadPart, UploadPartCopy), and `encoding-type` (the listing operations)
- Errors match Amazon S3 exactly, including its per-operation wording (for example `Argument maxKeys must be an integer between 0 and 2147483647` for ListObjects, but `max-keys cannot be negative` for ListObjectVersions), and carry `ArgumentName` and `ArgumentValue`
- `partNumber` must be an integer from 1 to 10000 (0 was previously accepted), and `encoding-type` must be `url`
- Copy-source errors use Amazon S3's messages (`Invalid copy source object key`, `Version id cannot be the empty string`, and the `x-amz-copy-source-range` form message) with `ArgumentName` and `ArgumentValue`
- Validation errors are now returned after the request context is created, so they carry `x-amz-request-id`, `RequestId`, and `HostId`, and `PostRequestHandler` runs for them. The error is exposed as `S3Request.ValidationError`. Errors written when a request cannot be parsed at all also carry generated request identifiers
- Added `S3Request.KeyMarker`, `VersionIdMarker`, `UploadIdMarker` (from `key-marker`, `version-id-marker`, `upload-id-marker`), `MaxUploads` (from `max-uploads`, default 1000), and `EncodingType` (from `encoding-type`, normalized to `url`)
- `S3Request.PartNumberMarker` now defaults to 0, Amazon S3's default, instead of 1

Ranges

- `HEAD` now honors `Range`: `206` with `Content-Range` and the length of the range, or `416`. Previously the header was ignored
- When `S3Object.TotalSize` is set, S3Server applies Amazon S3's range rules after `Object.ReadRange` returns: a range starting at or past the end of the object and a zero-length suffix return `416 InvalidRange`, and a suffix range on an empty object returns `200` with an empty body (7.4.0 returned 416)
- `Content-Range` now describes the bytes actually returned, so `bytes=0-100` on a 10-byte object is answered with `bytes 0-9/10` (previously `bytes 0-100/10`)
- `InvalidRange` errors carry `RangeRequested` and `ActualObjectSize`

Response bodies

- `encoding-type=url` is now applied: `Key`, `Prefix`, `Delimiter`, `Marker`, `NextMarker`, `StartAfter`, `KeyMarker`, and `NextKeyMarker` are URL-encoded with Amazon S3's rules (a space becomes `+`, and `/`, letters, digits, `-`, `_`, `.`, and `*` are kept) in ListObjects, ListObjectsV2, ListObjectVersions, and ListMultipartUploads responses, and `EncodingType` is set to `url`. The AWS CLI and boto3 always request this. A callback that sets `EncodingType` itself is assumed to have encoded its values and is left alone
- ListObjects v1 responses always include `Marker` (empty when not set) and never `KeyCount`, `ContinuationToken`, `StartAfter`, or `NextContinuationToken`. ListObjectsV2 responses never include `Marker` or `NextMarker`, and omit `Owner` from each object unless the request set `fetch-owner=true`
- DeleteObjects honors `<Quiet>true</Quiet>`: `Deleted` entries are omitted and only errors are returned
- `LastModified`, `Initiated`, `CreationDate`, and `RetainUntilDate` are written in UTC with exactly three fractional digits (`2026-01-02T03:04:05.000Z`) instead of up to seven
- `Error` adds `BucketName`, `UploadId`, `ArgumentName`, `ArgumentValue`, `Condition`, `RangeRequested`, and `ActualObjectSize`, each written only when set. S3Server fills `Key` for `NoSuchKey`, `BucketName` for `NoSuchBucket`, `UploadId` for `NoSuchUpload`, and `RangeRequested` for `InvalidRange` from the request when the callback did not
- The `InvalidRange`, `PreconditionFailed`, and `MalformedACLError` messages now use Amazon S3's wording
- A malformed ACL body returns `MalformedACLError` instead of `MalformedXML`
- Error responses to `HEAD` have no body
- `CopyObjectResult` and `CopyPartResult` add optional `ChecksumCRC32`, `ChecksumCRC32C`, `ChecksumCRC64NVME`, `ChecksumSHA1`, `ChecksumSHA256`, and `ChecksumType`
- `ListMultipartUploadsResult.MaxUploads` accepts 0, as Amazon S3 does
- A `null` result from `Bucket.Read`, `Bucket.ReadVersions`, or `Bucket.ReadMultipartUploads` returns `NoSuchBucket` instead of `InternalError`, and a `null` result from `Object.DeleteMultiple` returns an empty `DeleteResult`
- Serializing a model directly with `SerializationHelper.SerializeXml` outside a request keeps the model's own shape; the request-dependent behavior above applies only to responses S3Server sends

Response headers

- `Accept-Charset` and the CORS `Access-Control-*` headers are no longer sent by default. Amazon S3 sends no CORS headers for a bucket without a CORS configuration. Added `S3ServerSettings.EmitCorsHeaders` (default `false`), which sends the webserver's CORS headers on responses to requests that carry an `Origin` header, for browser-based clients. `PreserveWebserverDefaultHeaders = true` still restores every previous default header
- `Connection: close` is added only when the webserver's keep-alive is disabled (`WebserverSettings.IO.EnableKeepAlive`, which is off by default), so enabling keep-alive is no longer defeated

Tests

- Added a `Compatibility` suite (63 scenarios) that sends raw SigV4-signed requests to S3Server running `ReferenceS3Backend`, an in-memory backend, with signature validation enabled. It covers ranges, `HEAD` ranges, parameter validation, listing shapes and pagination, `encoding-type=url`, conditional requests, response headers, CopyObject, multipart uploads including UploadPartCopy, DeleteObjects, ACLs, and error bodies. Every expectation was recorded from Amazon S3, and all 63 scenarios pass against both Amazon S3 and S3Server
- Added `Test.Compatibility`, which runs the scenarios against Amazon S3 (`--target s3`, with credentials from `S3COMPAT_ACCESS_KEY` and `S3COMPAT_SECRET_KEY`), against S3Server (`--target local`), or hosts the reference server for external clients (`--serve`). Against Amazon S3 it only touches objects under a unique `s3server-compat-*` prefix
- Checked with the AWS CLI 2.33 (including multipart upload, ranged download, server-side multipart copy, and `s3 sync`), boto3 1.42, and the MinIO client against the reference server
- Added unit coverage for URL encoding, timestamp formatting, error detail elements, and copy result checksums, and updated tests whose expectations changed

Breaking changes

- `partNumber=0` is rejected
- Numeric parameters are no longer rejected on operations that do not use them
- ACL writes with a malformed body return `MalformedACLError`
- `S3Request.PartNumberMarker` defaults to 0
- Listing responses are URL-encoded when the request asks for `encoding-type=url`, and their elements now follow the ListObjects version
- Timestamps have millisecond precision
- CORS and `Accept-Charset` headers are not sent by default
- `HEAD` with `Range` returns `206` or `416`
- A suffix range on an empty object returns `200`
- `Content-Range` reflects the bytes returned

Migrating from 7.x

- If a `ReadParts` callback treats `PartNumberMarker` as inclusive, or relies on the old default of 1, review its comparison: Amazon S3 lists parts after the marker, starting from 0
- If a listing callback URL-encodes keys itself when `encoding-type=url` is requested, set `EncodingType = "url"` on the result so S3Server does not encode them again
- Browser-based clients need `EmitCorsHeaders = true`
- A `ReadRange` callback no longer needs to detect unsatisfiable ranges when it sets `TotalSize`

v7.4.0

Security, data integrity, and protocol accuracy fixes found while building Less3's S3 compatibility suite. The minor version is bumped because the release adds public API and changes some existing behavior. Every behavior change is listed under "Behavior changes" below, with its opt-out setting where one exists.

Security and data integrity

- Added `S3ServerSettings.AuthenticatedRequestHandler` (`Func<S3Context, Task<bool>>`, default `null`). It runs after signature validation and before routing, and has the same contract as `PreRequestHandler` (return `true` when the handler has sent the response). Forged, unsigned, and unknown-key requests never reach it; unsigned requests permitted by `Service.IsAnonymousRequestAllowed` do
- Added `S3ServerSettings.ValidateSignaturesBeforePreRequestHandler` (`bool`, default `false`). When `true`, signature validation runs before `PreRequestHandler`. The default keeps the existing order so consumers that populate `ctx.Metadata` in `PreRequestHandler` for `Service.GetSecretKey` keep working. The XML documentation now states that `PreRequestHandler` sees unauthenticated input under the default order and must not act on or disclose data
- Canned ACL writes (`PUT ?acl` with `x-amz-acl` or `x-amz-grant-*` headers and no body) now reach `Bucket.WriteAcl` and `Object.WriteAcl` with a `null` policy. Previously they failed with `500 InternalError`, which pushed consumers into answering them from `PreRequestHandler` without signature validation. A body that is present but not valid XML still returns `MalformedXML`
- Signature validation now fails closed with `AccessDenied` when `EnableSignatures` is `true` and `Service.GetSecretKey` has been set to `null` after `Start()`. Previously such requests were processed without signature validation
- CopyObject (`PUT` with `x-amz-copy-source`) is now `S3RequestType.ObjectCopy` and routes to the new `Object.Copy` callback, which returns the new `CopyObjectResult`. UploadPartCopy is now `S3RequestType.ObjectUploadPartCopy` and routes to the new `Object.UploadPartCopy` callback, which returns the new `CopyPartResult`. Both results are serialized as the response body with status 200. Previously both arrived at `Object.Write` or `Object.UploadPart` with an empty body, which stored a 0-byte object and could lose data (for example `aws s3 mv` deleted the source afterward)
- `S3Request` parses `x-amz-copy-source` into `CopySourceBucket`, `CopySourceKey`, and `CopySourceVersionId` (URL-decoded; a percent-encoded separator slash, as the AWS SDK for .NET sends, is accepted), `x-amz-copy-source-range` into `CopySourceRangeStart` and `CopySourceRangeEnd`, and the `x-amz-copy-source-if-*` headers into `CopySourceIfMatch`, `CopySourceIfNoneMatch`, `CopySourceIfModifiedSince`, and `CopySourceIfUnmodifiedSince`. A malformed copy source or copy range returns `400 InvalidArgument`
- Requests that fail while being parsed now receive an S3 XML error body instead of the webserver's HTML "It's me, not you" 500 page
- Negative or non-numeric `max-keys`, `max-parts`, `part-number-marker`, and `partNumber` values now return `400 InvalidArgument` with a message naming the parameter, as Amazon S3 does. The `S3Request` property setters keep their `ArgumentOutOfRangeException` contract for programmatic use
- Malformed `Range` headers (a unit other than `bytes`, multiple ranges, non-numeric bounds, both bounds empty, or `last < first`) are now ignored per RFC 9110 section 14.2 and the request routes to `Object.Read` with `200` and the full object, as Amazon S3 does. Previously they produced the HTML 500 page

Protocol accuracy

- Response bodies are now serialized in the Amazon S3 namespace (`http://s3.amazonaws.com/doc/2006-03-01/`), including nested elements. A top-level `Error` keeps no namespace and `BucketLoggingStatus` uses `http://doc.s3.amazonaws.com/2006-03-01`, both matching Amazon S3. Added `SerializationHelper.S3XmlNamespace` and `SerializationHelper.S3LoggingXmlNamespace`. `DeserializeXml` accepts bare, S3-namespaced, and other-namespaced XML, and now honors `xsi:nil` in namespaced XML
- `Deleted` (inside `DeleteResult`) no longer serializes `xsi:nil` elements or `<DeleteMarker>false</DeleteMarker>`. `VersionId` and `DeleteMarkerVersionId` are omitted when empty, `DeleteMarker` is omitted unless `true`, and `DeleteMarker` now defaults to `null` instead of `false`
- `ListBucketResult` adds `NextMarker` (ListObjects v1 resume point when a delimiter is used), `ContinuationToken`, and `StartAfter` (ListObjectsV2 echoes), each omitted when empty. `S3Request` adds `StartAfter` (from `start-after`) and `FetchOwner` (from `fetch-owner=true`)
- `ListVersionsResult` adds `Entries`, a single list of `ObjectVersion` and `DeleteMarker` items serialized in list order so versions and delete markers can be interleaved by key, newest first, as Amazon S3 returns them. When `Entries` is empty, `Versions` and `DeleteMarkers` serialize exactly as before. Deserialization fills all three lists. Serialization goes through a new `ListVersionsEntryCollection` surface property, `XmlEntries`
- Suffix ranges (`Range: bytes=-N`) now set the new `S3Request.RangeSuffixLength` (with `RangeStart` and `RangeEnd` null), route to `Object.ReadRange`, and return `206` with `Content-Range: bytes start-end/total` computed from `S3Object.TotalSize`, which is required for suffix ranges. A missing `TotalSize` fails the request with `InternalError`, and a zero-length suffix or a suffix of an empty object returns `416 InvalidRange`
- Added `ErrorCode.NotModified` (HTTP 304). `S3Response.Send(Error)` and `S3Response.Send(ErrorCode)` send it with headers only, with no body and no `Content-Type`, and preserve headers such as `ETag` and `Last-Modified` already added by the callback
- `S3Request` parses `If-Match` and `If-None-Match` (entity tags as sent, including `*` and weak `W/` tags) and `If-Modified-Since` and `If-Unmodified-Since` (IMF-fixdate, RFC 850, and asctime; unparseable dates are ignored per RFC 9110) into `IfMatch`, `IfNoneMatch`, `IfModifiedSince`, and `IfUnmodifiedSince`. Evaluation stays in the callback; the property documentation describes the RFC 9110 section 13.2.2 evaluation order
- Request-only headers `Host`, `Accept`, and `Accept-Language`, and the blanket `Cache-Control: no-cache`, are no longer added to every response from the webserver's default headers. `Cache-Control` set by a callback now appears once. The CORS `Access-Control-*` defaults and `Accept-Charset` are kept. Added `S3ServerSettings.PreserveWebserverDefaultHeaders` (`bool`, default `false`) to restore the previous headers

Clarity

- `S3Request.RetrieveQueryValue` is documented as returning URL-decoded values (it already did), and the README notes that `ctx.Http.Request.Query.Elements` holds raw, percent-encoded values
- `VersionedEntity.cs` was split so `ObjectVersion` and `DeleteMarker` each have their own file, and the commented-out `// Namespace = ...` lines were removed from the S3 models
- `S3Response.Send(Error)` now throws `ArgumentNullException` for a `null` error up front (it previously failed inside serialization)

Behavior changes

- CopyObject and UploadPartCopy requests no longer reach `Object.Write` or `Object.UploadPart`. Without `Object.Copy` or `Object.UploadPartCopy` they go to `DefaultRequestHandler` or return `NotImplemented`
- `Bucket.WriteAcl` and `Object.WriteAcl` can now receive a `null` policy. Callbacks that dereference the policy without a null check must add one
- Suffix ranges now reach `Object.ReadRange` instead of `Object.Read`, and `RangeEnd` no longer carries the suffix length. Set `RouteSuffixRangesToReadRange = false` to keep the previous routing
- Malformed `Range` headers now return `200` with the full object instead of an error
- Invalid numeric querystring values now return `400 InvalidArgument`; non-numeric values were previously ignored and negative values produced an HTML 500 page
- Every response body except a top-level `Error` now declares an XML namespace, and responses carry fewer headers. Standard S3 clients are unaffected, but anything that string-matches S3Server output may need updating. Set `PreserveWebserverDefaultHeaders = true` to restore the previous headers
- `Deleted.DeleteMarker` defaults to `null` instead of `false`

Tests

- Added `RequestParsingFixTests`, `ResponseFixTests`, `RequestPipelineTests`, and `ResponseSerializationFixTests` with positive and negative cases for every item above, wired through `S3ServerSuites` so `Test.Automated`, `Test.Xunit`, and `Test.Nunit` all run them
- Updated the adversarial HTTP tests for the new `InvalidArgument` and ignored-range behavior

v7.3.2

- Upgraded to Watson `7.1.0` and refreshed the remaining dependencies to their latest stable versions (AWSSDK.S3, RestWrapper, Microsoft.NET.Test.Sdk, NUnit, NUnit3TestAdapter, coverlet.collector, and related test packages)
- Fixed S3 Select request parsing: several value-type properties on the S3 Select models (`RequestProgress.Enabled`, `ScanRange.Start`/`End`, `CsvInputSerialization.AllowQuotedRecordDelimiter`/`FileHeaderInfo`, `CsvOutputSerialization.QuoteFields`, and `JsonInputSerialization.Type`) were annotated with `[XmlElement(IsNullable = true)]`, which is illegal on non-nullable value types and caused `DeserializeXml<SelectObjectContentRequest>` to throw for every `SelectObjectContent` request; the invalid annotations were removed
- Fixed `S3Object.DataString` setter, which copied `value.Length` (character count) instead of the UTF-8 byte length, corrupting multibyte string payloads
- Expanded automated test coverage toward full coverage with new positive and negative unit suites for the S3 data models and `SerializationHelper`, raising line coverage from ~86% to ~94% and branch coverage from ~63% to ~79%
- No public API surface changes

v7.3.1

- Range (`206 Partial Content`) responses now emit a real `Content-Range` total (`bytes start-end/total`) when the `Object.ReadRange` callback sets the new `S3Object.TotalSize` property to the full object size
- Previously the total was always `*` (unknown), which prevented ranged/multipart download clients such as the AWS CLI (`aws s3 cp` of large objects) from parsing the object size
- Backward compatible: when `TotalSize` is not set, the `Content-Range` total remains `*` exactly as before, so existing implementations are unaffected
- Added a range test asserting the `Content-Range` total reflects `TotalSize`

v7.3.0

- Added `Service.IsAnonymousRequestAllowed` for opt-in unsigned anonymous request authorization when `EnableSignatures` is true
- Unsigned requests remain rejected by default unless the host application explicitly allows the parsed request
- Requests that include an authorization header, V2 signed URL parameters, or recognized V4 presigned URL material continue through signature validation and do not fall back to anonymous access
- Added shared signature validation coverage for anonymous public-read/public-write-style requests, denied anonymous requests, invalid signed requests, and V4 presigned URL material
- Package version is now `7.3.0` because the release adds a public compatibility callback

v7.2.0

- Added opt-in legacy AWS Signature V2 validation through `S3ServerSettings.EnableSignatureV2`
- V2 `Authorization: AWS ...` header signatures now validate when `EnableSignatures` and `EnableSignatureV2` are both true
- V2 signed URLs with `AWSAccessKeyId`, `Expires`, and `Signature` now validate when V2 support is explicitly enabled
- Expired, tampered, unknown-access-key, and malformed V2 requests fail closed before operation callbacks execute
- Added canonical AWS Signature V2 fixture coverage, generator-backed V2 request coverage, and virtual-hosted-style request-style tests
- V2 signature comparison now uses fixed-time byte comparison
- xUnit and NUnit adapter execution is serialized to avoid socket-bound integration test port races
- Package version is now `7.2.0` because the release adds a public compatibility setting

v7.1.2

- Flattened shared Touchstone coverage so each named scenario is exposed as a first-class descriptor in the console, xUnit, and NUnit runners
- Added parser/routing tests that assert parsed bucket, key, request type, permissions, range, multipart, V2 header, and V2 signed URL state through real HTTP requests
- Added protocol compatibility coverage for S3 XML response shape, metadata headers, request identifiers, and 204 empty-body behavior
- Added adversarial HTTP coverage for malformed numeric query values, malformed ranges, duplicate query parameters, oversized decoded content length, and post-failure server health
- Added deterministic fuzz-style coverage for object keys, prefixes, and `max-keys` boundaries
- Added lifecycle and concurrency coverage for parallel service/object requests, idempotent disposal, and stopped-listener behavior
- Hardened query parsing for common S3 camel-case aliases such as `AWSAccessKeyId`, `Expires`, `Signature`, `uploadId`, `partNumber`, and `versionId`
- S3 XML error responses sent through `S3Response.Send(Error)` now include request identifiers when available
- Added `coverage.runsettings` for XPlat Code Coverage collection

v7.1.1

- Updated AWSSignatureGenerator to 1.1.0
- Migrated the shared automated tests to Touchstone descriptors
- Test.Automated now uses Touchstone.Cli
- Test.Xunit now uses Touchstone.XunitAdapter
- Added Test.Nunit using Touchstone.NunitAdapter
- Added stricter negative signature validation coverage
- Added missing restore request body coverage
- Added `archive/V2_SIGNATURES.md` with the implementation plan for V2 signatures and V2 signed URLs

v7.1.0

- Added `Object.Restore` callback for `POST /[bucket]/[key]?restore`
- Added `RestoreRequest`, `RestoreObjectResult`, `RestoreStatus`, `GlacierJobParameters`, and `RestoreTierEnum`
- `S3Object` and `ObjectMetadata` can now carry restore state, emitted as the `x-amz-restore` header on GET/HEAD
- Added `x-amz-restore-output-path` support on restore responses
- Added `ObjectAlreadyInActiveTierError` and `GlacierExpeditedRetrievalNotAvailable` error codes
- Added restore coverage to automated, xUnit, compliance, and signature validation tests

## Previous Versions

v7.0.x

- Watson 7.0.9 dependency update
- Updated to Watson 7.0 (Watson.Lite removed; Watson now handles all transport modes natively)
- Target frameworks updated to .NET 8.0 and .NET 10.0
- Updated to AWSSignatureGenerator 1.0.12 with streaming signature validation
- Updated to PrettyId 2.0.1
- AWS Signature V4 validation now supports streaming signatures
- Removed ```UseTcpServer``` setting (Watson 7.0 uses TCP natively)
- Added comprehensive test infrastructure (Test.Shared, Test.Xunit)
- Fix UriFormatException when server is bound to wildcard hostname (*, +, 0.0.0.0)
- Signature validation fail-closed, range 206, unwired ops return 501

v6.0.x

- Breaking changes with dependency updates
- Moved usings inside of namespaces to reduce collisions
- Moved from ```new byte[0]``` to ```Array.Empty<byte>()```
- Size limits for ```ObjectWrite``` (e.g. ```PutObject```), returns ```EntityTooLarge``` if exceeded
- Boolean for enabling or disabling signature validation
- Added bucket and object callbacks in support of multipart uploads
- Added object callback for S3 Select API

v5.3.x

- Dependency updates and bugfixes
- Removal of base domains as a property
- Added callback ```ServiceCallbacks.FindMatchingBaseDomain```
- Added test project ```Test.RequestStyle```

v5.2.x

- Minor breaking changes
- Dependency updates and bugfixes
- Strong naming
- Add HEAD service API (```Service.ServiceExists```)
- ```StorageClassEnum``` replaces the previous string value
- Remove unnecessary static methods
- Disable connection keepalive (via dependency updates)
- Bugfixes in test app
- Fix timestamp formats (impacting ```ObjectExists``` and ```ObjectRead```)
- No longer using GUID strings for request ID and trace ID
- ETag now encapsulated in quotes

v5.1.x

- Dependency updates and bugfixes
- Added ```BucketDeleteAcl``` API

v5.0.x

- Minor breaking change
- Rename ```S3RequestStyle``` values to ```PathStyle``` and ```VirtualHostedStyle```
- Remove Newtonsoft.Json dependency
- Changes to (hopefully) improve compatibility with S3 ListObjects APIs
- HEAD bucket and object APIs now return 404 with ```NoSuchBucket``` and ```NoSuchKey``` errors

v4.0.1

- Breaking changes, massive refactor
- Namespace change
- Request body now deserialized from XML and passed to callbacks
- Callbacks now expect either:
  - Appropriate response object, or
  - That your code will throw an ```S3Exception``` with the appropriate ```Error```
- Variable name consistency within objects
- S3Objects now have:
  - Additional constructors for ease of use
  - Input validation where appropriate (for instance, ```Retention.Mode```)
  - Valid values are present in the documentation
- Cleaned up XML annotations and moved to deserialization that ignores namespaces for better compatibility
- Inclusion of x-amz-request-id and x-amz-id-2 headers

v3.2.1

- Breaking change, removal of handling for validating S3 signatures (too error-prone)
- Internal refactor

v3.0.0

- Breaking change, now passing ```S3Context``` instead of discrete ```S3Request``` and ```S3Response``` objects to callbacks
- Breaking change, metadata now an ```object``` and moved to ```S3Context```

v2.2.0

- Breaking change to GetSecretKey (now passing the entire S3Request instead of just the access key)
- Dependency update

v2.1.3

- .NET 5 support

v2.1.1

- Breaking changes
- ```Start()``` and ```Stop()``` API; ```Start()``` API must be called to start the server
- ```PostRequestHandler``` callback
- ```IsListening``` property

v2.1.0

- Breaking changes
- Support for authenticating request signatures (not chunk signatures)
- Centralized logger support
- Minor refactor

v2.0.1.19

- New S3Request property ```ContinuationToken```

v2.0.1.18

- New S3Request property ```UserMetadata (Dictionary<object, object>)``` 

v2.0.1.17

- New S3Request property ```PermissionsRequired``` and new enum ```S3PermissionType```
- StringEnumConverter on all enums
- Dependency update

v2.0.1.16
 
- Added new properties to S3Request (IsServiceRequest, IsBucketRequest, IsObjectRequest)

v2.0.1.15

- Dependency update

v2.0.1.14
 
- Support for using IP addresses or hostnames in incoming requests
- Support for *either* having the bucket name in the hostname or in the URL (see ```S3Server.BaseDomain```)

- By default, S3Server expects bucket names to appear in the URL, i.e. ```http://hostname.com/bucket/key```
- If you wish to change this so S3Server expects bucket names to appear in the hostname, i.e. ```http://bucket.hostname.com/key```:
  - Set ```S3Server.BaseDomain``` to the base domain, i.e. ```.hostname.com```
  - The ```S3Server.BaseDomain``` must start with a ```.``` (period)
  - Any request where the base domain is NOT found in incoming hostname will be treated as if the bucket name is in the URL and not the hostname

v2.0.1.13

- Bugfixes

v2.0.1.12

- Bucket website callbacks and objects

v2.0.1.9

- Added callbacks and classes for bucket read logging and write logging

v2.0.1.8

- Moved population of RequestType into the S3Request constructor to fix issues with use of PreRequestHandler
- Added RangeStart and RangeEnd parameters to S3Request, automatically populated if Range header is set

v2.0.1.7

- Dependency update

v2.0.1.6

- Retention fix (nullable RetainUntil timestamp)

v2.0.1.5

- Added Retention object

v2.0.1.4

- Added LegalHold object
- Added more XML documentation

v2.0.1.3

- S3RequestStyle and S3RequestType enumerations

v2.0.0.0

- Breaking changes
- Async task-based callbacks
- Changes to callback signatures (response object is now also included) and to how responses are sent
- Stream support to better support large objects, memory efficiency, and throughput
- Better support for chunked transfer-encoding both on request as well as sending the response
- Added ```Prefix``` and ```MaxKeys``` to ```S3Request```
- Reliability and performance fixes
- Dependency updates

v1.5.x

- Added support for object keys that include '/'
- Added support for GET bucket location API and LocationConstraint object
- Automatically add ```X-Amz-Date```, ```Host```, and ```Server``` headers to S3Response if not supplied
- Stream support (more efficient memory use, support for large objects)
- Classes for commonly-used S3 server requests and responses
- Added VersionId to S3Request
 
v1.4.x

- Added Service callbacks including ListBuckets
- TimestampUtc in both S3Response/S3Request
- Owner, Error, and ErrorCode objects
- Now supports authorization v2 and v4 headers

v1.3.x

- Legal hold and retention callbacks

v1.2.x

- Default request handler (when no appropriate callback can be found) caused breaking change to constructor
- Pre-request handler (to allow you to implement your own APIs prior to attempting to match an S3 API)
- Additional constructors
- Various console debugging settings can be found in ```S3Server.ConsoleDebug.*``` 

v1.1.x

- Separate callbacks for each of the various operations (breaking change)

v1.0.x

- Initial release, one request handler method

