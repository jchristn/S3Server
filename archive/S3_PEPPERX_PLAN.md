# S3Server Plan for PepperX (after 8.1.5)

Status: implemented in S3Server `8.2.0` (2026-12-12; see CHANGELOG.md). PX-1 to PX-6, the L4 sweep, and the SigV2 `response-*` fix are done, and the Compatibility scenarios added for them pass against both Amazon S3 (us-west-1) and S3Server. Departures from this plan, all recorded against Amazon S3: a bucket subresource on an object request is routed as that bucket request (`GET /bucket/key?versioning` is GetBucketVersioning), not ignored; POST upload `Location` and redirect URLs form-encode the key (space as `+`); and SigV4 `STREAMING-UNSIGNED-PAYLOAD-TRAILER` requests are now verified. Known differences that remain are listed under Known Limitations in README.md. Baseline: S3Server `8.1.5` at commit `5fddb22`, Watson `8.0.4` (`~/Code/WatsonWebserver` at `c6952fe`). Line numbers refer to those commits.

PepperX is moving its S3 surface closer to Amazon S3 (`~/Code/PepperX/S3_IMPROVEMENTS_PLAN.md`). Its decision D8 says
library changes are made, tested, and released here first, and PepperX then bumps its package reference; PepperX does
not patch around the library. That plan names four library items, L1 to L4. L1 (always dispose `S3Object.Data`)
shipped in 8.1.3. This plan covers the rest, plus one defect PepperX's conformance baseline found that turns out to
belong here: request bodies sent with `Transfer-Encoding: chunked` reach the application with their HTTP framing
still in them (PX-1).

PepperX currently references S3Server **8.1.2** (`src/PepperX.Server/PepperX.Server.csproj:27`), so even L1 is not
in use there yet. That bump is PepperX's item S02.1, not part of this plan.

## Contents

- [Ground rules for the implementer](#ground-rules-for-the-implementer)
- [Summary](#summary)
- [PX-1. Chunked request bodies arrive with their HTTP framing](#px-1-chunked-request-bodies-arrive-with-their-http-framing)
- [PX-2. ListBuckets paging and prefix (L2)](#px-2-listbuckets-paging-and-prefix-l2)
- [PX-3. An explicit partNumber, and part-aware responses (L4.3)](#px-3-an-explicit-partnumber-and-part-aware-responses-l43)
- [PX-4. Ownership controls, and subresources that fall through to the wrong operation (L4.1)](#px-4-ownership-controls-and-subresources-that-fall-through-to-the-wrong-operation-l41)
- [PX-5. Virtual-hosted requests to the bare base domain (L4.4)](#px-5-virtual-hosted-requests-to-the-bare-base-domain-l44)
- [PX-6. Browser-based POST uploads (L3)](#px-6-browser-based-post-uploads-l3)
- [L4 verification sweep: findings](#l4-verification-sweep-findings)
- [Release steps for the maintainer](#release-steps-for-the-maintainer)
- [PepperX follow-up after release](#pepperx-follow-up-after-release)

## Ground rules for the implementer

The rules in `~/Code/Agents/requirements` apply, as they did for the BF items in `archive/`: `CODE_STYLE.md`,
Touchstone tests in `src/Test.Shared` registered in `S3ServerSuites.cs` and run through `Test.Automated`,
`Test.Xunit`, and `Test.Nunit`, a CHANGELOG entry under a new `Unreleased` heading, no em-dashes anywhere, and no
change to `<Version>` without the maintainer's decision (`VERSIONING.md`, rule 4).

Amazon S3 is the specification. Where this plan states a status code, error code, message, or element order that is
not already encoded in `Test.Shared/Compatibility/`, record it with `dotnet run --project src/Test.Compatibility --
--target s3` before relying on it, then add the scenario (`CLAUDE.md`, Amazon S3 Compatibility Testing). Every item
below says which of its details still need that check.

Every new public member gets XML documentation with defaults, nullability, and thread safety, as `CLAUDE.md`
requires. Each item is its own commit, preceded or accompanied by a test that fails on the unfixed code.

## Summary

| ID | Item | PepperX item | Kind | Size |
|---|---|---|---|---|
| PX-1 | De-chunk `Transfer-Encoding: chunked` bodies; tell the HTTP layer from the `aws-chunked` layer | S05 (S01 finding 2) | Data corruption fix, new members | M |
| PX-2 | `ListBuckets` `max-buckets`, `continuation-token`, `prefix`, `bucket-region` | L2, S04 | New members | S |
| PX-3 | `RequestedPartNumber`, `206` part responses, `InvalidPartNumber`, `partNumber` with `Range` | L4.3, S14 | New members, one validation | S |
| PX-4 | `?ownershipControls` callbacks; unknown subresources stop falling through to `DeleteBucket` and friends | L4.1, S16 | New members, routing fix | M |
| PX-5 | A request to the bare base domain is path-style | L4.4, S17 | Routing fix | XS |
| PX-6 | `POST /{bucket}` form uploads with a streamed file part | L3, S20 | New request type and callback | L |

Suggested order: PX-1 first, because it corrupts data today for any S3Server application that streams a body and
because PX-6 reads its form through the same body stream. PX-2, PX-3, PX-4, and PX-5 are independent of each other
and of PX-1 and can run in parallel worktrees. PX-6 last. All six fit one minor release (see
[Release steps](#release-steps-for-the-maintainer)).

---

## PX-1. Chunked request bodies arrive with their HTTP framing

### Conclusion

**The defect is in the library layer, and S3Server must change.** PepperX's code is wrong only in that it trusts
`S3Request.Data` to be the request body, which is what S3Server documents it to be. Watson behaves as designed but
offers no stream that de-chunks. Nothing an application can do through S3Server's public surface gives it a correct
streamed body for every client, because S3Server does not say which chunk layer a body has.

### Evidence

The S01 baseline in PepperX (`BaselineS05ChunkedTransferEncoding` in
`~/Code/PepperX/src/Test.Shared/Suites/S3BaselineCases.cs:276`) sends `PUT` with `Transfer-Encoding: chunked` and the
body `hello chunked`. The node never answers; once the client gives up, the stored object is
`d\r\nhello chunked\r\n0\r\n\r\n`. The AWS SDK for JavaScript v3 sends a stream `Body` this way, with an `aws-chunked`
body (CRC32 trailer) inside HTTP chunking, and an anonymous node stores `3\r\nabc\r\n0\r\nx-amz-checksum-crc32:...`.

Reading the code from the socket up:

1. **Watson.** For an HTTP/1.1 request with `Transfer-Encoding: chunked`, `HttpRequest.Data` is the connection
   stream itself, framing included (`WatsonWebserver/HttpRequest.cs:374-381`: only a non-chunked request gets a
   `ContentLengthStream`). De-chunking happens only in `ReadChunk()` (`:163`, through the public
   `Http1ChunkReader.ReadAsync`), `ReadBodyAsync()` (`:271`), and `DataAsBytes` (`:49`). That is Watson's long-standing
   contract, and Switchboard depends on it (it forwards chunked bodies with `ReadChunk`). HTTP/2 and HTTP/3 bodies are
   already de-framed (`Http2/Http2Request.cs:146`), so the problem is HTTP/1.1 only.
2. **S3Server.** `S3Request.Data` is Watson's `Data`, unchanged (`S3Request.cs:882`), documented as "Stream containing
   the request body" (`:651-655`). `S3Request.Chunked` starts as Watson's `ChunkedTransfer` (`:873`) and is then set
   to true for any `x-amz-content-sha256` containing `streaming`, which also forces
   `_HttpRequest.ChunkedTransfer = true` (`:1013-1019`). After that, `Chunked` means "HTTP chunked, or aws-chunked, or
   both", and `ReadChunk()` (`:858`) peels whichever layer is outermost.
3. **PepperX.** `RequestPayload` reads `ctx.Request.Data` and, for `STREAMING-*`, wraps it in `AwsChunkedStream`
   (`~/Code/PepperX/src/PepperX.Server/Api/S3/S3ProtocolHandler.cs:249-275`). With `Transfer-Encoding: chunked`, the
   read never sees end of stream while the client keeps the connection open, which is the hang; when the client
   closes, the framed bytes are stored. With the JavaScript SDK's double framing, `AwsChunkedStream` parses the HTTP
   chunk layer, which happens to look like `aws-chunked` without signatures.

The documented S3Server pattern is broken too. README "Chunked Transfer Encoding" (lines 798-830) tells applications
to loop on `ctx.Request.ReadChunk()` when `ctx.Request.Chunked` is true, and Less3 does exactly that
(`~/Code/Less3/src/Less3/Api/S3/ObjectHandler.cs:1107`). For a single layer it works. For the JavaScript SDK's double
framing, `ReadChunk()` returns HTTP chunks whose data is still `aws-chunked` framing, so Less3 would store framed bytes
as well.

The same defect reaches anything behind a proxy that forwards chunked: Switchboard relays a chunked upload as chunked
(`Switchboard.Core/Services/GatewayService.cs:3647-3651`), so PepperX behind Warden hits it too.

A side effect worth fixing in the same item: because S3Server sets `ChunkedTransfer` on Content-Length `aws-chunked`
requests, Watson treats their body as never complete (`HttpRequest.cs:284-291`) and closes the connection after the
response (`HttpResponse.cs:1256-1260`). Every streaming-signature upload loses keep-alive.

### Proposed change

`S3Request.Data` becomes the HTTP entity body on every protocol, as its documentation already says, and S3Server
reports the two chunk layers separately.

1. Record the HTTP layer before anything changes it: `private bool _TransferChunked = _HttpRequest.ChunkedTransfer` at
   the top of `ParseHttpContext`.
2. New public read-only members on `S3Request`:
   - `TransferChunked` (bool): the request used `Transfer-Encoding: chunked` (HTTP/1.1).
   - `AwsChunked` (bool): the body is `aws-chunked` (`Content-Encoding` contains `aws-chunked`, or
     `x-amz-content-sha256` starts with `STREAMING-`).
   - `DecodedContentLength` (long?): `x-amz-decoded-content-length` parsed, null when absent or invalid.
3. When `_TransferChunked`, `Data` is a new internal `HttpChunkedRequestStream` (one class, one file) that reads
   through `HttpRequestBase.ReadChunk(token)`. Reading through Watson's public API matters: Watson marks the body
   complete on the final chunk, so keep-alive keeps working. The stream is forward-only, returns 0 at the terminal
   chunk, throws `IOException` when the connection ends before it (never a silent end of payload), and counts bytes so
   PX-1.6 can enforce the size limit.
4. `ReadChunk()` returns the innermost layer the application has not been given decoded: the `aws-chunked` frames
   when `AwsChunked` (read from the de-chunked `Data` with `Http1ChunkReader.ReadAsync`, which already puts
   `chunk-signature=...` into `Chunk.Metadata`), otherwise the HTTP chunks. For a single layer this is what it returns
   today. Only the double-framed case changes, from wrong to right. After the final `aws-chunked` chunk, the reader
   consumes the trailer lines up to the empty line (Watson's reader stops after one line) and exposes them as
   `S3Request.Trailers` (a `NameValueCollection`, empty until the final chunk was read). PepperX needs the trailing
   checksum for its S05 and S10 items, and today nothing reads it.
5. `Chunked` keeps its current value for compatibility. Its documentation says it is true for either layer and
   points to `TransferChunked` and `AwsChunked`.
6. Size limit. `ObjectWrite` checks `MaxPutObjectSize` against `DecodedContentLength`, else `ContentLength`
   (`S3Server.cs:1155-1165`). A chunked body without `x-amz-decoded-content-length` has `ContentLength` 0 and is never
   checked. The de-chunking stream throws an `S3Exception` with `EntityTooLarge` once it has returned more than
   `MaxPutObjectSize` bytes on an `ObjectWrite`, so the application's write fails and the server answers `400
   EntityTooLarge`.
7. Stop setting `_HttpRequest.ChunkedTransfer = true` for streaming signatures (`S3Request.cs:1018`), so Content-Length
   `aws-chunked` uploads keep the connection alive. `DataAsBytes` already checks `ContentLength` before
   `ChunkedTransfer` (`HttpRequest.cs:48-49`), so buffered reads do not change. If the maintainer prefers to keep the
   mutation, drop this step and record why; it costs one TCP and TLS handshake per streamed upload.

S3Server still does not decode or verify `aws-chunked` itself. That stays the application's job (PepperX has its own
decoder and is adding chunk-signature verification), and the README says so.

### Considered and not proposed

- **Fix it in Watson by making `Data` de-chunked.** That would change a public contract Switchboard and other
  consumers rely on (they call `ReadChunk()` on the raw stream). A new Watson accessor, for example
  `HttpRequestBase.OpenBodyStream()`, would be a good addition later, and S3Server could switch to it then. It is not
  needed to fix this.
- **Let PepperX de-chunk.** PepperX can read `Transfer-Encoding` itself, but D8 rules out working around the library,
  and every other S3Server consumer would keep the bug.

### Compatibility

`S3Request.Data` changes meaning only for `Transfer-Encoding: chunked` requests, where today it is unusable as a body
(framed, and it does not end). Content-Length requests and HTTP/2 and HTTP/3 are unchanged. An application that calls
`ReadChunk()` on a single-layer body sees the same chunks. New members are additive. The keep-alive change (step 7)
is visible only as fewer connection closes. Minor release, recorded as `Fixed` plus `Added`.

### Tests

New `ChunkedRequestBodyTests.cs`, over raw sockets so the exact bytes are under control, on HTTP/1.1:

- `PUT` with `Transfer-Encoding: chunked` and a plain body: `Object.Write` reads `Data` to the end and gets exactly the
  body; the response arrives; a second request on the same connection succeeds (keep-alive).
- The same with a 3 MiB body in 1-byte, 7-byte, and 64 KiB chunks.
- Double framing, recorded from the AWS SDK for JavaScript v3 (`STREAMING-UNSIGNED-PAYLOAD-TRAILER`, CRC32 trailer,
  inside HTTP chunking): `TransferChunked` and `AwsChunked` are true, `ReadChunk()` returns the `aws-chunked` data,
  `Trailers` holds `x-amz-checksum-crc32` after the final chunk.
- Signed `aws-chunked` with Content-Length (the AWS CLI's shape): `ReadChunk()` returns the same chunks and
  `Chunk.Metadata` as in 8.1.5; the connection stays alive.
- The client closes before the terminal chunk: reading `Data` throws, it does not return 0.
- Malformed chunk size line: the read throws and the response is `400`, never a hang.
- No `x-amz-decoded-content-length` and a body over `MaxPutObjectSize`: `400 EntityTooLarge`, and the callback saw no
  more than the limit.
- `UploadPart` with each shape above, since it reads `Data` the same way.
- HTTP/2 (h2c) with the same bodies: unchanged results.

Also add a Compatibility scenario for a chunked `PutObject` and `GetObject` round trip through `ReferenceS3Backend`.

### Docs

README "Chunked Transfer Encoding" is rewritten around `Data` (stream it) and `ReadChunk()` (layers, trailers), with
the two flags explained. `CLAUDE.md`, section of the same name. CHANGELOG `Fixed` and `Added`.

### Acceptance criteria

An application that streams `S3Request.Data` stores the exact bytes the client meant, for Content-Length and chunked
bodies, plain and `aws-chunked`, over HTTP/1.1 and HTTP/2, and the response is never held until the client gives up.
PepperX's `BaselineS05ChunkedTransferEncoding` flips once PepperX adopts the release (its S05).

---

## PX-2. ListBuckets paging and prefix (L2)

### Problem

Since late 2024 Amazon S3's `ListBuckets` takes `max-buckets` (1 to 10,000), `continuation-token`, `prefix`, and
`bucket-region`, and answers with `ContinuationToken` and `Prefix` in `ListAllMyBucketsResult` and `BucketRegion` on
each `Bucket`. Current SDK paginators use them. S3Server parses `continuation-token` and `prefix` for every request
already (`S3Request.cs:891`, `:897`), so a callback can read them, but `max-buckets` and `bucket-region` are not
parsed, nothing validates them, and the response model has nowhere to put a token: `ListAllMyBucketsResult`
(`S3Objects/ListAllMyBucketsResult.cs`) has only `Owner` and `Buckets`, and `Bucket` (`S3Objects/Bucket.cs`) only
`Name` and `CreationDate`. PepperX's S01 baseline confirms the result: a client cannot page, and `prefix` is ignored.

### Proposed API and behavior

- `S3Request.MaxBuckets` (int?): null when absent. `S3Request.BucketRegion` (string): null when absent.
- Validation in `ValidateQueryParameters` for `S3RequestType.ListBuckets`: `max-buckets` that is not an integer from
  1 to 10,000 is `400 InvalidArgument` with `ArgumentName` `max-buckets`. Record the exact message from Amazon S3.
- `ListAllMyBucketsResult.ContinuationToken` and `.Prefix` (string, omitted when null).
- `Bucket.BucketRegion` (string, omitted when null). Consider `Bucket.BucketArn` (Amazon S3 added it in 2025) in
  the same change, omitted when null, since it costs nothing and avoids a second model change.
- Element order as Amazon S3 sends it. Record a paged response with `Test.Compatibility --target s3` and set
  `[XmlElement(Order = ...)]` from it; do not take the order from the documentation's alphabetical listing.

S3Server does not page by itself; the callback decides what one page holds and what the token is. A callback that
ignores the new members answers exactly as today.

### Compatibility

Additive. The XML is unchanged unless a callback sets the new members. Minor release.

### Tests

Parsing (`max-buckets` absent, 1, 10000, 0, 10001, `abc`, negative), the `InvalidArgument` body, serialization with
and without each new member (order and omission), and a Compatibility scenario. A `Test.Server` sample callback that
pages, exercised by AWSSDK.S3 `ListBuckets` with `MaxBuckets` over 2,500 buckets.

### Acceptance criteria

AWSSDK.S3 pages through 2,500 buckets against a callback that honors the new members, and a callback that ignores
them sees no change.

---

## PX-3. An explicit partNumber, and part-aware responses (L4.3)

### Problem

PepperX's S14 serves `GetObject?partNumber=N` and `HeadObject?partNumber=N`, as part-based downloaders (the AWS SDK
for Java v2 transfer manager, for one) expect. Three things stand in the way:

1. `S3Request.PartNumber` is an `int` that defaults to 1 (`S3Request.cs:95-106`, `:698`). A `GET` with no `partNumber`
   and a `GET ?partNumber=1` look the same to the callback. The raw query is still there, but every caller would
   have to repeat S3Server's three spellings (`partnumber`, `partNumber`, `PartNumber`, `:912`).
2. `ObjectRead` always answers `200` (`S3Server.cs:895`) and `ObjectExists` answers `206` only for a `Range` header
   (`:839-861`). A callback cannot produce Amazon S3's part response: `206 Partial Content`, `Content-Range`
   `bytes start-end/total`, and `x-amz-mp-parts-count`. It can add the parts-count header itself, but not the status
   or the range.
3. `ErrorCode` has no `InvalidPartNumber` (Amazon S3's `416` for a part number past the last part), and a request
   with both `partNumber` and `Range` is routed to `ReadRange` without complaint. Amazon S3 refuses it with
   `400 InvalidRequest`.

Validation of the value itself is already right: `ValidatePartNumber` (`S3Request.cs:1126-1133`) rejects anything
outside 1 to 10,000 on `ObjectRead`, `ObjectReadRange`, `ObjectExists`, `UploadPart`, and `UploadPartCopy`.

### Proposed API and behavior

- `S3Request.RequestedPartNumber` (int?): the parsed `partNumber`, null when the query has none. `PartNumber` keeps
  its type and default; its documentation points to the new member.
- `S3Object.PartsCount` and `ObjectMetadata.PartsCount` (int?): when set, sent as `x-amz-mp-parts-count`.
- `S3Object.ContentRangeStart` and `ObjectMetadata.ContentRangeStart` (long?), with the existing
  `S3Object.TotalSize` and a new `ObjectMetadata.TotalSize` (long?). When `RequestedPartNumber` is set and the callback
  sets both, S3Server answers `206` with `Content-Range: bytes {start}-{start+Size-1}/{TotalSize}` and
  `Content-Length: Size`. When the callback leaves them null, the response is as today, so a callback can serve a
  single-part object's `partNumber=1` either way once Amazon S3's answer for that case is recorded.
- `ErrorCode.InvalidPartNumber`, HTTP `416`, message "The requested partnumber is not satisfiable", appended at the
  end of the enum.
- `partNumber` together with a satisfiable `Range` on `GET` or `HEAD`: `400 InvalidRequest` before the callback.
  Record the message ("Cannot specify both Range header and partNumber query parameter" is what we expect) and
  whether Amazon S3 checks this before or after the conditional headers.

### Compatibility

Additive, plus one new refusal (`partNumber` with `Range`) of a request that Amazon S3 also refuses. An enum member
appended at the end changes no existing value. Minor release.

### Tests

Absent versus `partNumber=1` versus `partNumber=3` reach the callback as null, 1, and 3; a callback that sets
`ContentRangeStart`, `TotalSize`, and `PartsCount` produces `206`, the right `Content-Range`, `Content-Length`, and
`x-amz-mp-parts-count` on `GET` and on `HEAD`; one that leaves them null produces today's `200`; `InvalidPartNumber`
serializes with `416`; `partNumber` plus `Range` is `400` and the callback is not called. Compatibility scenarios for
a three-part object read part by part and for the `416` and `400` cases, recorded against Amazon S3.

### Acceptance criteria

A callback can answer every `partNumber` case PepperX's S14 lists with Amazon S3's status, headers, and errors.

---

## PX-4. Ownership controls, and subresources that fall through to the wrong operation (L4.1)

### Problem

PepperX's S16 answers `GetBucketOwnershipControls` with `BucketOwnerEnforced` and accepts the matching
`PutBucketOwnershipControls`. S3Server has no request type, callback, or model for `?ownershipControls`. Worse, the
router falls through to the plain bucket operation for any subresource it does not know (`S3Request.cs:1573`,
`:1612`, `:1675`):

| Request | Routed to today |
|---|---|
| `GET /{bucket}?ownershipControls` | `BucketRead` (ListObjects) |
| `PUT /{bucket}?ownershipControls` | `BucketWrite` (CreateBucket) |
| `DELETE /{bucket}?ownershipControls` | `BucketDelete` (**DeleteBucket**) |

The same holds for every other subresource S3Server does not route (`cors`, `policy`, `lifecycle`, `encryption`,
`publicAccessBlock`, `object-lock`, `notification`, `replication`, `accelerate`, `requestPayment`, `metrics`,
`analytics`, `inventory`, `intelligent-tiering`, `policyStatus`, and on objects `attributes` and `torrent`). A client
that calls `DeleteBucketCors` or `DeleteBucketPolicy` against an S3Server application deletes the bucket if it is
empty. PepperX is protected by its own allowlist (`PepperX.Core.S3.S3Operations` answers `501`), and Less3 and other
consumers are not.

### Proposed API and behavior

1. `S3RequestType.BucketReadOwnershipControls`, `BucketWriteOwnershipControls`, `BucketDeleteOwnershipControls`.
   Callbacks `Bucket.ReadOwnershipControls` (`Func<S3Context, Task<OwnershipControls>>`),
   `Bucket.WriteOwnershipControls` (`Func<S3Context, OwnershipControls, Task>`), `Bucket.DeleteOwnershipControls`
   (`Func<S3Context, Task>`), each invoked through `InvokeCallbackAsync`. Models `OwnershipControls` and
   `OwnershipControlsRule` with an `ObjectOwnershipEnum` (`BucketOwnerEnforced`, `BucketOwnerPreferred`,
   `ObjectWriter`). `ErrorCode.OwnershipControlsNotFoundError` (`404`). Status codes for the write and delete (`200`
   and `204` expected) recorded against Amazon S3.
2. A request whose query names an Amazon S3 subresource that S3Server does not route gets `501 NotImplemented`
   (a new `S3RequestType.Unsupported`, handled like a recognized type with no callback), never the plain operation.
   The list of names lives in one place (`Constants.UnroutedSubresources`) with a comment pointing to the Amazon S3
   API reference. `DefaultRequestHandler` still runs for it, so an application that wants to serve one of them can.

### Compatibility

Step 1 is additive. Step 2 changes behavior on purpose: a request that used to list, create, or delete a bucket by
accident now gets `501`. Nothing correct depended on that. Record it under `Changed` with the list of names. Minor
release.

### Tests

Routing for each subresource name on `GET`, `PUT`, `DELETE` (and `POST` where it applies); the ownership controls
round trip through the new callbacks; serialization recorded against Amazon S3; `DELETE /{bucket}?cors` on a test
server with `Bucket.Delete` set never calls it.

### Acceptance criteria

PepperX's S16.3 can be served through native callbacks, and no S3 subresource request reaches a callback for a
different operation.

---

## PX-5. Virtual-hosted requests to the bare base domain (L4.4)

### Problem

`FindMatchingBaseDomain` is a callback (`Callbacks/ServiceCallbacks.cs:28`), so it already supports any number of
base domains: the application returns whichever matches. Bucket and key parsing for a virtual-hosted request is right:
the bucket is the host minus the base domain, so a bucket name with dots works, and the key is the whole decoded path,
slashes and percent-encoding included (`S3Request.cs:1331-1368`).

One case is wrong. When the `Host` is the base domain itself (`s3.example.com`, the endpoint a path-style client
uses), `ReplaceLastOccurrence` leaves an empty bucket and the request is marked virtual-hosted, so
`GET /bucket/key` becomes a request for key `bucket/key` in bucket "" (it routes as `ListBuckets` or not at all).
Amazon S3 serves path-style on its bare endpoint, and PepperX's S17.1 requires path-style to keep working on every
host. An application can avoid it only by returning null for the bare domain from its callback, which nothing
documents.

A second problem, found while implementing PepperX S17 on S3Server 8.1.2: the request URL S3Server parses the host
from is built by Watson from the listener's bind address, not from the `Host` header. On a listener bound to
`127.0.0.1` or `*`, a request to `mybucket.s3.example.com` therefore reaches `FindMatchingBaseDomain` with the bind
host, never matches, and is served path-style, so virtual-hosted addressing cannot work at all without a workaround.
PepperX works around it in its pre-request handler (`S3ProtocolHandler.UseHostHeader`), which rewrites
`ctx.Request.Url.Full` from the `Host` header when that host matches a configured base domain. Confirm where the
bind address enters the URL (Watson or S3Server) before choosing the fix.

### Proposed behavior

When the host minus the base domain is empty, the request is path-style, with `BaseDomain` still set. Document in
the callback's XML documentation that it may return a base domain for a host equal to it.

Take the host for virtual-hosted matching from the `Host` header (falling back to the URL host only when the header
is absent), so an application needs no URL rewrite. If the bind address comes from Watson, fix it there instead and
take the Watson release in this one.

Separately, verify one decoding detail against Amazon S3 while here: `Key` is decoded with `WebUtility.UrlDecode`
(`:1361`, `:1367`), which turns `+` into a space. Record what Amazon S3 does for `GET /bucket/a+b` (path-style and
virtual-hosted) and change nothing unless it differs; if it does, that is its own item with its own CHANGELOG entry,
because it changes which object a key names.

### Compatibility

A routing fix for requests that cannot work today. Patch-level on its own; it rides in the minor release.

### Tests

`Test.RequestStyle` and `RequestStyleCompatibilityTests.cs`: a callback with two base domains; bucket names with
dots; keys with `/`, `%2F`, spaces, and Unicode; the bare base domain with path-style `GET`, `PUT`, and `ListBuckets`.

### Acceptance criteria

With base domains configured, path-style requests to the base domain and virtual-hosted requests to
`{bucket}.{base domain}` both reach the right bucket and key.

---

## PX-6. Browser-based POST uploads (L3)

### Problem

Amazon S3's `PostObject` lets a web page upload straight to a bucket with a form a server signed in advance
(`generate_presigned_post` in boto3, `createPresignedPost` in the JavaScript SDK). S3Server has no request type for
it: `POST /{bucket}` without `?delete` leaves `RequestType` `Unknown` (`S3Request.cs:1635-1661`), so the client gets
`400 InvalidRequest`, as PepperX's S01 baseline recorded. Signature validation would also refuse it, since a form
upload carries no `Authorization` header; its signature covers the policy document, not the request.

### Proposed API and behavior

1. **Routing.** `POST /{bucket}` (path-style) or `POST /` (virtual-hosted), no key, no `?delete`, `Content-Type`
   `multipart/form-data`: `S3RequestType.ObjectPost`. Any other bucket `POST` without a subresource answers
   `RequestIsNotMultiPartContent` (already in `ErrorCode`; record its status).
2. **Form parsing.** S3Server reads the parts before `file` into `S3Request.PostFields`, an ordered,
   case-insensitive `NameValueCollection` (`key`, `policy`, `x-amz-algorithm`, `x-amz-credential`, `x-amz-date`,
   `x-amz-signature`, `AWSAccessKeyId` and `signature` for SigV2, `acl`, `success_action_status`,
   `success_action_redirect`, `Content-Type`, `Content-Disposition`, `Cache-Control`, `Content-Encoding`, `Expires`,
   `tagging`, `x-amz-meta-*`, `x-amz-checksum-*`, and anything else, kept as sent). Field names are matched without
   regard to case, as Amazon S3 does. The bytes before the file part are bounded by a new
   `OperationLimits.MaxPostFormFieldsSize` (default 20 KiB; confirm Amazon S3's limit), past which the answer is
   `MaxPostPreDataLengthExceededError` (already in `ErrorCode`). The `file` part is exposed, without buffering, as
   `S3Request.PostFile` (`Stream`), with `PostFileName` and `PostFileContentType` from its part headers. Parts after
   `file` are ignored, as Amazon S3 does. No `file` part, or more than one, is `IncorrectNumberOfFilesInPostRequest`;
   no `key` field is `400 InvalidArgument` (record the message). `${filename}` in `key` is replaced with
   `PostFileName`, and `S3Request.Key` is set to the result. The parser reads `S3Request.Data`, so it depends on PX-1
   for clients that send the form chunked.
3. **Signature.** With `EnableSignatures`, S3Server verifies the policy signature itself, since it already owns
   `GetSecretKey`: SigV4 (`AWS4-HMAC-SHA256`, key from `x-amz-credential`'s date, region, and service, over the
   base64 policy) and, with `EnableSignatureV2`, SigV2 (HMAC-SHA1 over the base64 policy). A form with no signature
   fields goes to `IsAnonymousRequestAllowed` like any unsigned request. AWSSignatureGenerator may need a helper for
   signing a string with a derived key; if so, add it there first and bump the dependency.
4. **Policy.** S3Server decodes `policy` and exposes it as `S3Request.PostPolicy` (expiration and the raw
   conditions), refusing an undecodable one with `InvalidPolicyDocument`. Evaluating the conditions is the
   application's job, because only it knows the stored size and the final key rules. An optional helper,
   `PostPolicy.Evaluate(fields, bucket, fileLength)`, that returns the first failing condition is worth adding if it
   stays small; PepperX's S20.1 and Warden's S20.4 would both use it. Mark it optional in review.
5. **Callback and response.** `Object.Post` (`Func<S3Context, Task<PostObjectResult>>`; the result carries `ETag`,
   `Location`, and `VersionId`). S3Server answers per `success_action_redirect` (`303` to the URL with `bucket`, `key`,
   and `etag` added to its query) or `success_action_status`: `204` (the default and for any value not 200 or 201),
   `200`, or `201` with a `PostResponse` XML body (`Location`, `Bucket`, `Key`, `ETag`). `ETag` and
   `x-amz-version-id` go in the headers as for `PutObject`.

CORS preflight for a browser posting directly to a node is out of scope here. PepperX decides it in S20.3, and
`EmitCorsHeaders` already covers the response side.

### Compatibility

Additive. A form `POST` that answered `400 InvalidRequest` now answers `501 NotImplemented` when `Object.Post` is not
set, like any other recognized request without a callback. Minor release.

### Tests

A browser-shaped form built by hand; forms from boto3 `generate_presigned_post` and the JavaScript SDK's
`createPresignedPost` (recorded bytes, so the suite needs no Python or Node); field order and case; `${filename}`; a
file part of 100 MiB streamed with bounded memory; fields after `file` ignored; each error above; SigV4 and SigV2
signatures, valid, tampered, and expired (expiry is the application's check, so the test callback does it); the three
`success_action_status` values and the redirect. Compatibility scenarios for the success and error shapes, recorded
against Amazon S3 with a policy the test bucket accepts.

### Acceptance criteria

A form built by `generate_presigned_post` reaches `Object.Post` with every field, a verified signature, the decoded
policy, and a streaming file, and the client gets the response its `success_action_*` fields asked for.

---

## L4 verification sweep: findings

PepperX's L4 asks for a check of everything its S12, S14, S16, and S17 items rely on. This is what reading the code
established. "Present" means no library change is needed; the test reference says where it is already covered.

| Check | Finding | Where |
|---|---|---|
| L4.1 `Bucket.ReadAcl`, `Bucket.WriteAcl` | Present. Canned ACLs reach `WriteAcl` with a null policy | `Callbacks/BucketCallbacks.cs:48`, `:96`; routing `S3Request.cs:1557`, `:1602` |
| L4.1 `Object.ReadAcl`, `Object.WriteAcl` | Present | `Callbacks/ObjectCallbacks.cs:63`, `:142`; routing `S3Request.cs:1580`, `:1619` |
| L4.1 `Bucket.ReadVersioning` | Present | `Callbacks/BucketCallbacks.cs:78`; routing `S3Request.cs:1569` |
| L4.1 `Bucket.ReadVersions` with `prefix`, `delimiter`, `key-marker`, `version-id-marker`, `max-keys`, `encoding-type` | Present, all parsed and validated (`max-keys` and `encoding-type` with Amazon S3's messages) | `S3Request.cs:891-932`, `:1083-1086` |
| L4.1 `Bucket.ReadOwnershipControls` | **Missing**, and `?ownershipControls` falls through to ListObjects, CreateBucket, or DeleteBucket | PX-4 |
| L4.2 Headers set before throwing `NotModified` reach the `304` | Present. `Send(Error)` keeps `Headers` and sends no body or `Content-Type` | `S3Response.cs:280-293`, `:411-421`; tests `ResponseFixTests.cs:148-190` |
| L4.2 `PreconditionFailed` is `412` with the XML body | Present (HEAD answers without a body, as Amazon S3 does) | `S3Objects/Error.cs:167`; test `ResponseFixTests.cs:195-206` |
| L4.3 Absent `partNumber` distinguishable from `partNumber=1` | **Missing** | PX-3 |
| L4.3 (found) `206` part responses, `InvalidPartNumber`, `partNumber` with `Range` | **Missing** | PX-3 |
| L4.4 More than one base domain | Present (the callback picks) | `Callbacks/ServiceCallbacks.cs:28`; `S3Request.cs:1333` |
| L4.4 Bucket and key from a virtual-hosted request, keys with `/` and percent-encoding | Present | `S3Request.cs:1337-1368` |
| L4.4 (found) Path-style request to the bare base domain | **Wrong** | PX-5 |
| L4.4 (found) `+` in a key path decodes to a space | To be verified against Amazon S3 | PX-5 |
| (found) `Transfer-Encoding: chunked` bodies | **Wrong** | PX-1 |

Conditional request headers (`If-Match`, `If-None-Match`, `If-Modified-Since`, `If-Unmodified-Since` and the
copy-source forms) are parsed into `S3Request` already (`S3Request.cs:997-1004`), which PepperX's S12 and S13 need and
which needs no change.

## Release steps for the maintainer

The maintainer owns every step below; nothing in this plan changes `<Version>`, tags, pushes, or publishes.

- [ ] Decide the version. Every item is additive or a fix of behavior that cannot have worked, except PX-4 step 2,
      which turns accidental operations into `501` on purpose. Proposed: **8.2.0** (minor), with PX-4 step 2 called out
      under `Changed`. If the maintainer treats PX-4 step 2 as breaking, ship it behind a setting that defaults on, not
      a major version.
- [ ] `src/S3Server/S3Server.csproj`: `<Version>`, `PackageReleaseNotes`. Check the Watson and AWSSignatureGenerator
      references (PX-6 may need a new AWSSignatureGenerator release first).
- [ ] CHANGELOG: rename `Unreleased` to the version, in the existing style (one line on what changed for callers,
      then `Fix:`, `Added`, `Changed`, `Tests:` entries).
- [ ] README: chunked bodies (PX-1), the new members and callbacks (PX-2 to PX-6), the subresource rule (PX-4). Update
      `CLAUDE.md` "Recent Changes" and the chunked section. `TELEMETRY.md` only if a callback name is added to the
      bounded attribute list (the new callbacks report through `InvokeCallbackAsync` like the others).
- [ ] Run `Test.Automated` (HTTP and TCP modes), `Test.Xunit`, `Test.Nunit`; all pass with 0 warnings.
- [ ] Run `Test.Compatibility --target s3` for every new scenario and commit the recorded expectations; run the
      `Compatibility` suite locally against them.
- [ ] Less3 smoke test against the packed build (its compatibility suite, AWS CLI and MinIO client scripts), since
      PX-1 changes what `ReadChunk()` returns for double framing and PX-4 changes routing.
- [ ] `dotnet pack src/S3Server/S3Server.csproj -c Release` from a clean tree; inspect the package (assembly version,
      XML documentation for the new members) before pushing to NuGet.
- [ ] Tag and push, publish to NuGet, move this file to `archive/` with a status line, as was done for
      `BUGFIXES-8.0.1.md`.

## PepperX follow-up after release

PepperX bumps its reference from 8.1.2 to the release (its S02.1, which also brings L1), then: S05 reads
`S3Request.Data` and decodes `aws-chunked` only when `AwsChunked`, and uses `Trailers` and `DecodedContentLength`
(PX-1); S04 pages with `MaxBuckets` (PX-2); S14 uses `RequestedPartNumber` and the part response members (PX-3); S16.3
registers the ownership controls callbacks (PX-4); S17 relies on PX-5; S20 registers `Object.Post` (PX-6). The L1 to
L4 Logs in `S3_IMPROVEMENTS_PLAN.md` record the release and what this sweep found already present.
