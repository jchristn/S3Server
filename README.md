![alt tag](https://github.com/jchristn/s3server/blob/main/assets/logo.ico)

# S3Server

**S3Server** is a lightweight, high-performance .NET library that provides a server-side interface for building Amazon S3-compatible storage services. It parses incoming S3 HTTP requests and routes them to your callback implementations, allowing you to focus on storage logic rather than protocol details.

[![NuGet Version](https://img.shields.io/nuget/v/S3Server.svg?style=flat)](https://www.nuget.org/packages/S3Server/) [![NuGet](https://img.shields.io/nuget/dt/S3Server.svg)](https://www.nuget.org/packages/S3Server)

## What is S3Server?

S3Server is a **protocol adapter** that handles the complexity of the Amazon S3 REST API, allowing you to build S3-compatible storage servers without dealing with HTTP parsing, XML serialization, signature validation, or AWS-specific request routing.

**What S3Server does:**
- Parses incoming S3 HTTP requests
- Determines request type (service, bucket, or object operations)
- Validates AWS Signature V4 and optional legacy Signature V2
- Supports opt-in anonymous public access decisions
- Deserializes XML request bodies
- Routes requests to your callback methods
- Serializes response objects to XML
- Emits archive restore headers from object restore state
- Handles error responses with proper S3 error codes

**What S3Server does NOT do:**
- Store objects or buckets (you implement storage in your callbacks)
- Store users, credentials, ACLs, or policies (you control access data in your application)
- Manage metadata persistence (you handle metadata storage)

Want a complete S3-compatible storage server built using S3Server? Check out **[Less3](https://github.com/jchristn/less3)**.

## Why Use S3Server?

- **S3 API Compatibility**: Build services that work with existing S3 clients (AWS SDK, CLI, MinIO client, etc.)
- **Focus on Storage Logic**: Spend your time implementing storage, not parsing HTTP requests
- **Flexible Architecture**: Complete control over where and how you store data
- **Multi-Framework Support**: Targets .NET 8.0 and .NET 10.0
- **Production Ready**: Handles path-style and virtual-hosted-style URLs, signature validation, multipart uploads, and more

## Use Cases

- **Custom S3-compatible storage backends**: Build object storage on top of databases, file systems, cloud storage, or distributed systems
- **S3 gateway services**: Create proxies or gateways that translate S3 requests to other storage protocols
- **Testing and development**: Build mock S3 servers for testing applications without AWS dependencies
- **Compliance and data residency**: Keep complete control over data location and access patterns
- **Feature extension**: Add custom logic, caching, encryption, or auditing to S3 operations
- **Cost optimization**: Implement tiered storage or custom retention policies
- **Air-gapped environments**: Deploy S3-compatible storage in isolated networks

## Features

✅ **Complete S3 API Coverage**
- Service operations (list buckets, check service)
- Bucket operations (CRUD, ACLs, tags, versioning, website config, logging, location)
- Object operations (CRUD, ACLs, tags, legal hold, retention, range reads, archive restore)
- Multipart upload support (initiate, upload parts, complete, abort, list parts)
- S3 Select API support

✅ **URL Style Support**
- Path-style URLs: `http://host:port/bucket/key` (default)
- Virtual-hosted-style URLs: `http://bucket.domain/key` (configurable)

✅ **Security & Validation**
- AWS Signature V4 validation, plus opt-in legacy Signature V2 validation
- Opt-in anonymous authorization hook for public-read/public-write compatibility
- Pre-request hooks for custom validation
- Post-request hooks for logging and metrics

✅ **Observability**
- OpenTelemetry-shaped metrics and traces on a `Meter` and `ActivitySource` named `S3Server`, with no exporter dependency
- Per-operation request rate, latency, and errors; per-stage timing (signature validation, your storage callback, XML serialization, send)
- Callback, signature-validation, and error-type metrics, plus one span per request with stage and callback child spans nested under Watson's HTTP span
- Ready-to-import Grafana dashboard in `assets/grafana/s3server.json`; see [TELEMETRY.md](TELEMETRY.md)

✅ **Developer Friendly**
- Strongly-typed request/response objects
- Comprehensive error handling with S3-compliant error codes
- Detailed logging support
- Configurable operation limits

## Quick Start

### Installation

```bash
dotnet add package S3Server
```

### Basic Example

```csharp
using S3ServerLibrary;
using S3ServerLibrary.S3Objects;

namespace S3ServerLibrary
{
    using System;
    using System.Threading.Tasks;
    using WatsonWebserver.Core;

    // Configure server settings
    S3ServerSettings settings = new S3ServerSettings();
    settings.Webserver = new WebserverSettings("localhost", 8000, false);
    settings.Logger = Console.WriteLine;

    // Create and configure server
    S3Server server = new S3Server(settings);

    // Wire up callbacks
    server.Service.ListBuckets = async (ctx) =>
    {
        ListAllMyBucketsResult result = new ListAllMyBucketsResult();
        result.Owner = new Owner("admin", "Administrator");
        result.Buckets = new Buckets(new List<Bucket>
        {
            new Bucket("my-bucket", DateTime.UtcNow)
        });
        return result;
    };

    server.Bucket.Exists = async (ctx) =>
    {
        // Check if bucket exists in your storage
        return true;
    };

    server.Object.Write = async (ctx) =>
    {
        // Save object data from ctx.Request.Data stream
        Console.WriteLine($"Writing object: {ctx.Request.Bucket}/{ctx.Request.Key}");
        Console.WriteLine($"Content length: {ctx.Request.ContentLength}");
        // Implement your storage logic here
    };

    server.Object.Read = async (ctx) =>
    {
        // Retrieve object from your storage
        byte[] data = System.Text.Encoding.UTF8.GetBytes("Hello, S3!");
        return new S3Object(
            ctx.Request.Key,
            "version-1",
            true,
            DateTime.UtcNow,
            "etag-123",
            data.Length,
            new Owner("admin", "Administrator"),
            data,
            "text/plain",
            StorageClassEnum.STANDARD
        );
    };

    // Start server
    server.Start();
    Console.WriteLine("S3 Server listening on http://localhost:8000");
}
```

## Configuration

### Server Settings

```csharp
S3ServerSettings settings = new S3ServerSettings
{
    // Required: Webserver configuration
    Webserver = new WebserverSettings("localhost", 8000, false),

    // Recommended: Logger.  Every error S3Server answers is logged through it, including each
    // unhandled exception answered 500 InternalError (with the exception); without a Logger,
    // those are not reported anywhere.  See Logging below.
    Logger = (msg) => Console.WriteLine(msg),

    // Optional: Enable specific logging categories
    Logging = new LoggingSettings
    {
        HttpRequests = true,
        S3Requests = true,
        SignatureV4Validation = false
    },

    // Optional: Operation limits
    OperationLimits = new OperationLimitsSettings
    {
        MaxPutObjectSize = 134217728,          // 128 MiB default
        UnreadBodyDrainMaxBytes = 67108864,    // 64 MiB default (see Operation Limits)
        UnreadBodyDrainTimeoutMs = 5000        // 5 seconds default
    },

    // Optional: Enable AWS Signature V4 validation
    EnableSignatures = false,

    // Optional: Enable legacy AWS Signature V2 validation when signatures are enabled
    EnableSignatureV2 = false,

    // Optional: Validate signatures before PreRequestHandler runs (default false)
    ValidateSignaturesBeforePreRequestHandler = false,

    // Optional: Route suffix ranges (bytes=-N) to Object.ReadRange (default true)
    RouteSuffixRangesToReadRange = true,

    // Optional: Keep the webserver's default Host, Accept, Accept-Language, Accept-Charset,
    // Cache-Control, and CORS response headers on every response (default false, which removes them)
    PreserveWebserverDefaultHeaders = false,

    // Optional: Send the webserver's CORS (Access-Control-*) headers on responses to requests
    // that carry an Origin header, for browser-based clients (default false, as Amazon S3 does
    // for a bucket without a CORS configuration)
    EmitCorsHeaders = false,

    // Optional: Answer PutObject and UploadPart sent with plain Transfer-Encoding: chunked
    // (not aws-chunked) with 501 NotImplemented, as Amazon S3 does (default false, which accepts them)
    RejectChunkedTransferEncoding = false,
    ApplyPresignedQueryHeaders = true,

    // Note: UseTcpServer is deprecated in v7.0; Watson now uses TCP natively
    UseTcpServer = false
};

// Optional: Telemetry (on by default; nothing is exported until your host subscribes)
settings.Telemetry.Enable = true;
settings.Telemetry.IncludeObjectKeys = false; // object keys on spans are opt-in
```

### Logging

`S3ServerSettings.Logger` is an `Action<string>`; S3Server writes its diagnostics through it and never to the console. Set it to anything that takes a string:

```csharp
settings.Logger = Console.WriteLine;                              // console
settings.Logger = (msg) => logger.LogInformation("{Message}", msg); // Microsoft.Extensions.Logging ILogger
settings.Logger = (msg) => Log.Information(msg);                  // Serilog
```

With a Logger set, S3Server logs every error it answers, on the line `[S3Server] answering <status> <code> for request <request ID> (<method> <path>)`: client errors (4xx) with the error message, and every `500 InternalError` with the whole exception that caused it, whether it came from a callback, a hook, or S3Server itself. Exceptions the webserver catches outside S3Server's request handler are logged as `[S3Server] webserver exception`. Without a Logger, a `500` is still answered (with `x-amz-request-id`) and counted by telemetry, but the exception is not reported anywhere, so set one in production. `Logging.HttpRequests`, `Logging.S3Requests`, and `Logging.SignatureV4Validation` add per-request detail on top.

### Telemetry

S3Server emits metrics and traces through a `System.Diagnostics.Metrics.Meter` and an `ActivitySource`, both named `S3Server`. Watson, the underlying webserver, emits the HTTP layer under the name `Watson`. Subscribe your collector to both. With [Radiant](https://www.nuget.org/packages/Radiant):

```csharp
RadiantSettings telemetry = new RadiantSettings("my-s3-service");
telemetry.Sources.AddMeter("Watson");
telemetry.Sources.AddActivitySource("Watson");
telemetry.Sources.AddMeter("S3Server");
telemetry.Sources.AddActivitySource("S3Server");

using (RadiantHost host = RadiantHost.Start(telemetry))
using (S3Server server = new S3Server(settings))
{
    server.Start();
    // ...
}
```

Or with the OpenTelemetry SDK: `.AddMeter("Watson", "S3Server")` and `.AddSource("Watson", "S3Server")`. Key metrics include `s3server.requests`, `s3server.request.duration`, `s3server.stage.duration`, `s3server.callback.duration`, `s3server.signature.validations`, and `s3server.errors`. Every request gets an `S3 {operation}` span with `stage:*` and `callback *` children, so a slow request resolves to the stage or storage callback that caused it. See [TELEMETRY.md](TELEMETRY.md) for the full metrics and spans catalog, configuration, histogram buckets, recommended alerts, and the Grafana dashboard in `assets/grafana/s3server.json`.

### Request Handlers

S3Server provides hooks to intercept requests at different stages. The order is:

```
PreRequestHandler -> signature validation -> AuthenticatedRequestHandler -> operation callback -> PostRequestHandler
```

With `ValidateSignaturesBeforePreRequestHandler = true`, signature validation moves ahead of `PreRequestHandler`.

> **Security:** with the default order, `PreRequestHandler` runs **before** signature validation and sees unauthenticated input. Use it for logging, metrics, or populating `ctx.Metadata` for `Service.GetSecretKey`. Do not answer, modify, or disclose data from it. Anything that answers requests belongs in `AuthenticatedRequestHandler`, which only runs for requests that passed signature validation (or were allowed by `Service.IsAnonymousRequestAllowed`).

```csharp
// Pre-request handler (logging, metadata for GetSecretKey)
// Sees unauthenticated input under the default order.
// Return true to terminate request, false to continue routing
settings.PreRequestHandler = async (ctx) =>
{
    // Add custom metadata for downstream callbacks
    ctx.Metadata = new { TenantId = LookupTenant(ctx.Request.AccessKey) };

    return false; // Continue to signature validation and routing
};

// Authenticated request handler (authorization, request interception)
// Only invoked after signature validation succeeds.
// Return true to terminate request, false to continue routing
settings.AuthenticatedRequestHandler = async (ctx) =>
{
    if (!IsAuthorized(ctx))
    {
        await ctx.Response.Send(ErrorCode.AccessDenied);
        return true; // Terminate
    }

    return false; // Continue to callback routing
};

// Default request handler (called when no callback matches)
settings.DefaultRequestHandler = async (ctx) =>
{
    Console.WriteLine($"Unhandled request: {ctx.Request.RequestType}");
    await ctx.Response.Send(ErrorCode.InvalidRequest);
};

// Post-request handler (logging, metrics)
settings.PostRequestHandler = async (ctx) =>
{
    Console.WriteLine($"Completed: {ctx.Request.RequestType} - {ctx.Response.StatusCode}");
    // Log metrics, update statistics, etc.
};
```

### AWS Signature Validation

Enable AWS signature validation for authenticated requests. Signature V4 is enabled by `EnableSignatures`; legacy Signature V2 remains disabled unless `EnableSignatureV2` is also set.

```csharp
settings.EnableSignatures = true;
settings.EnableSignatureV2 = false; // Set true only for legacy S3-compatible clients
settings.Logging.SignatureV4Validation = true; // Optional debug logging

// Implement callback to retrieve secret key for access key
server.Service.GetSecretKey = (ctx) =>
{
    string accessKey = ctx.Request.AccessKey;

    // Look up and return the secret key for this access key
    return "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY";

    // Or throw exception if access key is invalid
    // throw new S3Exception(new Error(ErrorCode.InvalidAccessKeyId));
};
```

Signature V4 is accepted in either form Amazon S3 accepts: the `Authorization` header, or the query string of a presigned URL (`X-Amz-Algorithm`, `X-Amz-Credential`, `X-Amz-Date`, `X-Amz-Expires`, `X-Amz-SignedHeaders`, `X-Amz-Signature`, as produced by `aws s3 presign`, boto3 `generate_presigned_url`, and the AWS SDKs). For a presigned URL, `ctx.Request.AccessKey`, `Region`, `SignedHeaders`, and `Signature` come from the decoded query, so `GetSecretKey` looks the key up the same way. The signature is computed over `X-Amz-Date` and `UNSIGNED-PAYLOAD` (or the `x-amz-content-sha256` header when the client sends one). Before the secret key is looked up, a presigned URL with a missing or malformed parameter, or an `X-Amz-Expires` that is not 1 to 604800 seconds, is answered with `400 AuthorizationQueryParametersError`; an expired one, or one dated more than 15 minutes in the future, with `403 AccessDenied`.

**Headers in a presigned URL.** Presigners such as the AWS SDK for JavaScript v3 move the `x-amz-*` headers of the request they sign (`x-amz-meta-*`, `x-amz-checksum-*`, `x-amz-acl`, `x-amz-tagging`, `x-amz-copy-source`, and others) into the query string. As Amazon S3 does, S3Server treats them as the headers they stand for: they are added to the request's headers before it is parsed, so `S3Request` properties and `RetrieveHeaderValue` return them. A signed query value replaces an unsigned header of the same name. Set `ApplyPresignedQueryHeaders` to `false` if a gateway in front of S3Server verifies presigned URLs and rewrites `x-amz-*` headers (bucket names in `x-amz-copy-source`, for example) but forwards the original query, whose values would replace the rewritten ones.

An `Authorization` header S3Server cannot parse is answered `400` with Amazon S3's code and message (`AuthorizationHeaderMalformed`, or `InvalidArgument` for an unsupported type such as `Bearer`), before any callback.

**Signed payloads.** When `x-amz-content-sha256` is a body hash (64 hexadecimal digits, as the AWS SDKs and CLI send for small uploads and XML bodies), the signature is checked against that value without reading the body, and the body is verified as it is read: `ctx.Request.Data` computes the SHA-256 while the callback reads, and the read that reaches the end of the body (the read that returns the last byte of the `Content-Length`, or the read that returns 0 for a body without one) throws `S3Exception` with Amazon S3's `400 XAmzContentSHA256Mismatch` (with `ClientComputedContentSHA256` and `S3ComputedContentSHA256`) instead of returning. S3Server answers that error even when the callback catches the exception. Nothing is buffered, so a body of any size works (before 8.5.0 the body was read into one byte array, and a body over 2 GiB was answered `500`). `DataAsBytes`, `DataAsString`, and `ReadChunk` perform the same check. The contract for a callback that streams the body:

- read the whole body: `Content-Length` bytes, or until a read returns 0 (or `ReadChunk` until `IsFinal`); the hash is only compared at the end of the body
- do not commit the object (make it visible, or replace an existing version) until that read has returned: write to a temporary location, read to the end, then rename or commit; if the final read throws, discard what was written
- `DataAsBytes` returns only after the check, but holds the body in memory, so use it only for bodies well under 2 GiB

An `x-amz-content-sha256` that is neither a hash nor one of Amazon S3's literals (`UNSIGNED-PAYLOAD`, `STREAMING-*`) is answered `400 InvalidArgument`, as on Amazon S3. `UNSIGNED-PAYLOAD` and `STREAMING-*` bodies are not hashed (see [Chunked Transfer Encoding](#chunked-transfer-encoding) for aws-chunked). A header-signed request without `x-amz-content-sha256` (which Amazon S3 requires, but some generic SigV4 signers omit) is signed over the body's hash, so S3Server reads that body into memory to verify the signature, and such a body must stay under 2 GiB. Payload hashes are only verified when `EnableSignatures` is `true`.

When `EnableSignatureV2` is `true`, S3Server validates legacy V2 header signatures such as `Authorization: AWS AWSAccessKeyId:Signature` and V2 signed URLs containing `AWSAccessKeyId`, `Expires`, and `Signature`. Expired V2 signed URLs are rejected. For a path-style bucket request, a signature over `/bucket/` is accepted when the client sends `/bucket`, as botocore does. V2 support is intended for compatibility with older S3 clients and S3-compatible storage ecosystems; AWS has deprecated Signature V2, so leave it disabled unless you need that legacy behavior.

### Anonymous Public Access

When signature validation is enabled, unsigned requests are rejected by default. To support S3-compatible public-read or public-write behavior, set `Service.IsAnonymousRequestAllowed`. S3Server calls this callback only for requests that do not include an `Authorization` header, V2 signed URL parameters, or recognized V4 presigned URL material. Requests that include signature material still validate normally and fail closed if the signature is invalid.

```csharp
settings.EnableSignatures = true;

server.Service.GetSecretKey = (ctx) =>
{
    return LookupSecretKey(ctx.Request.AccessKey);
};

server.Service.IsAnonymousRequestAllowed = async (ctx) =>
{
    // Example: consult your bucket/object ACL store for the AllUsers group.
    switch (ctx.Request.PermissionsRequired)
    {
        case S3PermissionType.ObjectRead:
        case S3PermissionType.BucketRead:
            return await GrantsPublicRead(ctx.Request.Bucket, ctx.Request.Key);

        case S3PermissionType.BucketWrite:
            return await GrantsPublicWrite(ctx.Request.Bucket);

        default:
            return false;
    }
};
```

Keep the callback narrow. For example, a public-read object should allow `ObjectRead`, not ACL writes or administrative operations. A request carrying a bad signature should remain rejected rather than falling back to anonymous access.

### Virtual-Hosted-Style URLs

Support bucket names in hostnames (`http://bucket.s3.local/key` instead of `http://s3.local/bucket/key`):

```csharp
// 1. Listen on an address clients can reach.  Any bind address works: the hostname is taken from the
//    Host header, never from the address the server is bound to.
settings.Webserver.Hostname = "*"; // or "+", "0.0.0.0", or a specific address

// 2. Implement base domain finder (called on every request; must be thread-safe)
server.Service.FindMatchingBaseDomain = (hostname) =>
{
    // Input: the Host header without its port, for example "mybucket.s3.local.gd"
    // Output: "s3.local.gd" (the base domain), or null for a path-style request

    foreach (string domain in new[] { "s3.local.gd", "s3.example.com" })
    {
        if (hostname.Equals(domain, StringComparison.OrdinalIgnoreCase)
            || hostname.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase))
            return domain;
    }

    return null;
};
```

- The labels before the base domain are the bucket, and may contain dots: `my.bucket.s3.example.com` is bucket `my.bucket`.
- The bare base domain (`s3.example.com` itself) names no bucket and is path-style, as `s3.amazonaws.com` is: `GET /` is ListBuckets and `PUT /bucket` is CreateBucket. `ctx.Request.BaseDomain` is still set.
- Keys are URL-decoded as Amazon S3 decodes them, in both styles: `%2F` is `/`, and `+` in the path is a space.
- `ctx.Request.Hostname` is the `Host` header's hostname without its port; `ctx.Request.Host` is the header as sent.

**DNS Configuration:**
- Configure DNS or `hosts` file to resolve bucket subdomains
- For local testing: `*.local.gd` and `*.fbi.com` resolve to localhost
- Example: `mybucket.s3.local.gd` → `127.0.0.1`

## Callback Implementation Patterns

### Pattern 1: Return Typed Result

```csharp
server.Bucket.ReadAcl = async (ctx) =>
{
    AccessControlList acl = new AccessControlList(
        new List<Grant>
        {
            new Grant(
                new Grantee("admin", "Administrator", null, "CanonicalUser", "admin@example.com"),
                PermissionEnum.FullControl
            )
        }
    );

    return new AccessControlPolicy(
        new Owner("admin", "Administrator"),
        acl
    );
};
```

### Pattern 2: Return Void (No Response Body)

```csharp
server.Bucket.Delete = async (ctx) =>
{
    string bucketName = ctx.Request.Bucket;

    // Delete bucket from your storage
    DeleteBucketFromStorage(bucketName);

    // Return normally - S3Server sends 204 No Content
    return;
};
```

### Pattern 3: Throw S3Exception on Error

```csharp
server.Bucket.Exists = async (ctx) =>
{
    if (!BucketExistsInStorage(ctx.Request.Bucket))
    {
        throw new S3Exception(new Error(ErrorCode.NoSuchBucket));
    }

    return true;
};
```

### Pattern 4: Using Metadata for Context

```csharp
// Set metadata in PreRequestHandler
settings.PreRequestHandler = async (ctx) =>
{
    ctx.Metadata = new { TenantId = GetTenantFromAuth(ctx) };
    return false;
};

// Access metadata in callbacks
server.Object.Write = async (ctx) =>
{
    dynamic metadata = ctx.Metadata;
    string tenantId = metadata.TenantId;

    // Use tenant context for multi-tenant storage
    SaveObject(tenantId, ctx.Request.Bucket, ctx.Request.Key, ctx.Request.Data);
};
```

## Complete API Reference

### Service Callbacks

| Callback | Description | Method | URL | Response Type |
|----------|-------------|--------|-----|---------------|
| `Service.ListBuckets` | List buckets (paged with `MaxBuckets` and `ContinuationToken`, filtered by `Prefix` and `BucketRegion`) | GET | `/` | `ListAllMyBucketsResult` |
| `Service.ServiceExists` | Check service and return region | HEAD | `/` | `string` (region) |
| `Service.FindMatchingBaseDomain` | Find base domain for virtual hosting | N/A | N/A | `string` (base domain) |
| `Service.GetSecretKey` | Get secret key for access key (auth) | N/A | N/A | `string` (secret key) |
| `Service.IsAnonymousRequestAllowed` | Allow selected unsigned anonymous requests | N/A | N/A | `bool` |

### Bucket Callbacks

| Callback | Description | Method | URL | Response Type |
|----------|-------------|--------|-----|---------------|
| `Bucket.Write` | Create a bucket | PUT | `/[bucket]` | `void` |
| `Bucket.Read` | List objects in bucket | GET | `/[bucket]` | `ListBucketResult` |
| `Bucket.Exists` | Check if bucket exists | HEAD | `/[bucket]` | `bool` |
| `Bucket.Delete` | Delete a bucket | DELETE | `/[bucket]` | `void` |
| `Bucket.ReadAcl` | Read bucket ACL | GET | `/[bucket]?acl` | `AccessControlPolicy` |
| `Bucket.WriteAcl` | Write bucket ACL (policy is `null` for canned ACLs) | PUT | `/[bucket]?acl` | `void` |
| `Bucket.DeleteAcl` | Delete bucket ACL | DELETE | `/[bucket]?acl` | `void` |
| `Bucket.ReadLocation` | Get bucket region | GET | `/[bucket]?location` | `LocationConstraint` |
| `Bucket.ReadLogging` | Get logging config | GET | `/[bucket]?logging` | `BucketLoggingStatus` |
| `Bucket.WriteLogging` | Set logging config | PUT | `/[bucket]?logging` | `void` |
| `Bucket.ReadTagging` | Get bucket tags | GET | `/[bucket]?tagging` | `Tagging` |
| `Bucket.WriteTagging` | Set bucket tags | PUT | `/[bucket]?tagging` | `void` |
| `Bucket.DeleteTagging` | Delete bucket tags | DELETE | `/[bucket]?tagging` | `void` |
| `Bucket.ReadVersioning` | Get versioning config | GET | `/[bucket]?versioning` | `VersioningConfiguration` |
| `Bucket.WriteVersioning` | Set versioning config (validated before the callback) | PUT | `/[bucket]?versioning` | `void` |
| `Bucket.ReadVersions` | List object versions | GET | `/[bucket]?versions` | `ListVersionsResult` |
| `Bucket.ReadWebsite` | Get website config | GET | `/[bucket]?website` | `WebsiteConfiguration` |
| `Bucket.WriteWebsite` | Set website config | PUT | `/[bucket]?website` | `void` |
| `Bucket.DeleteWebsite` | Delete website config | DELETE | `/[bucket]?website` | `void` |
| `Bucket.ReadMultipartUploads` | List multipart uploads | GET | `/[bucket]?uploads` | `ListMultipartUploadsResult` |
| `Bucket.ReadOwnershipControls` | Get ownership controls (throw `OwnershipControlsNotFoundError` when none) | GET | `/[bucket]?ownershipControls` | `OwnershipControls` |
| `Bucket.WriteOwnershipControls` | Set ownership controls | PUT | `/[bucket]?ownershipControls` | `void` |
| `Bucket.DeleteOwnershipControls` | Delete ownership controls | DELETE | `/[bucket]?ownershipControls` | `void` (204) |
| `Bucket.ReadLifecycle` | Get lifecycle configuration (return `null` for `NoSuchLifecycleConfiguration`) | GET | `/[bucket]?lifecycle` | `LifecycleConfiguration` |
| `Bucket.WriteLifecycle` | Set lifecycle configuration (validated before the callback) | PUT | `/[bucket]?lifecycle` | `void` |
| `Bucket.DeleteLifecycle` | Delete lifecycle configuration | DELETE | `/[bucket]?lifecycle` | `void` (204) |

**Lifecycle configuration.** `Bucket.WriteLifecycle` receives a `LifecycleConfiguration` that has passed `LifecycleConfiguration.Validate()`, which applies Amazon S3's rules (`MalformedXML`, `InvalidArgument`, `InvalidRequest`); an empty body is `400 MissingRequestBodyError`. The `x-amz-transition-default-minimum-object-size` header is in `TransitionDefaultMinimumObjectSize` and is echoed on the PUT and GET responses (`all_storage_classes_128K` by default). S3Server stores nothing and enforces no rule: keeping the configuration and expiring objects is the application's job.

```csharp
server.Bucket.ReadLifecycle = async (ctx) => _Lifecycles.TryGetValue(ctx.Request.Bucket, out LifecycleConfiguration l) ? l : null;
server.Bucket.WriteLifecycle = async (ctx, lifecycle) => _Lifecycles[ctx.Request.Bucket] = lifecycle;
server.Bucket.DeleteLifecycle = async (ctx) => _Lifecycles.TryRemove(ctx.Request.Bucket, out _);
```

**ACL and ownership bodies.** `Bucket.WriteAcl`, `Object.WriteAcl` and `Bucket.WriteOwnershipControls` receive the parsed body, decoded from aws-chunked when the client sent it that way. As on Amazon S3: no body and no ACL header is `400 MissingSecurityHeader`; `x-amz-acl` with an `x-amz-grant-*` header is `400 InvalidRequest`; an ACL header with a body is `400 UnexpectedContent`; a policy without `Owner` is `400 MalformedACLError`; an empty ownership controls body is `400 MissingRequestBodyError`. When the ACL comes from headers, the policy passed is `null`.

**ACL grantees.** A `Grantee` is written as Amazon S3 writes it, `<Grantee xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:type="CanonicalUser">`, with the type from `GranteeType` (`CanonicalUser`, `Group`, or `AmazonCustomerByEmail`; the `CanonicalUser`, `Group`, and `AmazonCustomerByEmail` classes set it). Request bodies are read with `xsi:type` under any prefix (including the `p4:type` S3Server wrote before 8.4.0) and with the `<xsi:Grantee>` element the AWS SDK for .NET sends; a grantee without `xsi:type` is `Group` when it has only a `URI`, `AmazonCustomerByEmail` when it has only an `EmailAddress`, and otherwise `CanonicalUser`. An unknown `xsi:type` is `400 MalformedACLError`. Parsed grantees are `Grantee` instances: check `GranteeType`, not the subclass.

**Versioning configuration.** As on Amazon S3, a `PUT ?versioning` body with no `Status` is `400 IllegalVersioningConfigurationException` ("The Versioning element must be specified"), and a `Status` other than `Enabled` or `Suspended`, or an `MfaDelete` other than `Enabled` or `Disabled`, is `400 MalformedXML`; `Bucket.WriteVersioning` is not called.

**ListBuckets paging.** `ctx.Request.MaxBuckets` (`max-buckets`, 1 to 10000, null when absent), `ContinuationToken`, `Prefix`, and `BucketRegion` reach the callback. An invalid `max-buckets` is answered with Amazon S3's `400 InvalidArgument` before the callback runs. Set `ListAllMyBucketsResult.ContinuationToken` when there are more buckets and `Prefix` to echo the request's prefix; both are omitted when null. `Bucket.BucketRegion` and `Bucket.BucketArn` are written after `CreationDate` when set. The continuation token is opaque to S3Server: rejecting an invalid one (Amazon S3 sends `400 InvalidArgument`, "The continuation token provided is incorrect") is the callback's job.

**Subresources S3Server does not route.** A request naming an Amazon S3 subresource that has no callback in S3Server (for example `?cors`, `?policy`, `?encryption`, or `?lifecycle` when no lifecycle callback is set) is never handled as the plain bucket or object operation: `DELETE /bucket?cors` does not delete the bucket. Its `RequestType` is `Unsupported` and `ctx.Request.UnsupportedSubresource` names the subresource; it reaches `DefaultRequestHandler` when one is set, and is otherwise answered with `501 NotImplemented`, or with Amazon S3's `405 MethodNotAllowed` (with `Method` and `ResourceType`) when Amazon S3 does not accept the method on that subresource (for example `DELETE /bucket?versioning`). Unknown querystring parameters are ignored as on Amazon S3 (`GET /bucket?foo` is ListObjects). A bucket subresource named on an object request is that bucket request with `Key` null, as on Amazon S3 (`GET /bucket/key?versioning` is GetBucketVersioning).

### Object Callbacks

| Callback | Description | Method | URL | Response Type |
|----------|-------------|--------|-----|---------------|
| `Object.Write` | Upload object | PUT | `/[bucket]/[key]` | `void` |
| `Object.Copy` | Copy object | PUT | `/[bucket]/[key]` with `x-amz-copy-source` | `CopyObjectResult` |
| `Object.Read` | Download object | GET | `/[bucket]/[key]` | `S3Object` |
| `Object.Exists` | Check if object exists | HEAD | `/[bucket]/[key]` | `ObjectMetadata` |
| `Object.Delete` | Delete object | DELETE | `/[bucket]/[key]` | `void` |
| `Object.ReadRange` | Download byte range | GET | `/[bucket]/[key]`* | `S3Object` |
| `Object.ReadAcl` | Get object ACL | GET | `/[bucket]/[key]?acl` | `AccessControlPolicy` |
| `Object.WriteAcl` | Set object ACL (policy is `null` for canned ACLs) | PUT | `/[bucket]/[key]?acl` | `void` |
| `Object.DeleteAcl` | Delete object ACL | DELETE | `/[bucket]/[key]?acl` | `void` |
| `Object.ReadTagging` | Get object tags | GET | `/[bucket]/[key]?tagging` | `Tagging` |
| `Object.WriteTagging` | Set object tags | PUT | `/[bucket]/[key]?tagging` | `void` |
| `Object.DeleteTagging` | Delete object tags | DELETE | `/[bucket]/[key]?tagging` | `void` |
| `Object.ReadLegalHold` | Get legal hold status | GET | `/[bucket]/[key]?legal-hold` | `LegalHold` |
| `Object.WriteLegalHold` | Set legal hold status | PUT | `/[bucket]/[key]?legal-hold` | `void` |
| `Object.ReadRetention` | Get retention status | GET | `/[bucket]/[key]?retention` | `Retention` |
| `Object.WriteRetention` | Set retention status | PUT | `/[bucket]/[key]?retention` | `void` |
| `Object.DeleteMultiple` | Delete multiple objects | POST | `/[bucket]?delete` | `DeleteResult` |
| `Object.Restore` | Restore archived object | POST | `/[bucket]/[key]?restore` | `RestoreObjectResult` |
| `Object.SelectContent` | S3 Select query | POST | `/[bucket]/[key]?select&select-type=2` | `void` |
| `Object.Post` | Browser-based POST upload (form) | POST | `/[bucket]` with `multipart/form-data` | `PostObjectResult` |

\* `ReadRange` is triggered when a valid single-range `Range` header is present. A `Range` header that cannot be parsed (multiple ranges, a unit other than `bytes`, non-numeric bounds, or `last < first`) is ignored, as Amazon S3 does, and the request is served by `Object.Read` with `200`.

In a `ReadRange` callback, set `S3Object.Size` to the number of bytes in the returned range and `S3Object.TotalSize` to the full object size. S3Server then emits `Content-Range: bytes start-end/total` on the `206 Partial Content` response; ranged/multipart download clients (for example the AWS CLI) require this numeric total. If `TotalSize` is left null, the total is emitted as `*` (unknown).

For a suffix range (`Range: bytes=-N`, the last N bytes), `RangeStart` and `RangeEnd` are null and `ctx.Request.RangeSuffixLength` is set. Return the last N bytes (or the whole object if it is shorter) and set `TotalSize`, which is required: S3Server computes `Content-Range` from it, and fails the request with `InternalError` if it is missing. Set `RouteSuffixRangesToReadRange = false` to send suffix ranges to `Object.Read` as versions before 7.4.0 did.

When `TotalSize` is set, S3Server applies Amazon S3's range rules itself, so a `ReadRange` callback can simply clamp and return what it has:

- A range that starts at or past the end of the object (`bytes=10-` on a 10-byte object) and a zero-length suffix (`bytes=-0`) return `416 InvalidRange` with `RangeRequested` and `ActualObjectSize` in the error body.
- A suffix range on an empty object returns `200` with an empty body.
- `Content-Range` describes the bytes actually returned, so `bytes=0-100` on a 10-byte object is answered with `bytes 0-9/10`.

`HEAD` honors `Range` the same way: `206` with `Content-Range` and the length of the range, or `416`.

**Part reads.** A GetObject or HeadObject with `partNumber` sets `ctx.Request.RequestedPartNumber` (null when the parameter is absent; `PartNumber` still defaults to 1). Return the part: set `Size` to its length, `ContentRangeStart` to its offset in the object, `TotalSize` to the object's size, and `PartsCount` to the number of parts for an object uploaded in parts (leave it null for an object uploaded in one request, as Amazon S3 does). S3Server answers `206` with `Content-Range` and `x-amz-mp-parts-count`; an empty object is a plain `200`. For a part past the last one, throw `S3Exception` with `ErrorCode.InvalidPartNumber` (`416`) and set `Error.ActualPartCount`; `PartNumberRequested` is filled in. `partNumber` together with a `Range` header is answered with `400 InvalidRequest` before any callback runs. `ObjectMetadata.PartsCount`, `ContentRangeStart`, and `TotalSize` do the same for `HEAD`.

`Object.WriteAcl` and `Bucket.WriteAcl` receive a `null` policy when the request has no body, which is how canned ACLs (`x-amz-acl`) and grant headers (`x-amz-grant-*`) arrive. Read those headers with `ctx.Request.RetrieveHeaderValue`. A body that is present but not valid XML is rejected with `MalformedACLError`, as Amazon S3 does.

`Object.Copy` receives a PUT carrying `x-amz-copy-source`. The source is parsed into `ctx.Request.CopySourceBucket`, `CopySourceKey`, and `CopySourceVersionId`. If `Object.Copy` is not set, the request goes to `DefaultRequestHandler` or returns `NotImplemented`. It is never delivered to `Object.Write`.

For archived objects, set `ObjectMetadata.RestoreStatus` and `S3Object.RestoreStatus` to have S3Server emit the `x-amz-restore` response header on `HEAD` and `GET`.

### Multipart Upload Callbacks

| Callback | Description | Method | URL | Response Type |
|----------|-------------|--------|-----|---------------|
| `Object.CreateMultipartUpload` | Initiate multipart upload | POST | `/[bucket]/[key]?uploads` | `InitiateMultipartUploadResult` |
| `Object.UploadPart` | Upload a part | PUT | `/[bucket]/[key]?partNumber=N&uploadId=ID` | `void` |
| `Object.UploadPartCopy` | Upload a part by copying | PUT | `/[bucket]/[key]?partNumber=N&uploadId=ID` with `x-amz-copy-source` | `CopyPartResult` |
| `Object.ReadParts` | List uploaded parts | GET | `/[bucket]/[key]?uploadId=ID` | `ListPartsResult` |
| `Object.CompleteMultipartUpload` | Complete upload | POST | `/[bucket]/[key]?uploadId=ID` | `CompleteMultipartUploadResult` |
| `Object.AbortMultipartUpload` | Abort upload | DELETE | `/[bucket]/[key]?uploadId=ID` | `void` |

## Request and Response Objects

### S3Context

The `S3Context` object is passed to all callbacks:

```csharp
public class S3Context
{
    // Parsed S3 request details
    public S3Request Request { get; }

    // Response builder
    public S3Response Response { get; }

    // Underlying HTTP context (WatsonWebserver)
    public HttpContextBase Http { get; }

    // User-defined metadata (set in PreRequestHandler)
    public object Metadata { get; set; }

    // Timestamp information
    public Timestamp Timestamp { get; }
}
```

### S3Request

Key properties available in `S3Context.Request`:

```csharp
// Request identification
string RequestId              // Unique request ID
string TraceId                // Trace ID for debugging

// Request type and style
S3RequestType RequestType     // Enum: ServiceExists, BucketWrite, ObjectRead, etc.
S3RequestStyle RequestStyle   // PathStyle or VirtualHostedStyle
string Hostname               // Host header's hostname without its port
string BaseDomain             // Base domain found by Service.FindMatchingBaseDomain, or null
string UnsupportedSubresource // For RequestType Unsupported, the subresource named (for example "cors")

// S3 resource identifiers
string Bucket                 // Bucket name
string Key                    // Object key
string VersionId              // Version ID (if versioning enabled)

// Authentication
string AccessKey              // AWS access key (Authorization header, or X-Amz-Credential / AWSAccessKeyId of a presigned URL)
string Region                 // Region of the SigV4 credential scope
List<string> SignedHeaders    // SigV4 signed headers (Authorization header or X-Amz-SignedHeaders)
string Signature              // Request signature (Authorization header, or X-Amz-Signature / Signature of a presigned URL)
S3SignatureVersion SignatureVersion // Version2, Version4, or Unknown

// Content details
long ContentLength            // Request body size
string ContentType            // Content type
Stream Data                   // Entity body, without HTTP chunk framing (not disposed by S3Server); verifies a signed payload hash at the end of the body
string DataAsString           // Request body as string (fully reads stream; aws-chunked decoded; signed payload hash verified)
byte[] DataAsBytes            // Request body as bytes (fully reads stream; aws-chunked decoded; signed payload hash verified; under 2 GiB)
bool Chunked                  // Either chunk layer below is present
bool TransferChunked          // HTTP/1.1 Transfer-Encoding: chunked
bool AwsChunked               // aws-chunked body (Content-Encoding: aws-chunked or a STREAMING-* payload hash); chunk signatures are not verified
long? DecodedContentLength    // x-amz-decoded-content-length
NameValueCollection Trailers  // aws-chunked trailing headers, after ReadChunk returns the final chunk

// Range requests
long? RangeStart              // Start byte for range request
long? RangeEnd                // End byte for range request
long? RangeSuffixLength       // N for a suffix range (bytes=-N); RangeStart and RangeEnd are then null

// Copy requests (ObjectCopy and ObjectUploadPartCopy)
string CopySourceBucket       // From x-amz-copy-source, URL-decoded
string CopySourceKey          // From x-amz-copy-source, URL-decoded
string CopySourceVersionId    // From the versionId parameter of x-amz-copy-source
long? CopySourceRangeStart    // From x-amz-copy-source-range
long? CopySourceRangeEnd      // From x-amz-copy-source-range

// Conditional requests (evaluated by your callback; see the property docs for RFC 9110 order)
List<string> IfMatch          // Entity tags as sent, or "*"
List<string> IfNoneMatch      // Entity tags as sent, or "*"
DateTime? IfModifiedSince     // Null when absent or not a valid HTTP date
DateTime? IfUnmodifiedSince   // Null when absent or not a valid HTTP date
// Also CopySourceIfMatch, CopySourceIfNoneMatch, CopySourceIfModifiedSince, CopySourceIfUnmodifiedSince

// Listing parameters
int MaxKeys                   // Maximum keys to return (default 1000)
string Prefix                 // Object key prefix filter
string Delimiter              // Delimiter for grouping
string Marker                 // Pagination marker
string ContinuationToken      // Continuation token for v2 listing and ListBuckets
int? MaxBuckets               // max-buckets for ListBuckets (1 to 10000), null when absent
string BucketRegion           // bucket-region filter for ListBuckets
string StartAfter             // start-after for v2 listing
bool FetchOwner               // fetch-owner=true for v2 listing

// Multipart upload
string UploadId               // Multipart upload ID
int PartNumber                // Part number for multipart upload (defaults to 1)
int? RequestedPartNumber      // partNumber on GetObject/HeadObject, null when absent
int MaxParts                  // Maximum parts to return
string ChecksumAlgorithm      // x-amz-checksum-algorithm (for example CRC64NVME on CreateMultipartUpload), or null
string ChecksumType           // x-amz-checksum-type, COMPOSITE or FULL_OBJECT (CreateMultipartUpload, CompleteMultipartUpload), or null

// Browser-based POST uploads (ObjectPost)
NameValueCollection PostFields // Form fields before the file part, names matched without regard to case
Stream PostFile               // The file part, streamed
string PostFileName           // filename of the file part
string PostFileContentType    // Content-Type of the file part
PostPolicy PostPolicy         // Decoded policy (signature verified when signatures are enabled)

// Permissions
S3PermissionType PermissionsRequired // Permission needed for this operation

// Helper methods
bool HeaderExists(string key)
bool QuerystringExists(string key)
string RetrieveHeaderValue(string key)
string RetrieveQueryValue(string key)   // URL-decoded value, or null if absent
Task<Chunk> ReadChunk()       // Read the next chunk of the innermost chunk layer, or the next 64 KiB of a Content-Length body (see Chunked Transfer Encoding)
Task<Chunk> ReadChunk(CancellationToken token)
```

Use `RetrieveQueryValue` for querystring parameters S3Server does not parse. It returns decoded values (`a%2Fb%20c` becomes `a/b c`). `ctx.Http.Request.Query.Elements` holds the raw, percent-encoded values.

Querystring parameters are validated only by the operations that use them, with the error Amazon S3 returns (`400 InvalidArgument` with `ArgumentName` and `ArgumentValue`), before any handler runs:

| Parameter | Operations | Rejected values |
|-----------|------------|-----------------|
| `max-keys` | ListObjects, ListObjectsV2, ListObjectVersions | negative, non-integer, out of range |
| `max-uploads` | ListMultipartUploads | negative, non-integer, out of range |
| `max-parts`, `part-number-marker` | ListParts | negative, non-integer, out of range |
| `max-buckets` | ListBuckets | anything other than 1 to 10000 (an empty value is ignored) |
| `partNumber` | GetObject, HeadObject, UploadPart, UploadPartCopy | anything other than 1 to 10000; with a `Range` header, `400 InvalidRequest` |
| `encoding-type` | the listing operations | anything other than `url` |

Other operations ignore these parameters, as Amazon S3 does (for example, `GET /bucket/key?max-keys=abc` returns the object). The error is also available to handlers as `ctx.Request.ValidationError`.

`ctx.Request` also parses `KeyMarker`, `VersionIdMarker`, `UploadIdMarker`, `MaxUploads`, and `EncodingType`. `PartNumberMarker` defaults to `0`, as Amazon S3's does.

### S3Response

Methods for sending responses:

```csharp
// Send empty response
await ctx.Response.Send();

// Send string response
await ctx.Response.Send("response data");

// Send byte array response
await ctx.Response.Send(bytes);

// Send stream response
await ctx.Response.Send(contentLength, stream);

// Send error response
await ctx.Response.Send(ErrorCode.NoSuchBucket);
await ctx.Response.Send(new Error(ErrorCode.AccessDenied));

// Chunked transfer encoding
await ctx.Response.SendChunk(chunkData, isFinal);

// Set response properties before sending
ctx.Response.StatusCode = 200;
ctx.Response.ContentType = "application/json";
ctx.Response.ContentLength = data.Length;
ctx.Response.Headers.Add("X-Custom-Header", "value");
```

## Error Handling

S3Server provides comprehensive error handling with S3-compliant error codes:

```csharp
server.Object.Read = async (ctx) =>
{
    if (!ObjectExists(ctx.Request.Key))
    {
        throw new S3Exception(new Error(ErrorCode.NoSuchKey));
    }

    if (!HasPermission(ctx, ctx.Request.Key))
    {
        throw new S3Exception(new Error(ErrorCode.AccessDenied));
    }

    // ... return object
};
```

Common error codes:
- `ErrorCode.NoSuchBucket` - 404
- `ErrorCode.NoSuchKey` - 404
- `ErrorCode.AccessDenied` - 403
- `ErrorCode.BucketAlreadyExists` - 409
- `ErrorCode.BucketNotEmpty` - 409
- `ErrorCode.EntityTooLarge` - 400
- `ErrorCode.InvalidBucketName` - 400
- `ErrorCode.InternalError` - 500
- `ErrorCode.SignatureDoesNotMatch` - 403

See `S3Objects/ErrorCode.cs` for the complete list of 60+ error codes.

**Any Amazon S3 error.** To send a code S3Server does not list, give the code, status and message; the response carries `RequestId` and `HostId` as usual:

```csharp
throw new S3Exception(new Error("SlowDown", 503, "Please reduce your request rate."));

// Or override a listed code's wire code or status
Error e = new Error(ErrorCode.InvalidRequest);
e.CustomCode = "InvalidObjectState";
e.HttpStatusCode = 403;
throw new S3Exception(e);
```

`Error.WireCode` is the code as sent. `ErrorCode.NoSuchTagSetError` is sent as Amazon S3's `NoSuchTagSet`.

Default messages are Amazon S3's, word for word, including where Amazon S3 ends a message without a period (for example `MalformedXML`: "The XML you provided was not well-formed or did not validate against our published schema", `NoSuchBucket`: "The specified bucket does not exist", `AccessDenied`: "Access Denied"). An empty XML body is refused before it is parsed: `400 MissingRequestBodyError` ("Request Body is empty"), or `400 InvalidRequest` ("You must specify at least one part") for CompleteMultipartUpload.

An exception other than `S3Exception` thrown by a callback or hook is answered `500 InternalError` and logged through `Settings.Logger` with the exception (see [Logging](#logging)), unless reading the request body failed first, in which case the body's error is sent (`IncompleteBody`, `EntityTooLarge`, `XAmzContentSHA256Mismatch`).

### Conditional Requests (304 Not Modified)

S3Server parses `If-Match`, `If-None-Match`, `If-Modified-Since`, and `If-Unmodified-Since` into `ctx.Request`. Your callback decides whether each condition holds, because only it knows the object's ETag and modification time. To answer `304 Not Modified`, add the `ETag` (and optionally `Last-Modified`) headers and throw `NotModified`. The response is sent with headers only, with no body and no `Content-Type`, as Amazon S3 does:

```csharp
server.Object.Read = async (ctx) =>
{
    ObjectMetadata md = GetMetadata(ctx.Request.Key);
    ctx.Response.Headers.Add("ETag", md.ETag);

    if (ctx.Request.IfNoneMatch != null && ctx.Request.IfNoneMatch.Contains(md.ETag))
        throw new S3Exception(new Error(ErrorCode.NotModified));

    // ... return object
};
```

A failed `If-Match` or `If-Unmodified-Since` should throw `PreconditionFailed` (412).

### Response Format

S3Server shapes response bodies the way Amazon S3 does, so callbacks can return plain models:

- **Namespace.** Response bodies are serialized in the Amazon S3 namespace (`http://s3.amazonaws.com/doc/2006-03-01/`). A top-level `Error` has no namespace, and `BucketLoggingStatus` uses `http://doc.s3.amazonaws.com/2006-03-01`. Request bodies are accepted with or without a namespace.
- **Timestamps.** `LastModified`, `Initiated`, `CreationDate`, and `RetainUntilDate` are written in UTC with exactly three fractional digits (`2026-01-02T03:04:05.000Z`).
- **ListObjects v1 and v2.** A v1 response always has `Marker` (empty when not set) and never `KeyCount`, `ContinuationToken`, `StartAfter`, or `NextContinuationToken`. A v2 response never has `Marker` or `NextMarker`, and omits `Owner` from each object unless the request set `fetch-owner=true`.
- **`encoding-type=url`.** When a listing request asks for it (the AWS CLI and boto3 always do), S3Server URL-encodes `Key`, `Prefix`, `Delimiter`, `Marker`, `NextMarker`, `StartAfter`, `KeyMarker`, and `NextKeyMarker` the way Amazon S3 does, and sets `EncodingType` to `url`. If a callback already set `EncodingType` on its result, S3Server assumes the callback encoded the values itself and leaves them alone.
- **DeleteObjects quiet mode.** When the request sets `<Quiet>true</Quiet>`, `Deleted` entries are omitted and only errors are returned.
- **Error details.** `Error` carries `ArgumentName`, `ArgumentValue`, `Condition`, `RangeRequested`, `ActualObjectSize`, `UploadId`, and `BucketName`, each written only when set. S3Server fills `Key` for `NoSuchKey`, `BucketName` for `NoSuchBucket`, `UploadId` for `NoSuchUpload`, and `RangeRequested` for `InvalidRange` from the request. Set `Condition` (for example `If-Match`) when throwing `PreconditionFailed`.
- **HEAD errors.** An error response to `HEAD` has a status and headers but no body.
- **Headers.** Responses carry no request-only or CORS headers by default; see `PreserveWebserverDefaultHeaders` and `EmitCorsHeaders`. `Connection: close` is sent only when the webserver's keep-alive is disabled (`WebserverSettings.IO.EnableKeepAlive`, which is off by default).

Serializing a model directly with `SerializationHelper.SerializeXml` (outside a request) keeps the model's own shape: nothing is omitted or encoded based on a request.

## Client Configuration

Use the AWS SDK to connect to your S3Server instance:

```csharp
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;

BasicAWSCredentials cred = new BasicAWSCredentials("access-key", "secret-key");

AmazonS3Config config = new AmazonS3Config
{
    ServiceURL = "http://localhost:8000/",

    // Use path-style URLs (bucket in path, not hostname)
    ForcePathStyle = true,

    // Or use virtual-hosted-style URLs
    // ForcePathStyle = false,

    UseHttp = true,

    // Optional: Set region
    AuthenticationRegion = "us-west-1"
};

IAmazonS3 client = new AmazonS3Client(cred, config);

// Use client
await client.PutBucketAsync("my-bucket");
await client.PutObjectAsync(new PutObjectRequest
{
    BucketName = "my-bucket",
    Key = "test.txt",
    ContentBody = "Hello, S3!"
});
```

## Advanced Topics

### Chunked Transfer Encoding

A request body can carry two chunk layers, separately or nested:

- HTTP/1.1 `Transfer-Encoding: chunked` (`ctx.Request.TransferChunked`). S3Server removes this framing: `ctx.Request.Data` is the entity body, so a callback that just reads `Data` works unchanged.
- `aws-chunked` (`ctx.Request.AwsChunked`), sent by AWS SDKs for streaming SigV4 (`STREAMING-AWS4-HMAC-SHA256-PAYLOAD`) and for uploads with a trailing checksum (`STREAMING-UNSIGNED-PAYLOAD-TRAILER`), with or without `Transfer-Encoding: chunked` around it. `Data` holds the aws-chunked frames; `ReadChunk` decodes them, and after the final chunk `ctx.Request.Trailers` holds the trailing headers (for example `x-amz-checksum-crc32`). `DataAsBytes` and `DataAsString` return the decoded body (and fill `Trailers`), for small bodies such as XML documents.

S3Server verifies the seed signature (the `Authorization` header) of a `STREAMING-AWS4-HMAC-SHA256-PAYLOAD` or `STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER` request, but it has no chunk signature verifier: the `chunk-signature` of each frame, the `x-amz-trailer-signature`, and trailing checksums are not verified anywhere, neither in `ReadChunk` nor in `DataAsBytes`/`DataAsString`, so not for the XML bodies S3Server decodes before calling a callback (ACL, ownership controls, lifecycle, tagging, versioning, DeleteObjects, CompleteMultipartUpload, and the others). An application that must verify them reads the frames with `ReadChunk` and checks each `Chunk.Metadata` (`chunk-signature=...`) and the `Trailers` itself.

`ctx.Request.Chunked` is true when either layer is present. `ReadChunk` returns the chunks of the innermost layer, so the same loop handles every case; the stored size is `ctx.Request.DecodedContentLength` when the client sent it:

```csharp
server.Object.Write = async (ctx) =>
{
    using (FileStream fs = File.Create(PathFor(ctx.Request.Bucket, ctx.Request.Key)))
    {
        if (ctx.Request.Chunked)
        {
            while (true)
            {
                Chunk chunk = await ctx.Request.ReadChunk();
                if (chunk.Length > 0) await fs.WriteAsync(chunk.Data, 0, chunk.Length);
                if (chunk.IsFinal) break;
            }
        }
        else
        {
            await ctx.Request.Data.CopyToAsync(fs);
        }
    }
};
```

S3Server does not dispose `ctx.Request.Data`; the connection owns it. A body read to its end lets the connection be reused. A body that ends early (the client closed the connection, or a chunk is malformed) is answered `400 IncompleteBody`, and a `Transfer-Encoding: chunked` body without a decoded length that exceeds `OperationLimits.MaxPutObjectSize` is answered `400 EntityTooLarge` with `MaxSizeAllowed` (S3Server stops reading at the limit and leaves the rest of the body unread, so the full size is not known and `ProposedSize` is omitted).

### Multipart Upload Implementation

```csharp
// 1. Initiate
server.Object.CreateMultipartUpload = async (ctx) =>
{
    string uploadId = Guid.NewGuid().ToString();

    // Store upload metadata
    StoreUploadMetadata(ctx.Request.Bucket, ctx.Request.Key, uploadId);

    return new InitiateMultipartUploadResult(
        ctx.Request.Bucket,
        ctx.Request.Key,
        uploadId
    );
};

// 2. Upload parts
server.Object.UploadPart = async (ctx) =>
{
    string uploadId = ctx.Request.UploadId;
    int partNumber = ctx.Request.PartNumber;

    // Store part data
    StorePart(uploadId, partNumber, ctx.Request.DataAsBytes);

    // Set ETag header for part
    string etag = CalculateETag(ctx.Request.DataAsBytes);
    ctx.Response.Headers.Add("ETag", etag);
};

// 3. Complete
server.Object.CompleteMultipartUpload = async (ctx, request) =>
{
    // Combine parts in order
    byte[] finalData = CombineParts(ctx.Request.UploadId, request.Parts);

    // Save final object
    SaveObject(ctx.Request.Bucket, ctx.Request.Key, finalData);

    // Clean up parts
    CleanupUpload(ctx.Request.UploadId);

    return new CompleteMultipartUploadResult
    {
        Location = $"http://localhost:8000/{ctx.Request.Bucket}/{ctx.Request.Key}",
        Bucket = ctx.Request.Bucket,
        Key = ctx.Request.Key,
        ETag = CalculateETag(finalData)
    };
};
```

**Checksums.** The multipart models carry what Amazon S3 returns, so an application can answer with full checksum information:

- `CreateMultipartUpload`: `ctx.Request.ChecksumAlgorithm` and `ChecksumType` hold the `x-amz-checksum-algorithm` and `x-amz-checksum-type` request headers; set `InitiateMultipartUploadResult.ChecksumAlgorithm` and `ChecksumType` to send them back as response headers, as Amazon S3 does.
- `CompleteMultipartUpload`: each request `Part` has `ChecksumCRC32`, `ChecksumCRC32C`, `ChecksumCRC64NVME`, `ChecksumSHA1`, and `ChecksumSHA256`; `ctx.Request.ChecksumType` holds `x-amz-checksum-type`. `CompleteMultipartUploadResult` has the same five checksums and `ChecksumType`.
- `ListParts`: `ListPartsResult.ChecksumAlgorithm` (with `IncludeChecksumAlgorithm`), `ChecksumType`, and each `Part`'s checksums, including `ChecksumCRC64NVME`.
- `ListMultipartUploads`: each `Upload` has `ChecksumAlgorithm` (with `IncludeChecksumAlgorithm`) and `ChecksumType`.

`ChecksumAlgorithmEnum` includes `CRC64NVME`. Unset checksums and checksum types are omitted from the XML.

### Archived Object Restore

```csharp
server.Object.Restore = async (ctx, request) =>
{
    // Start restore work in your backend, or extend an existing restore window.
    bool alreadyRestored = TryExtendRestoreWindow(
        ctx.Request.Bucket,
        ctx.Request.Key,
        request.Days.Value,
        request.EffectiveTier);

    return new RestoreObjectResult
    {
        AlreadyRestored = alreadyRestored
    };
};

server.Object.Exists = async (ctx) =>
{
    return new ObjectMetadata(ctx.Request.Key, DateTime.UtcNow, "etag", 123, new Owner("admin", "Administrator"), StorageClassEnum.GLACIER)
    {
        ContentType = "application/octet-stream",
        RestoreStatus = new RestoreStatus
        {
            OngoingRequest = false,
            ExpiryDate = DateTime.UtcNow.AddDays(7)
        }
    };
};

server.Object.Read = async (ctx) =>
{
    if (!IsRestored(ctx.Request.Bucket, ctx.Request.Key))
        throw new S3Exception(new Error(ErrorCode.InvalidObjectState));

    return new S3Object(ctx.Request.Key, "1", true, DateTime.UtcNow, "etag", 5, new Owner("admin", "Administrator"), "hello", "text/plain", StorageClassEnum.GLACIER)
    {
        RestoreStatus = new RestoreStatus
        {
            OngoingRequest = false,
            ExpiryDate = DateTime.UtcNow.AddDays(7)
        }
    };
};
```

S3Server routes `POST ?restore`, returns `202 Accepted` for a newly initiated restore, `200 OK` when your callback reports an already-restored object, and surfaces restore state through the `x-amz-restore` header on `HEAD` and `GET`.

### Operation Limits

Control maximum upload sizes:

```csharp
settings.OperationLimits = new OperationLimitsSettings
{
    // Maximum size for single PutObject (default 128 MiB; Amazon S3 allows 5 GiB)
    MaxPutObjectSize = 5368709120
};
```

When exceeded, S3Server automatically returns `EntityTooLarge` error, with `ProposedSize` (the declared size) and `MaxSizeAllowed` when the size is declared by `Content-Length` or `x-amz-decoded-content-length`, and with `MaxSizeAllowed` only for a `Transfer-Encoding: chunked` body that declares no size. The messages are Amazon S3's: "Your proposed upload exceeds the maximum allowed size" and "Your proposed upload is smaller than the minimum allowed size".

**Note:** Multipart upload parts are not subject to this limit individually.

**Early refusals and unread bodies.** When a response is sent before an HTTP/1.1 request's body was read (an `EntityTooLarge` on the declared size, a refused signature, a POST over its policy's `content-length-range`, `RejectChunkedTransferEncoding`, or a hook or callback that answers without reading), the webserver closes the connection afterward. Closing a socket with unread bytes makes the operating system send a TCP reset, and a client still writing its body (.NET `HttpClient`, the AWS SDKs, curl) reports a connection reset instead of the error. So before sending, S3Server reads and discards the rest of the body, up to `UnreadBodyDrainMaxBytes` (default 64 MiB) or `UnreadBodyDrainTimeoutMs` (default 5000), whichever comes first; a client whose remaining body is larger may still see a reset. Set either to 0 to disable draining. HTTP/2 and HTTP/3 requests are not drained (only the request's stream is reset). A chunked body the application read through `ctx.Http.Request` directly is left alone.

```csharp
settings.OperationLimits.UnreadBodyDrainMaxBytes = 64L * 1024 * 1024;
settings.OperationLimits.UnreadBodyDrainTimeoutMs = 5000;
```

### Browser-Based POST Uploads

HTML forms and presigned POSTs (boto3 `generate_presigned_post`, the JavaScript SDK's `createPresignedPost`) send `POST /bucket` with a `multipart/form-data` body. S3Server reads the fields before the file part (limited to `OperationLimits.MaxPostFormFieldsSize`, 20 KB by default), sets `Key`, verifies the policy signature and its SigV4 credential scope and `x-amz-date` when signatures are enabled, and calls `Object.Post` with the file part as a stream:

```csharp
server.Object.Post = async (ctx) =>
{
    // The signature is verified; the policy's conditions are the application's to enforce.
    // Conditions are checked after ${filename} substitution, as Amazon S3 does.
    Error denied = ctx.Request.PostPolicy?.Evaluate(ctx.Request.PostFieldsResolved, ctx.Request.Bucket);
    if (denied != null) throw new S3Exception(denied);

    using (FileStream fs = File.Create(PathFor(ctx.Request.Bucket, ctx.Request.Key)))
        await ctx.Request.PostFile.CopyToAsync(fs);

    return new PostObjectResult { ETag = "\"" + ComputeMd5(ctx.Request.Bucket, ctx.Request.Key) + "\"" };
};
```

The response follows Amazon S3: `success_action_redirect` gives `303` to that URL with `bucket`, `key`, and `etag` added; `success_action_status` `200` or `201` (with a `PostResponse` body) is honored; anything else is `204`.

`${filename}` is replaced, in every field, by the base name of the chosen file (`PostFileBaseName`: the part after the last `/` or `\`, so a browser's `C:\fakepath\a.txt` gives `a.txt`). `PostFields` keeps the values as sent; `PostFieldsResolved` has the substituted values, which Amazon S3 checks the policy's conditions against and stores (`Content-Disposition`, `x-amz-meta-*`, `success_action_redirect`). A form without a `Content-Type` field is stored by Amazon S3 as `binary/octet-stream`. The policy's `content-length-range` is enforced while `PostFile` is read: past the maximum the read fails with `400 EntityTooLarge` (`ProposedSize`, `MaxSizeAllowed`), and a file that ends below the minimum with `400 EntityTooSmall` (`ProposedSize`, `MinSizeAllowed`). To report `ProposedSize`, the file's size, as Amazon S3 does, S3Server reads and discards the rest of an oversized file part, up to `OperationLimits.MaxPutObjectSize` (the most it reads for any file); a file larger than that is answered without `ProposedSize`, and the rest of the body is left unread. A condition with an operator other than `eq`, `starts-with`, or `content-length-range`, or an object condition without exactly one property, is refused with `400 InvalidPolicyDocument` when the policy is decoded ("Invalid Policy: Invalid Condition: unknown operation '...'." and "Invalid Policy: Invalid Simple-Condition: Simple-Conditions must have exactly one property specified."). A SigV4 form's credential problems are `400 InvalidArgument`, as on Amazon S3; a credential naming another service is `incorrect service "ec2". This endpoint belongs to "s3".`, without the "Error parsing the X-Amz-Credential parameter;" prefix a presigned URL's message has.

## Known Limitations

- **Payload hashes without signatures**: a signed `x-amz-content-sha256` body hash is verified only when `EnableSignatures` is `true`, and only when the callback reads the body to its end (see [AWS Signature Validation](#aws-signature-validation)); a header-signed request without `x-amz-content-sha256` is buffered in memory to verify its signature
- **Chunk signature validation**: S3Server has no chunk signature verifier. The per-chunk signatures of `STREAMING-AWS4-HMAC-SHA256-PAYLOAD[-TRAILER]` bodies and the trailer signature are not verified anywhere (the request's seed signature is), including the XML bodies S3Server decodes for callbacks; aws-chunked trailer checksums are exposed in `Trailers` but not verified
- **Plain `Transfer-Encoding: chunked`** without aws-chunked is accepted by default; set `RejectChunkedTransferEncoding` to answer PutObject and UploadPart with Amazon S3's `501 NotImplemented`
- **Lifecycle rules are not enforced**: S3Server parses and validates lifecycle configurations; expiring objects is left to the application
- **Canned ACL values** (`x-amz-acl`) are passed to the callback without checking them against Amazon S3's list
- **POST uploads**: a second file part is not detected, and a signed form without a policy is answered `403 AccessDenied` (Amazon S3 answers `500`)
- **Subresources with no callback** on an object write or delete (for example `PUT /bucket/key?cors`) are answered `501` or reach `DefaultRequestHandler`; Amazon S3 applies them to the bucket
- **Behavior that depends on stored data is left to callbacks**: for example, which part a `partNumber` read returns, versioning semantics, and bucket CORS configurations

The following S3 operations are not exposed through callbacks (may be added in future releases):

**Bucket operations:**
- Accelerate, Analytics, CORS, Encryption, Inventory, Notification, Object lock configuration, Policy status, Public access block, Metrics, Payment, Policy, Replication

**Object operations:**
- Torrent

## Examples and Testing

Comprehensive examples are available in the repository:

- **`Test.Server`**: Complete server implementation with all callbacks
- **`Test.Client`**: S3 client examples using AWS SDK
- **`Test.RequestStyle`**: Manual path-style vs virtual-hosted-style URL example harness
- **`Test.SignatureValidation`**: Manual AWS Signature V4 and V2 validation example harness
- **`Test.Automated`**: Touchstone console runner over the shared suites
- **`Test.Shared`**: Touchstone descriptor source of truth for automated, xUnit, and NUnit tests, including parser/routing, compatibility, adversarial, fuzz, lifecycle, and signature coverage
- **`Test.Xunit`**: xUnit test project using `Touchstone.XunitAdapter`
- **`Test.Nunit`**: NUnit test project using `Touchstone.NunitAdapter`
- **`Test.Compatibility`**: Runs the Amazon S3 compatibility scenarios against S3Server or Amazon S3, or hosts the reference server for external clients

Run the test server (requires admin on Windows for wildcard listeners):

```bash
dotnet run --project src/Test.Server/Test.Server.csproj
```

Run the shared automated suite through each supported runner:

```bash
dotnet run --project src/Test.Automated/Test.Automated.csproj --framework net8.0
dotnet run --project src/Test.Automated/Test.Automated.csproj --framework net10.0
dotnet test src/Test.Xunit/Test.Xunit.csproj
dotnet test src/Test.Nunit/Test.Nunit.csproj
```

The xUnit and NUnit adapter projects execute these socket-bound integration descriptors serially to avoid local listener port races.

### Amazon S3 Compatibility Tests

The `Compatibility` suite runs wire-level scenarios (ranges, `HEAD` ranges, parameter validation, listing shapes and pagination, `encoding-type=url`, conditional requests, response headers, CopyObject, multipart uploads including UploadPartCopy, DeleteObjects, ACLs, and error bodies). They are sent as raw SigV4-signed requests to S3Server running `Test.Shared.Compatibility.ReferenceS3Backend`, an in-memory backend, with signature validation enabled. Every expectation was recorded from Amazon S3, and `Test.Compatibility` can send the same scenarios to Amazon S3 to confirm they still hold:

```bash
# Against S3Server with the reference backend
dotnet run --project src/Test.Compatibility/Test.Compatibility.csproj -- --target local

# Against Amazon S3 (credentials are read from the environment, never from arguments)
export S3COMPAT_ACCESS_KEY=...
export S3COMPAT_SECRET_KEY=...
dotnet run --project src/Test.Compatibility/Test.Compatibility.csproj -- --target s3 --bucket my-bucket --region us-west-1

# Also run the bucket-configuration scenarios, in a scratch bucket the run creates and deletes (never in my-bucket)
dotnet run --project src/Test.Compatibility/Test.Compatibility.csproj -- --target s3 --bucket my-bucket --region us-west-1 --allow-bucket-config-writes

# Host the reference server for external clients (AWS CLI, boto3, MinIO client)
dotnet run --project src/Test.Compatibility/Test.Compatibility.csproj -- --serve 8000 --bucket compat-bucket
```

Against Amazon S3, the scenarios create objects only under a unique `s3server-compat-*` prefix and delete only that prefix afterward. They never change the settings of the bucket you name or touch other objects in it.

#### Bucket-configuration guard

Some scenarios send bucket-level writes: a `PUT` or `DELETE` on the bucket itself, which covers CreateBucket, DeleteBucket, and bucket configuration such as `?versioning`, `?acl`, `?ownershipControls`, `?lifecycle`, `?cors`, `?policy`, `?tagging`, and `?encryption`. Some of these changes cannot be undone; versioning, once enabled, can only be suspended. So:

- With `--target s3` these scenarios are printed as `SKIPPED` with the reason, unless you pass `--allow-bucket-config-writes`. Skipped scenarios are not counted as passes; the summary line reports them separately, and they do not fail the run.
- With `--allow-bucket-config-writes`, they still never run against the `--bucket` you name. The run creates a bucket with a unique `s3server-compat-cfg-*` name in the same region, runs the group there, then deletes every object version, delete marker, and incomplete upload in it and deletes the bucket, also when a scenario fails. If the bucket cannot be created (for example, the credentials lack `s3:CreateBucket`), the group is printed as `SKIPPED` with the error. If it cannot be deleted, the run reports a failure naming the bucket so you can delete it by hand.
- With `--target local` (and in the `Compatibility` suite in CI) the group always runs, in a scratch bucket on the reference server.
- `CompatTarget` refuses to send any bucket-level `PUT` or `DELETE`, or a bucket `POST` other than DeleteObjects (`?delete`) and form uploads, to a bucket the run did not create. A future scenario that writes bucket configuration outside the guarded group fails locally instead of reaching a real bucket.

Scenarios that touch bucket configuration (all in the `BucketConfiguration` group in `CompatibilityScenarios.cs`):

| Scenario | Request |
|---|---|
| PutBucketVersioning with no Status is 400 IllegalVersioningConfigurationException | `PUT /{bucket}?versioning` (refused by Amazon S3) |
| PutBucketVersioning with Status Disabled is 400 MalformedXML | `PUT /{bucket}?versioning` (refused by Amazon S3) |

Other scenarios only read bucket configuration (`GET ?versioning`, `GET ?lifecycle`, `ListBuckets`) or write objects under the prefix (object `?acl` and `?tagging`, DeleteObjects, POST form uploads), and run against the bucket you name.

Collect coverage for the library with the shared runsettings file:

```bash
dotnet test src/Test.Xunit/Test.Xunit.csproj --settings coverage.runsettings --collect:"XPlat Code Coverage"
dotnet test src/Test.Nunit/Test.Nunit.csproj --settings coverage.runsettings --collect:"XPlat Code Coverage"
```

## Building from Source

```bash
# Build solution
dotnet build src/S3Server.sln

# Build specific configuration
dotnet build src/S3Server.sln -c Release

# Pack NuGet package
dotnet pack src/S3Server/S3Server.csproj -c Release
```

## Dependencies

- **Watson** (8.0.4): HTTP server framework (supports HTTP/1.1, HTTP/2, and HTTP/3)
- **AWSSignatureGenerator** (1.1.0): AWS Signature V4 validation, streaming signature support, and legacy S3 Signature V2 helpers
- **PrettyId** (2.0.1): Request ID generation
- **System.Diagnostics.DiagnosticSource** (10.0.12, `netstandard2.1` only): `Meter` and `ActivitySource` for telemetry (inbox on `net8.0` and `net10.0`)
- **Touchstone** (0.2.0): Shared test descriptors and console/xUnit/NUnit test runners

## Resources

- **Documentation**: [Amazon S3 REST API Reference](https://docs.aws.amazon.com/AmazonS3/latest/API/Welcome.html)
- **Complete Example**: [Less3 - Production S3 Server](https://github.com/jchristn/less3)
- **NuGet Package**: [S3Server on NuGet](https://www.nuget.org/packages/S3Server/)

## Feedback and Enhancements

Have a feature request or found an issue? Please [file an issue on GitHub](https://github.com/jchristn/s3server/issues)!

## Version History

Refer to [CHANGELOG.md](CHANGELOG.md) for version history and release notes.

## New in v8.6.0

- The `x-amz-*` query parameters of a Signature Version 4 presigned URL are request headers, as on Amazon S3 (`ApplyPresignedQueryHeaders`, default `true`); malformed `Authorization` headers are `400`, not `500`; Signature Version 2 bucket requests from botocore (boto3, the AWS CLI) verify. See [CHANGELOG.md](CHANGELOG.md)

## New in v8.5.1

- A signed payload is verified on the read that reaches its `Content-Length`, so a callback that reads exactly the declared length and stops is verified too. See [CHANGELOG.md](CHANGELOG.md)

## New in v8.5.0

- Signed payloads are verified while the body streams (`XAmzContentSHA256Mismatch` at the end of `Data`, `DataAsBytes`, or `ReadChunk`), so signed bodies over 2 GiB work; an invalid `x-amz-content-sha256` is `400 InvalidArgument`; every `500` is logged through `Settings.Logger`; early refusals drain the unread body (`OperationLimits.UnreadBodyDrainMaxBytes`, `UnreadBodyDrainTimeoutMs`) so clients receive the error instead of a reset; default messages without Amazon S3's trailing periods; empty XML bodies are `400`, not `500`. See [CHANGELOG.md](CHANGELOG.md)

## New in v8.4.0

- CRC64NVME and `ChecksumType` in the multipart models (`CompleteMultipartUploadResult`, `Part`, `ListPartsResult`, `Upload`), `x-amz-checksum-algorithm` and `x-amz-checksum-type` on CreateMultipartUpload, ACL grantees written with `xsi:type` as Amazon S3 writes them, `IllegalVersioningConfigurationException` for a versioning body without `Status`, `ProposedSize` on `EntityTooLarge`, and Amazon S3's POST and size-limit messages. See [CHANGELOG.md](CHANGELOG.md)

## New in v8.3.3

- `MalformedTrailerError` for aws-chunked bodies missing the trailer `x-amz-trailer` names; Amazon S3's `InvalidPart` message; `X-Amz-Expires=0` is `403` expired; POST credential errors are `400 InvalidArgument`, a POST `x-amz-date` may differ from the scope date, two-property object conditions are refused, and conditions are checked after `${filename}` substitution. See [CHANGELOG.md](CHANGELOG.md)

## New in v8.3.2

- The 8.3.0 and 8.3.1 packages on nuget.org held 8.2.1 binaries; 8.3.2 is the first package with the 8.3.0 and 8.3.1 changes below

## New in v8.3.1

- Browser-based POST uploads: `${filename}` is the file's base name and is replaced in every field (`PostFileBaseName`, `PostFieldsResolved`); backslashes in a quoted filename are kept; every property of an object policy condition is checked; unknown condition operators are `400 InvalidPolicyDocument`; `content-length-range` is enforced while the file streams; the SigV4 credential scope and `x-amz-date` of a POST are checked as for presigned URLs. See [CHANGELOG.md](CHANGELOG.md)

## New in v8.3.0

- Bucket lifecycle callbacks (`Bucket.ReadLifecycle`, `WriteLifecycle`, `DeleteLifecycle`) with a validated `LifecycleConfiguration` model
- New error codes (`ConditionalRequestConflict`, `MalformedTrailerError`, `AccessControlListNotSupported`, `NoSuchTagSet`) and errors with any code, status and message (`new Error(code, status, message)`, `Error.CustomCode`)
- aws-chunked ACL, ownership controls and lifecycle bodies are decoded (`DataAsBytes`, `DataAsString`), and their missing or conflicting bodies and headers get Amazon S3's errors
- Amazon S3's answers for mixed authentication, malformed presigned credential scopes, and expired presigned URLs; opt-in `RejectChunkedTransferEncoding`. See [CHANGELOG.md](CHANGELOG.md)

## New in v8.2.1

- Signature Version 4 presigned URLs (`aws s3 presign`, boto3 `generate_presigned_url`, the AWS SDKs' presigners) are verified; before, they were all refused with `403 AccessDenied`. Malformed, expired, and future-dated presigned URLs get Amazon S3's errors, including the new `ErrorCode.AuthorizationQueryParametersError`; see [CHANGELOG.md](CHANGELOG.md)

## New in v8.2.0

- `Transfer-Encoding: chunked` bodies are de-framed into `Data`, aws-chunked inside them is decoded with trailers, and the request stream is no longer disposed by S3Server
- ListBuckets paging (`MaxBuckets`, `ContinuationToken`, `Prefix`, `BucketRegion`), `partNumber` part reads with `InvalidPartNumber`, ownership controls callbacks, and browser-based POST uploads (`Object.Post`)
- Subresources with no callback are never handled as plain bucket or object operations, and a bucket subresource on an object request is the bucket request
- Virtual-hosted-style matching uses the `Host` header, and the bare base domain is path-style
- SigV2 presigned URLs with `response-*` overrides and SigV4 `STREAMING-UNSIGNED-PAYLOAD-TRAILER` requests verify correctly; see [CHANGELOG.md](CHANGELOG.md)

## New in v8.1.5

- Dependency update: Watson 8.0.4, which fixes dropped HTTP/2 connections, unresponsive HTTP/3 listeners, and restarting a stopped server; see [CHANGELOG.md](CHANGELOG.md)

## New in v8.1.4

- Dependency update: Watson 8.0.2, including security updates to `System.Text.Json`. If you set `PreserveWebserverDefaultHeaders`, note that Watson 8 has only CORS headers by default; see [CHANGELOG.md](CHANGELOG.md)

## New in v8.1.3

- Fix: the stream returned by `Object.Read` and `Object.ReadRange` is always disposed once the request ends, including for zero-byte objects, client disconnects, failed sends, and rejected ranges. Callbacks can rely on disposal to release locks and file handles

## New in v8.1.1

- Dependency refresh: Watson 7.2.2, System.Diagnostics.DiagnosticSource 10.0.12 (`netstandard2.1` only), and updated test tooling. No public API or behavior changes

## New in v8.1.0

- Built-in observability: metrics and traces on a `Meter` and `ActivitySource` named `S3Server`, configured with `S3ServerSettings.Telemetry`. Covers S3 operations, pipeline stages, application callbacks, signature validation outcomes, errors by type and stage, object sizes, lifecycle, and build and config gauges
- Spans nest under Watson's per-request server span and join an inbound W3C `traceparent`
- Grafana dashboard in `assets/grafana/s3server.json`, and [TELEMETRY.md](TELEMETRY.md) documenting every telemetry point
- No public API is removed or changed; no exporter dependency is added

## New in v8.0.1

- ListObjectVersions delete markers contain exactly `Key`, `VersionId`, `IsLatest`, `LastModified`, and `Owner`, with no `xsi:nil` `ETag` and no `StorageClass`
- DeleteObjects per-key errors are written as `Key`, `VersionId`, `Code`, `Message`, while standalone error bodies still start with `Code`
- No public API is removed or changed. See [CHANGELOG.md](CHANGELOG.md) for details

## New in v8.0.0

This major release makes S3Server's responses match Amazon S3 in the details that 7.4.0 left out. Each behavior was checked against Amazon S3, and the new `Compatibility` suite enforces it. See [CHANGELOG.md](CHANGELOG.md) for breaking changes and migration notes.

- Querystring parameters are validated only by the operations that use them, with Amazon S3's exact errors (`ArgumentName`, `ArgumentValue`, and messages). `partNumber` must be 1 to 10000, and `encoding-type` must be `url`
- `encoding-type=url` listings are URL-encoded automatically, and ListObjects v1 and v2 responses take their exact Amazon S3 shapes
- `HEAD` honors `Range`, unsatisfiable ranges return `416` with `RangeRequested` and `ActualObjectSize`, and a suffix range on an empty object returns `200`
- Error bodies carry Amazon S3's detail elements, and errors on `HEAD` have no body
- Timestamps are written with millisecond precision, as Amazon S3 does
- DeleteObjects honors `Quiet`, and malformed ACL bodies return `MalformedACLError`
- CORS and `Accept-Charset` headers are no longer sent by default (`EmitCorsHeaders` restores CORS for browser clients), and `Connection: close` follows the keep-alive setting
- New `S3Request` properties: `KeyMarker`, `VersionIdMarker`, `UploadIdMarker`, `MaxUploads`, `EncodingType`, and `ValidationError`
- New compatibility test tooling: the `Compatibility` suite and the `Test.Compatibility` runner

## New in v7.4.0

This release fixes security, data integrity, and protocol accuracy problems found while building Less3's S3 compatibility suite. Some existing behavior changes; see [CHANGELOG.md](CHANGELOG.md) for details and opt-out settings.

- `AuthenticatedRequestHandler` runs after signature validation. `ValidateSignaturesBeforePreRequestHandler` moves validation ahead of `PreRequestHandler`, which by default sees unauthenticated input
- Canned ACL writes (`x-amz-acl`, `x-amz-grant-*`, empty body) reach `WriteAcl` with a `null` policy instead of failing
- Signature enforcement fails closed if `Service.GetSecretKey` is cleared after `Start()`
- Unparseable requests (for example `max-keys=-1`) return an S3 XML error instead of the webserver's HTML error page. Invalid numeric parameters return `400 InvalidArgument`
- Malformed `Range` headers are ignored and the full object is served, as Amazon S3 does. Suffix ranges (`bytes=-N`) route to `Object.ReadRange`
- CopyObject and UploadPartCopy have their own request types and callbacks (`Object.Copy`, `Object.UploadPartCopy`) and are never delivered to `Object.Write` or `Object.UploadPart` as empty uploads
- Response bodies carry the S3 XML namespace, `DeleteResult` omits nil and false values, `ListBucketResult` adds `NextMarker`, `StartAfter`, and `ContinuationToken`, and `ListVersionsResult.Entries` interleaves versions and delete markers
- `ErrorCode.NotModified` sends a bodyless `304`, and conditional request headers are parsed into typed properties
- Request-only headers (`Host`, `Accept`, `Accept-Language`, `Cache-Control`) are no longer echoed on every response

## New in v7.3.2

- Upgrades to Watson `7.1.0` and refreshes the remaining dependencies to their latest stable versions
- Fixes S3 Select request parsing: invalid `[XmlElement(IsNullable = true)]` annotations on non-nullable value-type properties of the S3 Select models caused `DeserializeXml<SelectObjectContentRequest>` to throw for every `SelectObjectContent` request; the annotations were removed
- Fixes the `S3Object.DataString` setter, which truncated multibyte UTF-8 payloads by copying the character count instead of the byte count
- Expands automated test coverage with new positive/negative unit suites for the S3 data models and `SerializationHelper` (line coverage ~86% to ~94%, branch coverage ~63% to ~79%)
- No public API surface changes

## New in v7.3.1

- Range (`206 Partial Content`) responses emit a real `Content-Range` total (`bytes start-end/total`) when the `Object.ReadRange` callback sets the new `S3Object.TotalSize` to the full object size
- Fixes ranged/multipart download clients such as the AWS CLI (`aws s3 cp` of large objects), which cannot parse the previous `bytes start-end/*` total
- Backward compatible: when `TotalSize` is not set, the `Content-Range` total remains `*` as before

## New in v7.3.0

- Adds `Service.IsAnonymousRequestAllowed` for opt-in unsigned anonymous access when `EnableSignatures` is true
- Supports public-read/public-write-style compatibility while keeping unsigned requests rejected by default
- Keeps invalid signed requests fail-closed; requests with authorization or signed URL material do not fall back to anonymous access
- Adds signature validation coverage for allowed anonymous reads/writes, denied anonymous requests, invalid signed requests, and V4 presigned URL material

## New in v7.2.0

- Adds opt-in legacy AWS Signature V2 validation behind `S3ServerSettings.EnableSignatureV2`
- Validates V2 `Authorization: AWS ...` headers and V2 signed URLs with `AWSAccessKeyId`, `Expires`, and `Signature`
- Keeps V2 disabled by default while preserving existing V4 validation behavior
- Adds canonical AWS Signature V2 fixture tests, V2 positive/negative request tests, and virtual-hosted-style request coverage
- Uses fixed-time comparison for V2 signature checks
- Serializes xUnit and NUnit adapter execution for socket-bound shared descriptors

## New in v7.1.2

- Exposes each shared Touchstone scenario as a first-class descriptor across console, xUnit, and NUnit runners
- Adds parser/routing, protocol compatibility, adversarial, deterministic fuzz, lifecycle/concurrency, and deeper signature coverage
- Hardens S3 query parsing for common camel-case aliases used by V2 signed URLs and multipart requests
- Includes S3 request identifiers in XML error responses sent through `S3Response.Send(Error)`
- Adds `coverage.runsettings` for XPlat Code Coverage collection

## New in v7.1.1

- Updated `AWSSignatureGenerator` to 1.1.0
- Migrated shared tests to Touchstone descriptors consumed by console, xUnit, and NUnit runners
- Added `Test.Nunit`
- Added stricter negative signature and restore-body coverage
- Added [archive/V2_SIGNATURES.md](archive/V2_SIGNATURES.md) with the end-to-end plan for V2 header and signed URL validation

## New in v7.1.0

- Added `Object.Restore` callback support for `POST ?restore`
- Added typed restore request/result/status models
- `S3Object` and `ObjectMetadata` now emit `x-amz-restore` when `RestoreStatus` is supplied
- Added restore coverage in automated, compliance, xUnit, and signature validation tests

## New in v7.0.5

- Watson 7.0.9 dependency update
- Fix UriFormatException when server is bound to wildcard hostname (`*`, `+`, `0.0.0.0`)
- Signature validation fail-closed, range 206, unwired ops return 501
- Updated to Watson 7.0 (Watson.Lite removed; Watson now handles all transport modes natively)
- Target frameworks updated to .NET 8.0 and .NET 10.0 (dropped netstandard2.0, netstandard2.1, net6.0)
- Updated to AWSSignatureGenerator 1.0.12 with streaming signature validation (AWSSDK 4.x compatible)
- Updated to PrettyId 2.0.1
- AWS Signature V4 validation now supports streaming signatures (`STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER`)
- `MaxPutObjectSize` check uses `X-Amz-Decoded-Content-Length` when aws-chunked encoding is in use
- Removed `UseTcpServer` setting (Watson 7.0 uses TCP natively)
- Added comprehensive test infrastructure (Test.Shared, Test.Xunit)
- Added signature validation test coverage using real AWSSDK 4.x client calls
- Added S3 compliance test suite

## New in v6.0.x

- Breaking changes with dependency updates
- Moved usings inside namespaces to reduce collisions
- Moved from `new byte[0]` to `Array.Empty<byte>()`
- Size limits for `ObjectWrite` (e.g. `PutObject`), returns `EntityTooLarge` if exceeded
- Boolean for enabling or disabling signature validation
- **Added multipart upload support** (CreateMultipartUpload, UploadPart, CompleteMultipartUpload, AbortMultipartUpload, ReadParts)
- **Added S3 Select API support** (SelectContent)
- Added BucketReadMultipartUploads callback
- Added ObjectDeleteAcl callback
- Added `UseTcpServer` setting: when true, uses WatsonWebserver.Lite (TCP-based) instead of WatsonWebserver (http.sys-based)

## License

MIT License - see LICENSE file for details
