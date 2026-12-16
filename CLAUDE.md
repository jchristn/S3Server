# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

S3Server is a .NET library that provides a server-side interface for emulating AWS S3 operations. It's a NuGet package that allows developers to build S3-compatible storage servers (see [Less3](https://github.com/jchristn/less3) for a full implementation).

The library parses incoming S3 HTTP requests and routes them to callback methods that developers must implement. It does NOT provide the storage logic itself - that's the responsibility of the consuming application.

## Build and Test Commands

### Build the solution
```bash
dotnet build src/S3Server.sln
```

### Build specific configuration
```bash
dotnet build src/S3Server.sln -c Release
dotnet build src/S3Server.sln -c Debug
```

### Build the main library project
```bash
dotnet build src/S3Server/S3Server.csproj
```

### Run test server (must run as administrator on Windows for wildcard listeners)
```bash
dotnet run --project src/Test.Server/Test.Server.csproj
```

### Run test client
```bash
dotnet run --project src/Test.Client/Test.Client.csproj
```

### Run automated tests (runs against both HTTP and TCP server modes)
```bash
dotnet run --project src/Test.Automated/Test.Automated.csproj
```

### Pack NuGet package
```bash
dotnet pack src/S3Server/S3Server.csproj -c Release
```

## Architecture

### Core Request Flow

1. **S3Server** (S3Server.cs:19) - Main entry point that wraps WatsonWebserver
   - Listens for HTTP requests via Watson webserver
   - Routes all requests to `RequestHandler` method (line 181)
   - Manages lifecycle (Start/Stop/Dispose)

2. **S3Context** (S3Context.cs:11) - Request context passed to all callbacks
   - Contains `S3Request`: Parsed S3 request details
   - Contains `S3Response`: Response object for sending data back
   - Contains `Http`: Underlying HTTP context from WatsonWebserver
   - Contains `Metadata`: User-defined metadata (populate in PreRequestHandler for GetSecretKey, or in AuthenticatedRequestHandler)

3. **S3Request** (S3Request.cs:16) - Parsed S3 request information
   - Determines `RequestType` (bucket vs object operation)
   - Determines `RequestStyle` (path-style vs virtual-hosted)
   - Extracts bucket name, object key, query parameters
   - Parses AWS signature information

4. **Callback System** - Three categories of callbacks:
   - `ServiceCallbacks` (ServiceCallbacks.cs:10): Service-level operations (list buckets, service exists)
   - `BucketCallbacks`: Bucket operations (create, delete, read, ACLs, tags, etc.)
   - `ObjectCallbacks`: Object operations (read, write, delete, multipart, ACLs, etc.)

### Request Handling Flow

```
HTTP Request → S3Server.RequestHandler()
  → S3Context created (wraps HTTP context)
  → S3Request parses request (determines type, style, bucket, key, copy source, ranges, conditionals)
      then validates operation-specific parameters into S3Request.ValidationError
  → ValidationError (if any) is returned as an S3 XML error with request identifiers
      (a failure to build the context at all is written directly to the Watson context)
  → ObjectPost only: the form fields before the file part are read (PostFields, Key, PostFile)
  → PreRequestHandler (optional - logging/metadata; sees UNAUTHENTICATED input by default)
  → Signature validation (if enabled; runs before PreRequestHandler when
      ValidateSignaturesBeforePreRequestHandler = true)
  → AuthenticatedRequestHandler (optional - only for requests that passed validation)
  → Switch on RequestType → Invoke appropriate callback
      (RequestType Unsupported, or no callback: DefaultRequestHandler, else 501 or 405)
  → Callback returns data or throws S3Exception
  → S3Response sends HTTP response
  → PostRequestHandler (optional - for logging/metrics)
```

### Request Types and URL Patterns

**Path-style URLs** (default): `http://host:port/bucket/key`
**Virtual-hosted URLs**: `http://bucket.basedomain/key` (requires `FindMatchingBaseDomain` callback)

The library automatically detects which style is being used based on the hostname and configured base domains.

## Key Implementation Details

### S3ServerSettings Configuration

Settings must be configured BEFORE starting the server:

- `Webserver`: WebserverSettings from Watson (hostname, port, SSL)
- `Logger`: Action<string> for logging
- `Logging`: Toggle logging for HTTP requests, S3 requests, signatures
- `EnableSignatures`: Enable AWS signature V4 validation
- `UseTcpServer`: Deprecated in v7.0. Watson now uses TCP natively. Retained for backward compatibility but has no effect.
- `OperationLimits`: Size limits (e.g., MaxPutObjectSize)
- `PreRequestHandler`: Called before routing (return true to terminate). Runs BEFORE signature validation by default, so it must not answer or disclose data
- `AuthenticatedRequestHandler`: Called after signature validation and before routing (return true to terminate)
- `ValidateSignaturesBeforePreRequestHandler`: Run signature validation before PreRequestHandler (default false)
- `RouteSuffixRangesToReadRange`: Route `bytes=-N` to Object.ReadRange (default true)
- `PreserveWebserverDefaultHeaders`: Send Watson's default response headers (CORS only as of Watson 8, plus any the application adds) on every response (default false)
- `EmitCorsHeaders`: Send Watson's CORS headers only on responses to requests with an Origin header (default false)
- `DefaultRequestHandler`: Called when no callback matches
- `PostRequestHandler`: Called after response sent
- `Telemetry`: `S3ServerTelemetrySettings` (Enable, EnableMetrics, EnableTraces, MeterName, ActivitySourceName, IncludeBucketNames, IncludeObjectKeys); read at construction

### Telemetry

- Meter and ActivitySource named `S3Server` (BCL only, no exporter dependency); Watson separately emits the HTTP layer as `Watson`
- Code lives in `src/S3Server/Telemetry/`: `S3ServerTelemetryNames` (every public name, a public contract), `S3ServerTelemetrySettings`, `S3ServerTelemetry` (per-server instruments), `RequestTelemetry` (per-request state in an AsyncLocal, null when nothing listens), `TelemetryStage` (stage/callback scope)
- Every callback invocation in `S3Server.RequestHandler` goes through `InvokeCallbackAsync(s3ctx, "Object.Read", () => Object.Read(s3ctx))`; new callbacks must do the same. Hooks use `InvokeHookAsync`; signature validation uses `ValidateSignatureInstrumentedAsync` and `MarkSignatureOutcome(...)` before each rejection
- `S3Response` sends and `SerializationHelper` XML (de)serialization record the `send`, `serialize`, `deserialize` stages through `RequestTelemetry.Current`
- Record failures with `catch (Exception e) when (TelemetryStage.Fail(stage, e)) { throw; }`; instrumentation must never throw or change a response
- Metric attributes must stay bounded (no bucket, key, request ID); the Telemetry test suite asserts this. Update TELEMETRY.md and `assets/grafana/s3server.json` when adding or renaming instruments

### Callback Patterns

Callbacks follow three patterns:

1. **Return typed result**: `Task<ListAllMyBucketsResult> ListBuckets(S3Context ctx)`
2. **Return void**: `Task BucketDelete(S3Context ctx)` - just return after completion
3. **Throw S3Exception**: `throw new S3Exception(new Error(ErrorCode.NoSuchBucket))`

The library automatically serializes return values to XML and sets appropriate status codes.

### Error Handling

Use `S3Exception` with `Error` objects for S3-compliant errors:
- `throw new S3Exception(new Error(ErrorCode.NoSuchBucket))`
- `throw new S3Exception(new Error(ErrorCode.AccessDenied))`
- See ErrorCode enum for all available error codes

### Multipart Upload Support

The library supports multipart upload operations through callbacks:
- `CreateMultipartUpload`: Initiate upload
- `UploadPart`: Upload individual parts
- `CompleteMultipartUpload`: Finalize upload
- `AbortMultipartUpload`: Cancel upload
- `ReadParts`: List parts of an upload

### Target Frameworks

The library targets multiple frameworks (S3Server.csproj:4):
- netstandard2.1
- net8.0
- net10.0

Use appropriate .NET SDK versions when building.

## Virtual Hosting Configuration

To support virtual-hosted style URLs (`bucket.domain.com/key`):

1. Listen on an address clients reach; the hostname always comes from the Host header (S3Request.Hostname, port removed), never the bind address
2. Wildcard listeners (`*` or `+`) need administrator rights on Windows
3. Implement `Service.FindMatchingBaseDomain` callback:
   - Input: hostname from HOST header, without the port
   - Output: matching base domain (null or KeyNotFoundException for path-style)
   - Example: input="mybucket.s3.local.gd" → output="s3.local.gd"
   - The bare base domain itself (input="s3.local.gd") is path-style, with BaseDomain still set
4. Configure DNS or hosts file to resolve bucket subdomains
5. Useful test domains: `*.local.gd` or `*.fbi.com` (resolve to localhost)

## Signature Validation

AWS Signature V4 validation can be enabled:

1. Set `Settings.EnableSignatures = true`
2. Implement `Service.GetSecretKey` callback that returns base64 secret key for access key
3. Library validates signature using AWSSignatureGenerator package. When x-amz-content-sha256 is present, the signature is computed over that literal value (`SignCanonicalRequest`), never over the body; a 64-hex value installs `PayloadHashStream` on `S3Request.Data` (`S3Request.VerifyPayloadHash`), which throws XAmzContentSHA256Mismatch at the end of the body. Other values outside Amazon S3's literal list are 400 InvalidArgument. Without the header, the body is buffered through `S3Request.DataAsBytes` (legacy)
4. V4 is always supported, including the `UNSIGNED-PAYLOAD`, `STREAMING-AWS4-HMAC-SHA256-PAYLOAD`, and `STREAMING-UNSIGNED-PAYLOAD-TRAILER` payload hashes; V2 requires `EnableSignatureV2`. V2 subresource values (`response-*` overrides) are signed decoded, so S3Server recomputes the V2 signature over a decoded canonical resource (AWSSignatureGenerator keeps them encoded)
5. POST upload policies are verified (SigV4 and V2) before PreRequestHandler-dependent steps, per the same ordering setting
6. Chunk signature validation is NOT yet supported

## Notable Dependencies

- **Watson** (8.0.x): HTTP server framework (HTTP/1.1, HTTP/2, HTTP/3)
- **AWSSignatureGenerator** (1.1.0): AWS signature validation
- **PrettyId** (2.0.1): Request ID generation
- **System.Diagnostics.DiagnosticSource** (10.0.12, netstandard2.1 only): Meter/ActivitySource

## Project Structure

```
src/
  S3Server/              - Main library code
    S3Server.cs          - Entry point class
    S3Context.cs         - Request context
    S3Request.cs         - Request parser
    S3Response.cs        - Response builder
    S3ServerSettings.cs  - Configuration
    Telemetry/           - Meter, ActivitySource, names, settings, per-request scope
    Callbacks/           - Callback interfaces
      ServiceCallbacks.cs
      BucketCallbacks.cs
      ObjectCallbacks.cs
    S3Objects/           - S3 data models (serialized to/from XML)
  Test.Server/           - Example server implementation
  Test.Client/           - Example S3 client
  Test.RequestStyle/     - Request style testing
  Test.SignatureValidation/ - Signature validation testing
  Test.Shared/           - Shared test framework and test logic
  Test.Automated/        - Console-based automated test runner
  Test.Compatibility/    - Amazon S3 compatibility runner (--target s3|local, --serve)
  Test.Xunit/            - xUnit test project for CI/CD
```

## Important Notes

- This library provides the HTTP interface and request parsing ONLY
- Storage logic (persisting buckets/objects) must be implemented in callbacks
- The library returns NotImplemented (501) if no callback is set for a recognized request type, and InvalidRequest (400) for unrecognized requests
- CopyObject and UploadPartCopy (PUT with `x-amz-copy-source`) route to `Object.Copy` / `Object.UploadPartCopy`, never to `Object.Write` / `Object.UploadPart`
- Unparseable Range headers are ignored (full object via Object.Read); suffix ranges set `RangeSuffixLength` and require `S3Object.TotalSize`
- `WriteAcl` callbacks receive a null policy for canned ACLs (empty body)
- All XML serialization/deserialization is handled automatically
- The library uses WatsonWebserver's HttpContextBase internally
- S3Request extracts bucket/key from either path-style or virtual-hosted URLs
- The main request handler (`S3Server.RequestHandler`) is a large switch statement routing requests; signature validation lives in `ValidateSignatureAsync`

## XML Handling

Request/response bodies use XML serialization via SerializationHelper:
- Incoming XML is deserialized to S3Objects (Tagging, AccessControlPolicy, etc.)
- Callbacks return S3Objects, which are serialized to XML automatically
- Invalid XML throws InvalidOperationException, caught and returns MalformedXML error
- All S3Objects models are in `S3Objects/` directory
- Responses are serialized in the S3 namespace (`http://s3.amazonaws.com/doc/2006-03-01/`); a root `Error` has no namespace and `BucketLoggingStatus` uses `http://doc.s3.amazonaws.com/2006-03-01`
- Deserialization tries bare XML, then the S3 namespace, then a namespace-agnostic reader
- `ListVersionsResult` serializes through `XmlEntries` (a `ListVersionsEntryCollection`), because XmlSerializer cannot map two members to the same `Version` element name
- A `DeleteMarker` omits `ETag`, `Size`, and `StorageClass` (virtual `ShouldSerializeStorageClass`), so it serializes as `Key`, `VersionId`, `IsLatest`, `LastModified`, `Owner`
- `DeleteResult.Errors` serializes through `XmlErrors` (a `DeleteErrorCollection` of `DeleteError`), which writes `Key`, `VersionId`, `Code`, `Message`; a standalone `Error` keeps `Code` first
- `XmlWriterExtended` rewrites timestamp elements to `yyyy-MM-ddTHH:mm:ss.fffZ` and, for listings requested with `encoding-type=url`, URL-encodes listing values with Amazon S3's rules
- `ResponseSerializationContext` (thread-static) tells models the ListObjects version, whether to omit Owner, and DeleteObjects quiet mode while S3Server serializes a response; outside a request, models serialize with their own shape

## Amazon S3 Compatibility Testing

- `Test.Shared/Compatibility/` holds wire-level scenarios whose expectations were recorded from Amazon S3, a SigV4 signer, and `ReferenceS3Backend` (in-memory storage attached to S3Server callbacks)
- The `Compatibility` suite runs the scenarios against S3Server in CI
- `dotnet run --project src/Test.Compatibility -- --target s3 --bucket <bucket>` re-checks them against Amazon S3, with credentials from `S3COMPAT_ACCESS_KEY` and `S3COMPAT_SECRET_KEY`; it only touches a unique `s3server-compat-*` prefix
- When changing protocol behavior, verify it against Amazon S3 first, then encode it as a scenario
- Bucket-configuration guard: scenarios that send a bucket-level write (`PUT`/`DELETE` on the bucket: CreateBucket, DeleteBucket, `?versioning`, `?acl`, `?ownershipControls`, `?lifecycle`, `?cors`, `?policy`, `?tagging`, `?encryption`, ...) live only in groups called from `CompatibilityScenarios.BucketConfiguration`
  - With `--target s3` they are reported `SKIPPED` (not passes) unless `--allow-bucket-config-writes` is given; even then they run only in a unique `s3server-compat-cfg-*` bucket the run creates and deletes (in a `finally`), never in `--bucket`; if the bucket cannot be created the group is `SKIPPED` with the error
  - Locally they always run, in a scratch bucket on the reference server (`ReferenceS3Backend` implements `Bucket.Delete`)
  - `CompatTarget` throws on a bucket-level `PUT`/`DELETE` (or a bucket `POST` other than `?delete` or a form upload) to a bucket it does not own (`OwnsBucket`), so a misplaced scenario fails locally; `SendServiceAsync` allows only `GET`/`HEAD`
  - Currently guarded: the two `Versioning` scenarios (PutBucketVersioning with no Status, and with Status Disabled); keep the README table in sync when adding one

## Size Limits

OperationLimitsSettings.MaxPutObjectSize controls maximum object size for PutObject. Exceeding this returns EntityTooLarge error (MaxSizeAllowed, and ProposedSize when the size is known). Multipart uploads are not subject to this limit on a per-part basis. Default 128 MiB. UnreadBodyDrainMaxBytes/UnreadBodyDrainTimeoutMs bound how much of an unread body is discarded before a response (so clients see early refusals instead of a TCP reset).

## Chunked Transfer Encoding

Two layers: HTTP `Transfer-Encoding: chunked` (`TransferChunked`, removed by `HttpChunkedRequestStream`, so `Data` is the entity body) and `aws-chunked` (`AwsChunked`, decoded by `AwsChunkReader` in `ReadChunk`, trailers into `Trailers`). `Chunked` is either. `ReadChunk()` returns the innermost layer's chunks until `IsFinal`. S3Context never disposes the request stream (Watson owns it); a body read to its end keeps the connection alive. Body failures surface through the internal `BodyError` (IncompleteBody, EntityTooLarge).

## Recent Changes in v8.6.0

- `PresignedQueryHeaders.Apply` runs before `S3Context` is constructed (S3ServerSettings.ApplyPresignedQueryHeaders, default true): x-amz-* query parameters of a V4 presigned URL become request headers; signature and payload-framing parameters never do; names in X-Amz-SignedHeaders are skipped
- `ParseAuthorizationHeader` throws S3Exception (deferred to ValidationError, 400); a V4 header missing a component sets the internal `AuthorizationError`, thrown only when EnableSignatures is true
- `V2BucketSignatureWithSlash`: V2 bucket signatures over `/bucket/` verify for a request to `/bucket`

## Recent Changes in v8.5.1

- `PayloadHashStream` completes (verifies) on the read that reaches the declared Content-Length, not only on a read returning 0

## Recent Changes in v8.5.0

- Signed payloads verified while streaming: `PayloadHashStream` wraps `S3Request.Data`; `DataAsBytes` (reads `Data` when verifying), `ReadChunk` (feeds `Observe`/`Complete` for HTTP chunks, reads `Data` in 64 KiB blocks for Content-Length bodies) check too. Failures go through `SetBodyError`; `InvokeCallbackAsync` rethrows `BodyError` after a callback returns (`ThrowIfBodyFailed`)
- ErrorCode.XAmzContentSHA256Mismatch (appended), Error.ClientComputedContentSHA256/S3ComputedContentSHA256
- Logging: `LogError` logs every answered error (500s with the exception); Watson `Events.ExceptionEncountered` is logged; error sends are wrapped in try/catch
- Unread body drain: `S3Response.SendToClient*` calls `S3Request.DrainUnreadBodyAsync` once (OperationLimits.UnreadBodyDrainMaxBytes 64 MiB / UnreadBodyDrainTimeoutMs 5000), HTTP/1.1 only; Content-Length bodies read from Watson's bounded stream, chunked bodies through Watson's `ReadChunk` only while Watson's internal `IsRequestBodyComplete` (read by reflection) is false; `SendRawError` drains too; an echo of the request body skips it
- Default error messages are Amazon S3's verified text (no trailing period on MalformedXML, NoSuchBucket, NotImplemented, and others); empty XML bodies are refused by `RequireXmlBody` (MissingRequestBodyError; CompleteMultipartUpload InvalidRequest)

## Recent Changes in v8.4.0

- Grantee implements IXmlSerializable: writes xmlns:xsi and xsi:type on each Grantee (Amazon S3's form); reads xsi:type under any prefix, infers Group/AmazonCustomerByEmail without one; Grant.GranteeInXsiNamespace accepts the AWS SDK's <xsi:Grantee>. Parsed grantees are Grantee instances (check GranteeType)
- Multipart checksums: ChecksumAlgorithmEnum.CRC64NVME; Part/CompleteMultipartUploadResult ChecksumCRC64NVME; ChecksumType on CompleteMultipartUploadResult, ListPartsResult, Upload; InitiateMultipartUploadResult.ChecksumAlgorithm/ChecksumType sent as headers; S3Request.ChecksumAlgorithm/ChecksumType from request headers
- WriteVersioning: S3Server.HasVersioningStatus; no Status is IllegalVersioningConfigurationException, unknown Status/MfaDelete stays MalformedXML (AWS-validated LocalStack snapshot)
- EntityTooLarge carries MaxSizeAllowed everywhere and ProposedSize when known; PostFileStream.CountRestAsync counts an over-policy file up to MaxPutObjectSize for ProposedSize; size messages and POST service/operator messages are Amazon S3's
- No chunk signature verifier exists; documented on AwsChunked, ReadChunk, DataAsBytes, README

## Recent Changes in v8.3.3

- S3Request.CheckTrailers (MalformedTrailerError when x-amz-trailer names trailers the body lacks or differs from); InvalidPart message; X-Amz-Expires=0 is expired; ValidateCredentialScope(post: true) answers InvalidArgument and skips the scope-date match; PostPolicy refuses object conditions without exactly one property; Evaluate takes PostFieldsResolved
- Packaging: `dotnet pack` here does not rebuild; build with `dotnet build -c Release` (GeneratePackageOnBuild) and check the package's DLL before pushing

## Recent Changes in v8.3.1

- POST uploads: ${filename} is the base name (PostFileBaseName) and is substituted in every field (PostFieldsResolved; PostFields stays as sent for policy checks); DispositionParameter does no backslash unescaping; PostPolicy object conditions yield one eq per property; unknown operators throw InvalidPolicyDocument in Parse; content-length-range enforced in PostFileStream (SetLengthRange, applied by the S3Request.PostPolicy setter); SigV4 POST scope/x-amz-date checked by S3Server.ValidateCredentialScope (shared with presigned URLs)

## Recent Changes in v8.3.0

- Lifecycle callbacks (Bucket.ReadLifecycle/WriteLifecycle/DeleteLifecycle, request types BucketReadLifecycle/BucketWriteLifecycle/BucketDeleteLifecycle) and LifecycleConfiguration models; S3Server.ReadLifecycleConfiguration validates (LifecycleConfiguration.Validate) before the callback
- ErrorCode members appended (ConditionalRequestConflict, MalformedTrailerError, AccessControlListNotSupported, NoSuchTagSet); Error.CustomCode, Error(string, int, string), settable HttpStatusCode; Error.Code is XmlIgnore and Error.WireCode is the serialized Code (NoSuchTagSetError goes out as NoSuchTagSet)
- S3Request.DataAsBytes/DataAsString decode aws-chunked (cached); ReadAccessControlPolicy applies MissingSecurityHeader/InvalidRequest/UnexpectedContent/MalformedACLError
- RefuseMixedAuthentication (400 InvalidArgument); presigned credential scope checks (service, terminal, date) give 400 AuthorizationQueryParametersError; expired errors carry Expires/ServerTime
- S3ServerSettings.RejectChunkedTransferEncoding (default false): plain TE chunked PutObject/UploadPart answered 501 NotImplemented with Header

## Recent Changes in v8.2.1

- SigV4 presigned URLs verified: S3Request.ParseV4QueryAuthentication sets AccessKey/Region/SignedHeaders/Signature from the query when there is no Authorization header; S3Server.ValidateV4PresignedParameters checks the parameters and expiry (400 AuthorizationQueryParametersError, 403 AccessDenied) before GetSecretKey; the signature uses X-Amz-Date, the query without X-Amz-Signature, and UNSIGNED-PAYLOAD

## Recent Changes in v8.2.0

- Chunked request bodies de-framed and aws-chunked decoded with trailers; S3Context no longer disposes the request stream
- ListBuckets paging (MaxBuckets, Prefix, BucketRegion, ContinuationToken); partNumber reads (RequestedPartNumber, PartsCount, ContentRangeStart, InvalidPartNumber)
- Ownership controls callbacks; S3Subresources tables route unknown-to-S3Server subresources to `Unsupported` (501/405) and bucket subresources on object requests to the bucket request
- Host-header virtual hosting; bare base domain is path-style
- Browser POST uploads (ObjectPost, Object.Post, PostPolicy, PostFormReader)
- SigV2 response-* presign fix; STREAMING-UNSIGNED-PAYLOAD-TRAILER accepted

## Recent Changes in v8.1.0

- Built-in metrics and traces (meter and source `S3Server`), `S3ServerSettings.Telemetry`, `S3ServerTelemetryNames`; TELEMETRY.md and `assets/grafana/s3server.json`; Telemetry test suite with an in-memory listener

## Recent Changes in v8.0.1

- Delete markers in ListObjectVersions carry no nil `ETag` and no `StorageClass`; null `ETag`/`Owner` on versions are omitted
- DeleteResult per-key errors are written as Key, VersionId, Code, Message via `DeleteResult.XmlErrors`

## Recent Changes in v8.0.0

- Operation-scoped parameter validation with Amazon S3's exact errors; new S3Request KeyMarker/VersionIdMarker/UploadIdMarker/MaxUploads/EncodingType/ValidationError; PartNumberMarker defaults to 0
- encoding-type=url applied to listings; ListObjects v1/v2 shapes; DeleteObjects Quiet; millisecond timestamps
- HEAD Range support; library-enforced 416 when TotalSize is known; Error detail elements; bodyless HEAD errors; MalformedACLError
- CORS/Accept-Charset headers off by default (EmitCorsHeaders); Connection: close follows keep-alive
- Compatibility suite and Test.Compatibility runner

## Recent Changes in v7.4.0

- AuthenticatedRequestHandler, ValidateSignaturesBeforePreRequestHandler, RouteSuffixRangesToReadRange, PreserveWebserverDefaultHeaders settings
- Object.Copy / Object.UploadPartCopy callbacks with CopyObjectResult / CopyPartResult
- ErrorCode.NotModified (304, headers only); conditional request headers parsed into S3Request
- S3 XML namespace on responses; DeleteResult without nil values; ListBucketResult NextMarker/StartAfter/ContinuationToken; ListVersionsResult.Entries
- See CHANGELOG.md for the full list and behavior changes

## Recent Changes in v6.0.x

- Moved usings inside namespaces to reduce collisions
- Moved from `new byte[0]` to `Array.Empty<byte>()`
- Added size limits for ObjectWrite operations (MaxPutObjectSize)
- Boolean control for enabling/disabling signature validation
- Multipart upload support (CreateMultipartUpload, UploadPart, CompleteMultipartUpload, AbortMultipartUpload, ReadParts)
- S3 Select API support (SelectContent)
- BucketReadMultipartUploads callback
- ObjectDeleteAcl callback

## Coding Standards and Style Rules

**THESE RULES MUST BE FOLLOWED STRICTLY FOR ALL CODE IN THIS REPOSITORY.**

### File Structure and Organization

**Namespace and Using Statements:**
- Namespace declaration must always be at the top of the file
- Using statements must be contained INSIDE the namespace block
- Microsoft and standard system library usings come first, in alphabetical order
- Other using statements follow, in alphabetical order

**Example:**
```csharp
namespace S3ServerLibrary
{
    using System;
    using System.Collections.Generic;
    using System.Threading.Tasks;
    using PrettyId;
    using WatsonWebserver.Core;

    public class MyClass { }
}
```

**File Organization:**
- Limit each file to containing exactly ONE class or exactly ONE enum
- Do NOT nest multiple classes or multiple enums in a single file
- Regions for Public-Members, Private-Members, Constructors-and-Factories, Public-Methods, and Private-Methods are NOT required for small files under 500 lines

### Documentation Requirements

**XML Documentation:**
- All public members, constructors, and public methods MUST have XML code documentation
- NO code documentation should be applied to private members or private methods
- Document default values, minimum values, and maximum values where appropriate
- Specify what different values mean or what effect they may have
- Document which exceptions public methods can throw using `/// <exception>` tags
- Document nullability expectations in XML comments
- Document thread safety guarantees in XML comments

### Naming Conventions

**Private Members:**
- Private class member variable names MUST start with an underscore and then be Pascal cased
- Correct: `_FooBar`
- Incorrect: `_fooBar`

**Variable Declarations:**
- Do NOT use `var` when defining a variable
- Always use the actual type name

**Example:**
```csharp
// Correct
string myValue = "test";
List<string> items = new List<string>();

// Incorrect
var myValue = "test";
var items = new List<string>();
```

### Property Implementation

**Public Members:**
- All public members should have explicit getters and setters
- Use backing private variables when value requires range or null validation

**Example:**
```csharp
private int _MaxConnections = 100;

/// <summary>
/// Maximum number of connections.
/// Default is 100, minimum is 1, maximum is 10000.
/// </summary>
public int MaxConnections
{
    get { return _MaxConnections; }
    set
    {
        if (value < 1) throw new ArgumentOutOfRangeException(nameof(MaxConnections));
        _MaxConnections = value;
    }
}
```

### Async and Threading

**Async Method Requirements:**
- Every async method should accept a CancellationToken as an input parameter, unless the class has a CancellationToken or CancellationTokenSource as a class member
- Async calls should use `.ConfigureAwait(false)` where appropriate
- Async calls should check whether cancellation has been requested at appropriate places
- When implementing a method that returns an IEnumerable, also create an async variant of that same method that includes a CancellationToken

**Thread Safety:**
- Use Interlocked operations for simple atomic operations
- Prefer ReaderWriterLockSlim over lock for read-heavy scenarios
- Document thread safety guarantees in XML comments

### Exception Handling

**Exception Best Practices:**
- Use specific exception types rather than generic Exception
- Always include meaningful error messages with context
- Consider using custom exception types for domain-specific errors
- Document which exceptions public methods can throw using `/// <exception>` tags
- Use exception filters when appropriate: `catch (SqlException ex) when (ex.Number == 2601)`
- Proactively identify and eliminate any situations in code where null might cause exceptions to be thrown

### Resource Management

**IDisposable Pattern:**
- Implement IDisposable/IAsyncDisposable when holding unmanaged resources or disposable objects
- Use 'using' statements or 'using' declarations for IDisposable objects
- Follow the full Dispose pattern with `protected virtual void Dispose(bool disposing)`
- Always call `base.Dispose()` in derived classes

### Null Handling

**Nullable Reference Types:**
- Use nullable reference types (enable `<Nullable>enable</Nullable>` in project files)
- Validate input parameters with guard clauses at method start
- Use `ArgumentNullException.ThrowIfNull()` for .NET 6+ or manual null checks
- Consider using the Result pattern or Option/Maybe types for methods that can fail
- Document nullability in XML comments

### LINQ and Collections

**LINQ Best Practices:**
- Prefer LINQ methods over manual loops when readability is not compromised
- Use `.Any()` instead of `.Count() > 0` for existence checks
- Be aware of multiple enumeration issues - consider `.ToList()` when needed
- Use `.FirstOrDefault()` with null checks rather than `.First()` when element might not exist

### Design Principles

**Configuration Over Constants:**
- Avoid using constant values for things that a developer may later want to configure or otherwise change
- Instead use a public member with a backing private member set to a reasonable default
- Document the default value in XML comments

**Tuples:**
- Do NOT use tuples unless absolutely, absolutely necessary
- Prefer creating a proper class or struct to represent multiple return values

**Library Code:**
- Ensure NO Console.WriteLine statements are added to library code
- Use the Logger callback pattern for diagnostic output

**Punctuation:**
- Never use em-dashes anywhere (code comments, XML documentation, Markdown, or other text); use a period, comma, colon, parentheses, or two sentences instead

### Code Assumptions

**Opaque Classes:**
- Do not make any assumptions about what class members or class methods exist on a class that is opaque to you
- When in doubt, ask for the implementation of an opaque class

**SQL Statements:**
- If code uses manually prepared strings for SQL statements, assume there is a good reason
- Do not automatically suggest converting to ORMs or query builders

### Code Quality

**Compilation:**
- When possible, compile the code and ensure it is free of errors and warnings
- Test changes to verify they work correctly

**README Accuracy:**
- If a README exists, analyze it and ensure it is accurate
- Update documentation when making changes that affect usage

### Example: Complete Class Following All Rules

```csharp
namespace S3ServerLibrary
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Manages S3 object operations.
    /// </summary>
    public class ObjectManager : IDisposable
    {
        #region Public-Members

        private int _MaxRetries = 3;

        /// <summary>
        /// Maximum number of retry attempts.
        /// Default is 3, minimum is 0, maximum is 10.
        /// Higher values increase reliability but may impact performance.
        /// </summary>
        public int MaxRetries
        {
            get { return _MaxRetries; }
            set
            {
                if (value < 0) throw new ArgumentOutOfRangeException(nameof(MaxRetries), "MaxRetries must be non-negative.");
                if (value > 10) throw new ArgumentOutOfRangeException(nameof(MaxRetries), "MaxRetries cannot exceed 10.");
                _MaxRetries = value;
            }
        }

        #endregion

        #region Private-Members

        private bool _Disposed = false;
        private CancellationTokenSource _TokenSource = null;

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public ObjectManager()
        {
            _TokenSource = new CancellationTokenSource();
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Process an object asynchronously.
        /// Thread-safe method that can be called concurrently.
        /// </summary>
        /// <param name="objectKey">Object key to process. Cannot be null or empty.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        /// <exception cref="ArgumentNullException">Thrown if objectKey is null.</exception>
        /// <exception cref="ArgumentException">Thrown if objectKey is empty.</exception>
        /// <exception cref="OperationCanceledException">Thrown if operation is cancelled.</exception>
        public async Task ProcessObjectAsync(string objectKey, CancellationToken token = default)
        {
            if (String.IsNullOrEmpty(objectKey)) throw new ArgumentNullException(nameof(objectKey));

            token.ThrowIfCancellationRequested();

            // Implementation here
            await Task.Delay(100, token).ConfigureAwait(false);
        }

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
                if (_TokenSource != null)
                {
                    _TokenSource.Cancel();
                    _TokenSource.Dispose();
                }
            }

            _Disposed = true;
        }

        #endregion
    }
}
```
