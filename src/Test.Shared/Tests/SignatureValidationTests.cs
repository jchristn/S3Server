namespace Test.Shared.Tests
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon;
    using Amazon.Runtime;
    using Amazon.S3;
    using Amazon.S3.Model;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Signature validation tests.
    /// These tests run against a server instance with EnableSignatures = true.
    /// Tests use the AWSSDK 4.x S3 client which sends streaming V4 signatures.
    /// </summary>
    public static class SignatureValidationTests
    {
        /// <summary>
        /// Run all signature validation tests.
        /// </summary>
        /// <param name="runner">Test runner.</param>
        /// <param name="server">S3 test server with signatures enabled.</param>
        /// <param name="token">Cancellation token.</param>
        public static async Task RunAllAsync(TestRunner runner, S3TestServer server, CancellationToken token = default)
        {
            await runner.RunTestAsync("Valid signature allows ListBuckets", async (ct) =>
            {
                ListBucketsResponse response = await server.S3Client.ListBucketsAsync(new ListBucketsRequest(), ct).ConfigureAwait(false);
                AssertHelper.IsNotNull(response, "response");
                AssertHelper.StatusCodeEquals(200, (int)response.HttpStatusCode, "ListBuckets");
                AssertHelper.IsNotNull(response.Buckets, "buckets");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Valid signature allows PutObject", async (ct) =>
            {
                PutObjectRequest request = new PutObjectRequest
                {
                    BucketName = server.Bucket,
                    Key = "sig-test.txt",
                    ContentBody = "signature test content",
                    ContentType = "text/plain"
                };
                PutObjectResponse response = await server.S3Client.PutObjectAsync(request, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, (int)response.HttpStatusCode, "PutObject");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Valid signature allows GetObject", async (ct) =>
            {
                GetObjectResponse response = await server.S3Client.GetObjectAsync(new GetObjectRequest
                {
                    BucketName = server.Bucket,
                    Key = "sig-test.txt"
                }, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, (int)response.HttpStatusCode, "GetObject");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Valid signature allows HeadObject", async (ct) =>
            {
                GetObjectMetadataResponse response = await server.S3Client.GetObjectMetadataAsync(new GetObjectMetadataRequest
                {
                    BucketName = server.Bucket,
                    Key = "sig-test.txt"
                }, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, (int)response.HttpStatusCode, "HeadObject");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Valid signature allows RestoreObject", async (ct) =>
            {
                RestoreObjectResponse response = await server.S3Client.RestoreObjectAsync(new RestoreObjectRequest
                {
                    BucketName = server.Bucket,
                    Key = "archived-object.txt",
                    Days = 2
                }, ct).ConfigureAwait(false);

                AssertHelper.IsNotNull(response, "response");
                AssertHelper.StatusCodeEquals(202, (int)response.HttpStatusCode, "RestoreObject");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Valid signature allows DeleteObject", async (ct) =>
            {
                DeleteObjectResponse response = await server.S3Client.DeleteObjectAsync(new DeleteObjectRequest
                {
                    BucketName = server.Bucket,
                    Key = "sig-test.txt"
                }, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(204, (int)response.HttpStatusCode, "DeleteObject");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Valid signature allows GetBucketACL", async (ct) =>
            {
                GetACLResponse response = await server.S3Client.GetACLAsync(new GetACLRequest
                {
                    BucketName = server.Bucket
                }, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, (int)response.HttpStatusCode, "GetBucketACL");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Valid signature allows PutBucketTagging", async (ct) =>
            {
                PutBucketTaggingRequest request = new PutBucketTaggingRequest
                {
                    BucketName = server.Bucket,
                    TagSet = new List<Amazon.S3.Model.Tag>
                    {
                        new Amazon.S3.Model.Tag { Key = "SignTest", Value = "Valid" }
                    }
                };
                PutBucketTaggingResponse response = await server.S3Client.PutBucketTaggingAsync(request, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, (int)response.HttpStatusCode, "PutBucketTagging");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Valid signature allows InitiateMultipartUpload", async (ct) =>
            {
                InitiateMultipartUploadResponse response = await server.S3Client.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest
                {
                    BucketName = server.Bucket,
                    Key = "sig-multipart-test.txt",
                    ContentType = "text/plain"
                }, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, (int)response.HttpStatusCode, "InitiateMultipartUpload");
                AssertHelper.IsNotNull(response.UploadId, "UploadId");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Wrong secret key is rejected", async (ct) =>
            {
                BasicAWSCredentials wrongCreds = new BasicAWSCredentials(server.AccessKey, "WRONG_SECRET_KEY_FOR_TESTING_1234567");
                AmazonS3Config config = new AmazonS3Config
                {
                    RegionEndpoint = RegionEndpoint.USWest1,
                    ServiceURL = server.BaseUrl + "/",
                    ForcePathStyle = true,
                    UseHttp = true,
                    MaxErrorRetry = 0,
                    Timeout = TimeSpan.FromSeconds(5)
                };

                using (IAmazonS3 wrongClient = new AmazonS3Client(wrongCreds, config))
                {
                    AmazonS3Exception s3e = await CaptureAmazonS3Exception(async () =>
                    {
                        await wrongClient.ListBucketsAsync(new ListBucketsRequest(), ct).ConfigureAwait(false);
                    }).ConfigureAwait(false);

                    AssertHelper.AreEqual(HttpStatusCode.Forbidden, s3e.StatusCode, "wrong secret status");
                    AssertHelper.AreEqual("SignatureDoesNotMatch", s3e.ErrorCode, "wrong secret error code");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Unknown access key is rejected", async (ct) =>
            {
                BasicAWSCredentials unknownCreds = new BasicAWSCredentials("AKIAUNKNOWNKEYEXAMPLE", "SomeRandomSecretKeyForTestPurposes123");
                AmazonS3Config config = new AmazonS3Config
                {
                    RegionEndpoint = RegionEndpoint.USWest1,
                    ServiceURL = server.BaseUrl + "/",
                    ForcePathStyle = true,
                    UseHttp = true,
                    MaxErrorRetry = 0,
                    Timeout = TimeSpan.FromSeconds(5)
                };

                using (IAmazonS3 unknownClient = new AmazonS3Client(unknownCreds, config))
                {
                    AmazonS3Exception s3e = await CaptureAmazonS3Exception(async () =>
                    {
                        await unknownClient.ListBucketsAsync(new ListBucketsRequest(), ct).ConfigureAwait(false);
                    }).ConfigureAwait(false);

                    AssertHelper.AreEqual(HttpStatusCode.Forbidden, s3e.StatusCode, "unknown key status");
                    AssertHelper.AreEqual("AccessDenied", s3e.ErrorCode, "unknown key error code");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Unsigned request is rejected when signatures are enabled", async (ct) =>
            {
                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, server.BaseUrl + "/");
                HttpResponseMessage response = await server.HttpClient.SendAsync(request, ct).ConfigureAwait(false);

                AssertHelper.StatusCodeEquals(HttpStatusCode.Forbidden, response, "unsigned request rejection");
                string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                AssertHelper.StringContains(body, "AccessDenied", "unsigned request error body");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Unsigned anonymous object read is allowed by callback", async (ct) =>
            {
                int port = S3TestServer.GetAvailablePort();
                bool anonymousCallbackCalled = false;
                bool secretLookupCalled = false;
                bool objectReadCalled = false;

                S3ServerSettings settings = new S3ServerSettings();
                settings.Webserver.Hostname = "127.0.0.1";
                settings.Webserver.Port = port;
                settings.Webserver.Ssl.Enable = false;
                settings.EnableSignatures = true;

                using (S3Server authServer = new S3Server(settings))
                using (HttpClient client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(5);
                    client.DefaultRequestHeaders.ConnectionClose = true;

                    authServer.Service.GetSecretKey = (ctx) =>
                    {
                        secretLookupCalled = true;
                        return server.SecretKey;
                    };
                    authServer.Service.IsAnonymousRequestAllowed = async (ctx) =>
                    {
                        anonymousCallbackCalled = true;
                        AssertHelper.AreEqual(S3PermissionType.ObjectRead, ctx.Request.PermissionsRequired, "anonymous read permission");
                        return true;
                    };
                    authServer.Object.Read = async (ctx) =>
                    {
                        objectReadCalled = true;
                        return new S3ServerLibrary.S3Object(
                            ctx.Request.Key,
                            "1",
                            true,
                            DateTime.UtcNow,
                            "etag-public-read",
                            5,
                            new S3ServerLibrary.S3Objects.Owner("admin", "Administrator"),
                            "hello",
                            "text/plain");
                    };

                    authServer.Start();

                    HttpResponseMessage response = await client.GetAsync("http://127.0.0.1:" + port + "/" + server.Bucket + "/public-read.txt", ct).ConfigureAwait(false);
                    AssertHelper.StatusCodeEquals(HttpStatusCode.OK, response, "anonymous object read");
                    string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    AssertHelper.AreEqual("hello", body, "anonymous object body");
                    AssertHelper.IsTrue(anonymousCallbackCalled, "anonymous callback was called");
                    AssertHelper.IsFalse(secretLookupCalled, "secret lookup was not called for anonymous request");
                    AssertHelper.IsTrue(objectReadCalled, "object read callback was called");

                    authServer.Stop();
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Unsigned anonymous object write is allowed by callback", async (ct) =>
            {
                int port = S3TestServer.GetAvailablePort();
                bool anonymousCallbackCalled = false;
                bool secretLookupCalled = false;
                bool objectWriteCalled = false;

                S3ServerSettings settings = new S3ServerSettings();
                settings.Webserver.Hostname = "127.0.0.1";
                settings.Webserver.Port = port;
                settings.Webserver.Ssl.Enable = false;
                settings.EnableSignatures = true;

                using (S3Server authServer = new S3Server(settings))
                using (HttpClient client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(5);
                    client.DefaultRequestHeaders.ConnectionClose = true;

                    authServer.Service.GetSecretKey = (ctx) =>
                    {
                        secretLookupCalled = true;
                        return server.SecretKey;
                    };
                    authServer.Service.IsAnonymousRequestAllowed = async (ctx) =>
                    {
                        anonymousCallbackCalled = true;
                        AssertHelper.AreEqual(S3PermissionType.BucketWrite, ctx.Request.PermissionsRequired, "anonymous write permission");
                        return true;
                    };
                    authServer.Object.Write = async (ctx) =>
                    {
                        objectWriteCalled = true;
                    };

                    authServer.Start();

                    HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, "http://127.0.0.1:" + port + "/" + server.Bucket + "/public-write.txt");
                    request.Content = new StringContent("hello", Encoding.UTF8, "text/plain");
                    HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false);

                    AssertHelper.StatusCodeEquals(HttpStatusCode.OK, response, "anonymous object write");
                    AssertHelper.IsTrue(anonymousCallbackCalled, "anonymous callback was called");
                    AssertHelper.IsFalse(secretLookupCalled, "secret lookup was not called for anonymous request");
                    AssertHelper.IsTrue(objectWriteCalled, "object write callback was called");

                    authServer.Stop();
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Unsigned anonymous request is rejected when callback denies", async (ct) =>
            {
                int port = S3TestServer.GetAvailablePort();
                bool anonymousCallbackCalled = false;
                bool objectReadCalled = false;

                S3ServerSettings settings = new S3ServerSettings();
                settings.Webserver.Hostname = "127.0.0.1";
                settings.Webserver.Port = port;
                settings.Webserver.Ssl.Enable = false;
                settings.EnableSignatures = true;

                using (S3Server authServer = new S3Server(settings))
                using (HttpClient client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(5);
                    client.DefaultRequestHeaders.ConnectionClose = true;

                    authServer.Service.GetSecretKey = (ctx) => server.SecretKey;
                    authServer.Service.IsAnonymousRequestAllowed = async (ctx) =>
                    {
                        anonymousCallbackCalled = true;
                        return false;
                    };
                    authServer.Object.Read = async (ctx) =>
                    {
                        objectReadCalled = true;
                        return new S3ServerLibrary.S3Object();
                    };

                    authServer.Start();

                    HttpResponseMessage response = await client.GetAsync("http://127.0.0.1:" + port + "/" + server.Bucket + "/private.txt", ct).ConfigureAwait(false);
                    AssertHelper.StatusCodeEquals(HttpStatusCode.Forbidden, response, "denied anonymous request");
                    string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    AssertHelper.StringContains(body, "AccessDenied", "denied anonymous error body");
                    AssertHelper.IsTrue(anonymousCallbackCalled, "anonymous callback was called");
                    AssertHelper.IsFalse(objectReadCalled, "object read callback was not called");

                    authServer.Stop();
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Invalid signed request does not use anonymous callback", async (ct) =>
            {
                int port = S3TestServer.GetAvailablePort();
                bool anonymousCallbackCalled = false;
                bool secretLookupCalled = false;
                bool objectReadCalled = false;

                S3ServerSettings settings = new S3ServerSettings();
                settings.Webserver.Hostname = "127.0.0.1";
                settings.Webserver.Port = port;
                settings.Webserver.Ssl.Enable = false;
                settings.EnableSignatures = true;

                using (S3Server authServer = new S3Server(settings))
                using (HttpClient client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(5);
                    client.DefaultRequestHeaders.ConnectionClose = true;

                    authServer.Service.GetSecretKey = (ctx) =>
                    {
                        secretLookupCalled = true;
                        return server.SecretKey;
                    };
                    authServer.Service.IsAnonymousRequestAllowed = async (ctx) =>
                    {
                        anonymousCallbackCalled = true;
                        return true;
                    };
                    authServer.Object.Read = async (ctx) =>
                    {
                        objectReadCalled = true;
                        return new S3ServerLibrary.S3Object();
                    };

                    authServer.Start();

                    HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + port + "/" + server.Bucket + "/signed-public.txt");
                    request.Headers.TryAddWithoutValidation("Authorization", "AWS4-HMAC-SHA256 Credential=" + server.AccessKey + "/20260101/us-west-1/s3/aws4_request, SignedHeaders=host;x-amz-date, Signature=bad-signature");
                    request.Headers.TryAddWithoutValidation("x-amz-date", "20260101T000000Z");

                    HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false);
                    AssertHelper.StatusCodeEquals(HttpStatusCode.Forbidden, response, "invalid signed request");
                    string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    AssertHelper.StringContains(body, "SignatureDoesNotMatch", "invalid signed request error body");
                    AssertHelper.IsFalse(anonymousCallbackCalled, "anonymous callback was not called");
                    AssertHelper.IsTrue(secretLookupCalled, "secret lookup was called for signed request");
                    AssertHelper.IsFalse(objectReadCalled, "object read callback was not called");

                    authServer.Stop();
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned URL material does not use anonymous callback", async (ct) =>
            {
                int port = S3TestServer.GetAvailablePort();
                bool anonymousCallbackCalled = false;
                bool objectReadCalled = false;

                S3ServerSettings settings = new S3ServerSettings();
                settings.Webserver.Hostname = "127.0.0.1";
                settings.Webserver.Port = port;
                settings.Webserver.Ssl.Enable = false;
                settings.EnableSignatures = true;

                using (S3Server authServer = new S3Server(settings))
                using (HttpClient client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(5);
                    client.DefaultRequestHeaders.ConnectionClose = true;

                    authServer.Service.GetSecretKey = (ctx) => server.SecretKey;
                    authServer.Service.IsAnonymousRequestAllowed = async (ctx) =>
                    {
                        anonymousCallbackCalled = true;
                        return true;
                    };
                    authServer.Object.Read = async (ctx) =>
                    {
                        objectReadCalled = true;
                        return new S3ServerLibrary.S3Object();
                    };

                    authServer.Start();

                    string url = "http://127.0.0.1:" + port + "/" + server.Bucket + "/presigned-public.txt"
                        + "?X-Amz-Algorithm=AWS4-HMAC-SHA256"
                        + "&X-Amz-Credential=" + WebUtility.UrlEncode(server.AccessKey + "/20260101/us-west-1/s3/aws4_request")
                        + "&X-Amz-Date=20260101T000000Z"
                        + "&X-Amz-Expires=60"
                        + "&X-Amz-SignedHeaders=host"
                        + "&X-Amz-Signature=bad";

                    HttpResponseMessage response = await client.GetAsync(url, ct).ConfigureAwait(false);
                    AssertHelper.StatusCodeEquals(HttpStatusCode.Forbidden, response, "V4 presigned query rejection");
                    string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    AssertHelper.StringContains(body, "AccessDenied", "V4 presigned query error body");
                    AssertHelper.IsFalse(anonymousCallbackCalled, "anonymous callback was not called");
                    AssertHelper.IsFalse(objectReadCalled, "object read callback was not called");

                    authServer.Stop();
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Rejected unsigned request does not invoke operation callbacks", async (ct) =>
            {
                int port = S3TestServer.GetAvailablePort();
                bool listBucketsCalled = false;

                S3ServerSettings settings = new S3ServerSettings();
                settings.Webserver.Hostname = "127.0.0.1";
                settings.Webserver.Port = port;
                settings.Webserver.Ssl.Enable = false;
                settings.EnableSignatures = true;

                using (S3Server authServer = new S3Server(settings))
                using (HttpClient client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(5);
                    client.DefaultRequestHeaders.ConnectionClose = true;

                    authServer.Service.GetSecretKey = (ctx) => server.SecretKey;
                    authServer.Service.ListBuckets = async (ctx) =>
                    {
                        listBucketsCalled = true;
                        return new ListAllMyBucketsResult();
                    };

                    authServer.Start();

                    HttpResponseMessage response = await client.GetAsync("http://127.0.0.1:" + port + "/", ct).ConfigureAwait(false);
                    AssertHelper.StatusCodeEquals(HttpStatusCode.Forbidden, response, "unsigned request rejection");
                    AssertHelper.IsFalse(listBucketsCalled, "ListBuckets callback was not invoked");

                    authServer.Stop();
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V2 signature returns SignatureDoesNotMatch", async (ct) =>
            {
                server.ClearObservedRequests();
                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, server.BaseUrl + "/");
                request.Headers.TryAddWithoutValidation("Authorization", "AWS AKIAIOSFODNN7EXAMPLE:somesignature");
                request.Headers.TryAddWithoutValidation("Date", DateTime.UtcNow.ToString("R"));

                HttpResponseMessage response = await server.HttpClient.SendAsync(request, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(HttpStatusCode.Forbidden, response, "V2 signature rejection");
                string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                AssertHelper.StringContains(body, "SignatureDoesNotMatch", "error body");

                AssertHelper.IsNotNull(server.LastObservedRequest, "observed request");
                AssertHelper.AreEqual(S3SignatureVersion.Version2, server.LastObservedRequest.SignatureVersion, "signature version");
                AssertHelper.AreEqual(server.AccessKey, server.LastObservedRequest.AccessKey, "access key");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V2 signed URL query parameters are rejected while unsupported", async (ct) =>
            {
                server.ClearObservedRequests();
                string expires = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds().ToString();
                string url = server.BaseUrl
                    + "/"
                    + server.Bucket
                    + "/hello.html?AWSAccessKeyId="
                    + WebUtility.UrlEncode(server.AccessKey)
                    + "&Expires="
                    + expires
                    + "&Signature="
                    + WebUtility.UrlEncode("is78k1u4bSulJPWbGYpzeFp6puo=");

                HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url);
                HttpResponseMessage response = await server.HttpClient.SendAsync(request, ct).ConfigureAwait(false);

                AssertHelper.StatusCodeEquals(HttpStatusCode.Forbidden, response, "V2 signed URL rejection");
                string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                AssertHelper.StringContains(body, "SignatureDoesNotMatch", "V2 signed URL error body");

                AssertHelper.IsNotNull(server.LastObservedRequest, "observed request");
                AssertHelper.AreEqual(server.AccessKey, server.LastObservedRequest.AccessKey, "access key");
                AssertHelper.AreEqual(expires, server.LastObservedRequest.Expires, "expires");
                AssertHelper.AreEqual("is78k1u4bSulJPWbGYpzeFp6puo=", server.LastObservedRequest.Signature, "signature");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Tampered credentials are rejected", async (ct) =>
            {
                BasicAWSCredentials tamperedCreds = new BasicAWSCredentials(server.AccessKey, "TamperedSecretKeyThatWillNotMatch123");
                AmazonS3Config config = new AmazonS3Config
                {
                    RegionEndpoint = RegionEndpoint.USWest1,
                    ServiceURL = server.BaseUrl + "/",
                    ForcePathStyle = true,
                    UseHttp = true,
                    MaxErrorRetry = 0,
                    Timeout = TimeSpan.FromSeconds(5)
                };

                using (IAmazonS3 tamperedClient = new AmazonS3Client(tamperedCreds, config))
                {
                    PutObjectRequest putReq = new PutObjectRequest
                    {
                        BucketName = server.Bucket,
                        Key = "tampered-object.txt",
                        ContentBody = "tampered content"
                    };

                    AmazonS3Exception s3e = await CaptureAmazonS3Exception(async () =>
                    {
                        await tamperedClient.PutObjectAsync(putReq, ct).ConfigureAwait(false);
                    }).ConfigureAwait(false);

                    AssertHelper.AreEqual(HttpStatusCode.Forbidden, s3e.StatusCode, "tampered credentials status");
                    AssertHelper.IsTrue(
                        s3e.ErrorCode == "SignatureDoesNotMatch" || s3e.ErrorCode == "Forbidden",
                        "tampered credentials error code is SignatureDoesNotMatch or SDK-level Forbidden");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Valid signature with binary upload", async (ct) =>
            {
                byte[] data = new byte[256];
                new Random(42).NextBytes(data);
                PutObjectRequest request = new PutObjectRequest
                {
                    BucketName = server.Bucket,
                    Key = "sig-binary.bin",
                    InputStream = new MemoryStream(data),
                    ContentType = "application/octet-stream"
                };
                PutObjectResponse response = await server.S3Client.PutObjectAsync(request, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, (int)response.HttpStatusCode, "PutObject binary with signature");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Valid signature with empty body upload", async (ct) =>
            {
                PutObjectRequest request = new PutObjectRequest
                {
                    BucketName = server.Bucket,
                    Key = "sig-empty.txt",
                    InputStream = new MemoryStream(Array.Empty<byte>()),
                    ContentType = "text/plain"
                };
                PutObjectResponse response = await server.S3Client.PutObjectAsync(request, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, (int)response.HttpStatusCode, "PutObject empty with signature");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Valid signature allows DeleteMultiple", async (ct) =>
            {
                DeleteObjectsRequest request = new DeleteObjectsRequest
                {
                    BucketName = server.Bucket,
                    Objects = new List<KeyVersion>
                    {
                        new KeyVersion { Key = "del1.txt" },
                        new KeyVersion { Key = "del2.txt" }
                    }
                };
                DeleteObjectsResponse response = await server.S3Client.DeleteObjectsAsync(request, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, (int)response.HttpStatusCode, "DeleteObjects with signature");
            }, token).ConfigureAwait(false);

            await RunPresignedUrlTestsAsync(runner, server, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Signature Version 4 presigned URLs (query-string authentication), as the AWS CLI's <c>aws s3 presign</c>,
        /// boto3's <c>generate_presigned_url</c>, and the AWS SDK for .NET's <c>GetPreSignedURL</c> produce them.
        /// </summary>
        private static async Task RunPresignedUrlTestsAsync(TestRunner runner, S3TestServer server, CancellationToken token)
        {
            await runner.RunTestAsync("V4 presigned GET from the AWS SDK is accepted", async (ct) =>
            {
                server.ClearObservedRequests();
                server.ClearSecretKeyAccessKeys();
                string url = await server.S3Client.GetPreSignedURLAsync(new GetPreSignedUrlRequest
                {
                    BucketName = server.Bucket,
                    Key = "presigned-sdk.txt",
                    Verb = HttpVerb.GET,
                    Expires = DateTime.UtcNow.AddMinutes(5),
                    Protocol = Protocol.HTTP
                }).ConfigureAwait(false);

                HttpResponseMessage response = await SendUnsigned(server, HttpMethod.Get, url, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(HttpStatusCode.OK, response, "SDK presigned GET");
                AssertHelper.AreEqual("hello", await response.Content.ReadAsStringAsync().ConfigureAwait(false), "body");
                AssertHelper.IsNotNull(server.LastObservedRequest, "observed request");
                AssertHelper.AreEqual(S3SignatureVersion.Version4, server.LastObservedRequest.SignatureVersion, "signature version");
                AssertHelper.AreEqual(server.AccessKey, server.LastObservedRequest.AccessKey, "access key");
                AssertHelper.IsTrue(Array.IndexOf(server.SecretKeyAccessKeys.ToArray(), server.AccessKey) >= 0, "secret key looked up for the credential's access key");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned PUT from the AWS SDK is accepted", async (ct) =>
            {
                string url = await server.S3Client.GetPreSignedURLAsync(new GetPreSignedUrlRequest
                {
                    BucketName = server.Bucket,
                    Key = "presigned-put.txt",
                    Verb = HttpVerb.PUT,
                    Expires = DateTime.UtcNow.AddMinutes(5),
                    Protocol = Protocol.HTTP
                }).ConfigureAwait(false);

                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, url))
                {
                    request.Content = new StringContent("presigned upload");
                    HttpResponseMessage response = await server.HttpClient.SendAsync(request, ct).ConfigureAwait(false);
                    AssertHelper.StatusCodeEquals(HttpStatusCode.OK, response, "SDK presigned PUT");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned GET with encoded key and response override is accepted", async (ct) =>
            {
                List<KeyValuePair<string, string>> extra = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("response-content-disposition", "attachment; filename=\"a b+c.txt\"")
                };

                string url = CreateV4PresignedUrl(server, "GET", "dir/a b+c~é.txt", extra, DateTime.UtcNow, 300);
                HttpResponseMessage response = await SendUnsigned(server, HttpMethod.Get, url, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(HttpStatusCode.OK, response, "presigned GET with encoded key");
                AssertHelper.AreEqual("dir/a b+c~é.txt", server.LastObservedRequest.Key, "decoded key");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned GET with a tampered signature returns SignatureDoesNotMatch", async (ct) =>
            {
                string url = CreateV4PresignedUrl(server, "GET", "presigned-tampered.txt", null, DateTime.UtcNow, 300);
                url = url.Substring(0, url.Length - 1) + (url.EndsWith("0") ? "1" : "0");
                await AssertPresignedError(server, url, HttpStatusCode.Forbidden, "SignatureDoesNotMatch", ct).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned GET signed with the wrong secret returns SignatureDoesNotMatch", async (ct) =>
            {
                string url = CreateV4PresignedUrl(server, "GET", "presigned-wrong-secret.txt", null, DateTime.UtcNow, 300, secretKey: "not-the-secret");
                await AssertPresignedError(server, url, HttpStatusCode.Forbidden, "SignatureDoesNotMatch", ct).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned GET for another path returns SignatureDoesNotMatch", async (ct) =>
            {
                string url = CreateV4PresignedUrl(server, "GET", "presigned-a.txt", null, DateTime.UtcNow, 300);
                url = url.Replace("/presigned-a.txt?", "/presigned-b.txt?");
                await AssertPresignedError(server, url, HttpStatusCode.Forbidden, "SignatureDoesNotMatch", ct).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned GET for an unknown access key returns AccessDenied", async (ct) =>
            {
                string url = CreateV4PresignedUrl(server, "GET", "presigned-unknown.txt", null, DateTime.UtcNow, 300, accessKey: "AKIAUNKNOWNEXAMPLE");
                await AssertPresignedError(server, url, HttpStatusCode.Forbidden, "AccessDenied", ct).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Expired V4 presigned GET returns AccessDenied", async (ct) =>
            {
                string url = CreateV4PresignedUrl(server, "GET", "presigned-expired.txt", null, DateTime.UtcNow.AddMinutes(-10), 60);
                string body = await AssertPresignedError(server, url, HttpStatusCode.Forbidden, "AccessDenied", ct).ConfigureAwait(false);
                AssertHelper.StringContains(body, "<Message>Request has expired</Message><X-Amz-Expires>60</X-Amz-Expires><Expires>", "Amazon S3's message and X-Amz-Expires");
                AssertHelper.StringContains(body, "</Expires><ServerTime>", "ServerTime");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned GET with an Authorization header is 400 InvalidArgument (one auth mechanism)", async (ct) =>
            {
                string url = CreateV4PresignedUrl(server, "GET", "presigned-mixed.txt", null, DateTime.UtcNow, 300);
                string authorization = "AWS4-HMAC-SHA256 Credential=" + server.AccessKey + "/20260101/us-west-1/s3/aws4_request, SignedHeaders=host, Signature=" + new string('0', 64);
                int readsBefore = server.ObjectReadCount;
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url))
                {
                    request.Headers.TryAddWithoutValidation("Authorization", authorization);
                    HttpResponseMessage response = await server.HttpClient.SendAsync(request, ct).ConfigureAwait(false);
                    string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    AssertHelper.StatusCodeEquals(HttpStatusCode.BadRequest, response, "status");
                    AssertHelper.StringContains(body, "<Code>InvalidArgument</Code><Message>Only one auth mechanism allowed; only the X-Amz-Algorithm query parameter, Signature query string parameter or the Authorization header should be specified</Message>", "code and message");
                    AssertHelper.StringContains(body, "<ArgumentName>Authorization</ArgumentName><ArgumentValue>" + authorization + "</ArgumentValue>", "argument");
                    AssertHelper.AreEqual(readsBefore, server.ObjectReadCount, "object read callback not invoked");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Malformed Authorization headers get Amazon S3's 400 answers, not 500", async (ct) =>
            {
                // Expected values recorded from Amazon S3 (us-west-1) on 2026-12-16.
                const string components = "The authorization header is malformed; the authorization header requires three components: Credential, SignedHeaders, and Signature.";
                const string credential = "The authorization header is malformed; the Credential is mal-formed; expecting \"&lt;YOUR-AKID&gt;/YYYYMMDD/REGION/SERVICE/aws4_request\".";
                const string space = "Authorization header is invalid -- one and only one ' ' (space) required";
                const string v2 = "AWS authorization header is invalid.  Expected AwsAccessKeyId:signature";
                const string scope = "a/20261216/us-west-1/s3/aws4_request";
                foreach (string[] c in new[]
                {
                    new[] { "AWS4-HMAC-SHA256 Credential=x", "AuthorizationHeaderMalformed", components },
                    new[] { "AWS4-HMAC-SHA256 foo", "AuthorizationHeaderMalformed", components },
                    new[] { "AWS4-HMAC-SHA256 Credential=" + scope + ", SignedHeaders=host", "AuthorizationHeaderMalformed", components },
                    new[] { "AWS4-HMAC-SHA256 Credential=" + scope + ", Signature=ab", "AuthorizationHeaderMalformed", components },
                    new[] { "AWS4-HMAC-SHA256 Credential=x, SignedHeaders=host, Signature=ab", "AuthorizationHeaderMalformed", credential },
                    new[] { "AWS4-HMAC-SHA256 Credential=a/20261216/us-west-1/s3, SignedHeaders=host, Signature=ab", "AuthorizationHeaderMalformed", credential },
                    new[] { "AWS4-HMAC-SHA256 Credential=, SignedHeaders=host, Signature=ab", "AuthorizationHeaderMalformed", "The authorization header is malformed; the authorization component \"Credential=\" is malformed." },
                    new[] { "AWS4-HMAC-SHA256", "InvalidArgument", space },
                    new[] { "garbage", "InvalidArgument", space },
                    new[] { "AWS x", "InvalidArgument", v2 },
                    new[] { "AWS a:b:c", "InvalidArgument", v2 },
                    new[] { "AWS a:", "InvalidArgument", v2 },
                    new[] { "Bearer abc", "InvalidArgument", "Unsupported Authorization Type" },
                    new[] { "Basic Zm9v", "InvalidArgument", "Unsupported Authorization Type" }
                })
                {
                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, server.BaseUrl + "/"))
                    {
                        request.Headers.TryAddWithoutValidation("Authorization", c[0]);
                        HttpResponseMessage response = await server.HttpClient.SendAsync(request, ct).ConfigureAwait(false);
                        string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        AssertHelper.StatusCodeEquals(HttpStatusCode.BadRequest, response, c[0]);
                        AssertHelper.StringContains(body, "<Code>" + c[1] + "</Code><Message>" + c[2] + "</Message>", c[0]);
                        if (c[1] == "InvalidArgument")
                            AssertHelper.StringContains(body, "<ArgumentName>Authorization</ArgumentName><ArgumentValue>" + c[0] + "</ArgumentValue>", c[0]);
                    }
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("x-amz-* query parameters of a presigned URL are request headers; an unsigned header cannot override them", async (ct) =>
            {
                System.Collections.Concurrent.ConcurrentQueue<string> seen = new System.Collections.Concurrent.ConcurrentQueue<string>();
                Func<S3ServerLibrary.S3Context, Task<bool>> original = server.Server.Settings.AuthenticatedRequestHandler;
                string[] names = { "x-amz-meta-owner", "x-amz-acl", "x-amz-checksum-algorithm", "x-amz-date", "x-amz-content-sha256" };
                server.Server.Settings.AuthenticatedRequestHandler = (ctx) =>
                {
                    foreach (string name in names) seen.Enqueue(name + "=" + ctx.Request.RetrieveHeaderValue(name));
                    seen.Enqueue("ChecksumAlgorithm=" + ctx.Request.ChecksumAlgorithm);
                    return Task.FromResult(false);
                };

                try
                {
                    List<KeyValuePair<string, string>> extra = new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>("x-amz-meta-owner", "user 42+\u00e9"),
                        new KeyValuePair<string, string>("X-Amz-Acl", "private"),
                        new KeyValuePair<string, string>("x-amz-checksum-algorithm", "CRC32"),
                        new KeyValuePair<string, string>("X-Amz-Content-Sha256", "UNSIGNED-PAYLOAD")
                    };
                    string url = CreateV4PresignedUrl(server, "GET", "test-object.txt", extra, DateTime.UtcNow, 300);
                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        request.Headers.TryAddWithoutValidation("x-amz-acl", "public-read");
                        HttpResponseMessage response = await server.HttpClient.SendAsync(request, ct).ConfigureAwait(false);
                        AssertHelper.StatusCodeEquals(HttpStatusCode.OK, response, "presigned GET");
                    }

                    AssertHelper.AreEqual("x-amz-meta-owner=user 42+\u00e9|x-amz-acl=private|x-amz-checksum-algorithm=CRC32|x-amz-date=|x-amz-content-sha256=|ChecksumAlgorithm=CRC32", String.Join("|", seen), "headers the application sees");

                    while (seen.TryDequeue(out _)) { }
                    server.Server.Settings.ApplyPresignedQueryHeaders = false;
                    HttpResponseMessage off = await server.HttpClient.GetAsync(url, ct).ConfigureAwait(false);
                    AssertHelper.StatusCodeEquals(HttpStatusCode.OK, off, "presigned GET with the setting off");
                    AssertHelper.AreEqual("x-amz-meta-owner=|x-amz-acl=|x-amz-checksum-algorithm=|x-amz-date=|x-amz-content-sha256=|ChecksumAlgorithm=", String.Join("|", seen), "headers with ApplyPresignedQueryHeaders false");
                }
                finally
                {
                    server.Server.Settings.ApplyPresignedQueryHeaders = true;
                    server.Server.Settings.AuthenticatedRequestHandler = original;
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Presigned query headers: no effect without presigning or with Authorization, signed headers kept, control characters refused", (ct) =>
            {
                const string auth = "X-Amz-Algorithm=AWS4-HMAC-SHA256&X-Amz-Signature=ab&X-Amz-SignedHeaders=host%3Bx-amz-acl&";
                System.Collections.Specialized.NameValueCollection headers = new System.Collections.Specialized.NameValueCollection();
                S3ServerLibrary.PresignedQueryHeaders.Apply("?x-amz-acl=private&x-amz-meta-a=1", headers);
                AssertHelper.AreEqual(0, headers.Count, "not presigned");

                S3ServerLibrary.PresignedQueryHeaders.Apply("?" + auth + "x-amz-acl=private&x-amz-meta-a=1&x-amz-copy-source=b%2Fk&prefix=p", headers);
                AssertHelper.AreEqual(null, headers["x-amz-acl"], "a signed header the client did not send is not filled in");
                AssertHelper.AreEqual("1", headers["x-amz-meta-a"], "metadata");
                AssertHelper.AreEqual("b/k", headers["x-amz-copy-source"], "copy source");
                AssertHelper.AreEqual(2, headers.Count, "only x-amz-* headers");

                headers.Clear();
                headers.Add("Authorization", "AWS a:b");
                S3ServerLibrary.PresignedQueryHeaders.Apply(auth + "x-amz-meta-a=1", headers);
                AssertHelper.AreEqual(1, headers.Count, "with an Authorization header");

                headers.Clear();
                bool refused = false;
                try { S3ServerLibrary.PresignedQueryHeaders.Apply(auth + "x-amz-meta-a=1%0d%0aX-Evil:1", headers); }
                catch (S3ServerLibrary.S3Exception e) { refused = e.Error.Code == S3ServerLibrary.S3Objects.ErrorCode.InvalidArgument; }
                AssertHelper.IsTrue(refused, "control characters are 400 InvalidArgument");
                return Task.CompletedTask;
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned GET with credential service s4 returns AuthorizationQueryParametersError", async (ct) =>
            {
                string url = CreateV4PresignedUrl(server, "GET", "presigned-service.txt", null, DateTime.UtcNow, 300, service: "s4");
                string body = await AssertPresignedError(server, url, HttpStatusCode.BadRequest, "AuthorizationQueryParametersError", ct).ConfigureAwait(false);
                AssertHelper.StringContains(body, "incorrect service \"s4\". This endpoint belongs to \"s3\".", "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned GET with a credential not ending in aws4_request returns AuthorizationQueryParametersError", async (ct) =>
            {
                string url = CreateV4PresignedUrl(server, "GET", "presigned-terminal.txt", null, DateTime.UtcNow, 300, terminal: "aws4_reqest");
                string body = await AssertPresignedError(server, url, HttpStatusCode.BadRequest, "AuthorizationQueryParametersError", ct).ConfigureAwait(false);
                AssertHelper.StringContains(body, "incorrect terminal \"aws4_reqest\". This endpoint uses \"aws4_request\".", "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned GET whose credential date is not X-Amz-Date's returns AuthorizationQueryParametersError", async (ct) =>
            {
                DateTime now = DateTime.UtcNow;
                string otherDay = now.AddDays(-1).ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
                string url = CreateV4PresignedUrl(server, "GET", "presigned-scopedate.txt", null, now, 300, scopeDateOverride: otherDay);
                string body = await AssertPresignedError(server, url, HttpStatusCode.BadRequest, "AuthorizationQueryParametersError", ct).ConfigureAwait(false);
                AssertHelper.StringContains(body, "Invalid credential date \"" + otherDay + "\". This date is not the same as X-Amz-Date: \"" + now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture) + "\".", "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned GET with a malformed credential date returns AuthorizationQueryParametersError", async (ct) =>
            {
                string url = CreateV4PresignedUrl(server, "GET", "presigned-baddate.txt", null, DateTime.UtcNow, 300, scopeDateOverride: "2026-01-01");
                string body = await AssertPresignedError(server, url, HttpStatusCode.BadRequest, "AuthorizationQueryParametersError", ct).ConfigureAwait(false);
                AssertHelper.StringContains(body, "incorrect date format", "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned GET dated in the future returns AccessDenied", async (ct) =>
            {
                string url = CreateV4PresignedUrl(server, "GET", "presigned-future.txt", null, DateTime.UtcNow.AddHours(2), 60);
                string body = await AssertPresignedError(server, url, HttpStatusCode.Forbidden, "AccessDenied", ct).ConfigureAwait(false);
                AssertHelper.StringContains(body, "Request is not valid yet", "not yet valid message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned GET with X-Amz-Expires=0 is 403 AccessDenied, Request has expired", async (ct) =>
            {
                string url = CreateV4PresignedUrl(server, "GET", "presigned-zero.txt", null, DateTime.UtcNow, 0);
                string body = await AssertPresignedError(server, url, HttpStatusCode.Forbidden, "AccessDenied", ct).ConfigureAwait(false);
                AssertHelper.StringContains(body, "<Message>Request has expired</Message><X-Amz-Expires>0</X-Amz-Expires>", "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned GET with credential service ec2 has Amazon S3's message", async (ct) =>
            {
                string url = CreateV4PresignedUrl(server, "GET", "presigned-ec2.txt", null, DateTime.UtcNow, 300, service: "ec2");
                string body = await AssertPresignedError(server, url, HttpStatusCode.BadRequest, "AuthorizationQueryParametersError", ct).ConfigureAwait(false);
                AssertHelper.StringContains(body, "<Message>Error parsing the X-Amz-Credential parameter; incorrect service \"ec2\". This endpoint belongs to \"s3\".", "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned GET with X-Amz-Expires over seven days returns AuthorizationQueryParametersError", async (ct) =>
            {
                string url = CreateV4PresignedUrl(server, "GET", "presigned-week.txt", null, DateTime.UtcNow, 604801);
                await AssertPresignedError(server, url, HttpStatusCode.BadRequest, "AuthorizationQueryParametersError", ct).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned GET with an unsupported algorithm returns AuthorizationQueryParametersError", async (ct) =>
            {
                string url = CreateV4PresignedUrl(server, "GET", "presigned-alg.txt", null, DateTime.UtcNow, 300);
                url = url.Replace("X-Amz-Algorithm=AWS4-HMAC-SHA256", "X-Amz-Algorithm=AWS4-HMAC-SHA1");
                await AssertPresignedError(server, url, HttpStatusCode.BadRequest, "AuthorizationQueryParametersError", ct).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned GET without X-Amz-Date returns AuthorizationQueryParametersError", async (ct) =>
            {
                string url = CreateV4PresignedUrl(server, "GET", "presigned-nodate.txt", null, DateTime.UtcNow, 300);
                url = RemoveParameter(url, "X-Amz-Date");
                await AssertPresignedError(server, url, HttpStatusCode.BadRequest, "AuthorizationQueryParametersError", ct).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("V4 presigned GET with a malformed credential returns AuthorizationQueryParametersError", async (ct) =>
            {
                string url = CreateV4PresignedUrl(server, "GET", "presigned-cred.txt", null, DateTime.UtcNow, 300);
                int start = url.IndexOf("X-Amz-Credential=", StringComparison.Ordinal);
                int end = url.IndexOf('&', start);
                url = url.Substring(0, start) + "X-Amz-Credential=" + Uri.EscapeDataString(server.AccessKey) + url.Substring(end);
                await AssertPresignedError(server, url, HttpStatusCode.BadRequest, "AuthorizationQueryParametersError", ct).ConfigureAwait(false);
            }, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Build a Signature Version 4 presigned URL independently of the signature library, following the AWS
        /// specification: the canonical query is every parameter but X-Amz-Signature, URI-encoded and sorted; the
        /// payload is UNSIGNED-PAYLOAD; only host is signed.
        /// </summary>
        private static string CreateV4PresignedUrl(
            S3TestServer server,
            string method,
            string key,
            List<KeyValuePair<string, string>> extraQuery,
            DateTime signedUtc,
            int expiresSeconds,
            string accessKey = null,
            string secretKey = null,
            string service = "s3",
            string terminal = "aws4_request",
            string scopeDateOverride = null)
        {
            accessKey = accessKey ?? server.AccessKey;
            secretKey = secretKey ?? server.SecretKey;
            string region = "us-west-1";
            string amzDate = signedUtc.ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture);
            string scopeDate = scopeDateOverride ?? amzDate.Substring(0, 8);
            string scope = scopeDate + "/" + region + "/" + service + "/" + terminal;
            string path = "/" + server.Bucket + "/" + UriEncode(key, false);
            string host = server.Hostname + ":" + server.Port;

            List<KeyValuePair<string, string>> query = new List<KeyValuePair<string, string>>();
            if (extraQuery != null) query.AddRange(extraQuery);
            query.Add(new KeyValuePair<string, string>("X-Amz-Algorithm", "AWS4-HMAC-SHA256"));
            query.Add(new KeyValuePair<string, string>("X-Amz-Credential", accessKey + "/" + scope));
            query.Add(new KeyValuePair<string, string>("X-Amz-Date", amzDate));
            query.Add(new KeyValuePair<string, string>("X-Amz-Expires", expiresSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            query.Add(new KeyValuePair<string, string>("X-Amz-SignedHeaders", "host"));

            List<string> encoded = new List<string>();
            foreach (KeyValuePair<string, string> kvp in query) encoded.Add(UriEncode(kvp.Key, true) + "=" + UriEncode(kvp.Value, true));
            encoded.Sort(StringComparer.Ordinal);
            string canonicalQuery = String.Join("&", encoded);

            string canonicalRequest = method + "\n" + path + "\n" + canonicalQuery + "\n" + "host:" + host + "\n\n" + "host\n" + "UNSIGNED-PAYLOAD";
            string stringToSign = "AWS4-HMAC-SHA256\n" + amzDate + "\n" + scope + "\n" + Hex(Sha256(Encoding.UTF8.GetBytes(canonicalRequest)));

            byte[] signingKey = Hmac(Encoding.UTF8.GetBytes("AWS4" + secretKey), scopeDate);
            signingKey = Hmac(signingKey, region);
            signingKey = Hmac(signingKey, service);
            signingKey = Hmac(signingKey, terminal);
            string signature = Hex(Hmac(signingKey, stringToSign));

            return server.BaseUrl + path + "?" + canonicalQuery + "&X-Amz-Signature=" + signature;
        }

        private static string UriEncode(string value, bool encodeSlash)
        {
            StringBuilder sb = new StringBuilder();
            foreach (byte b in Encoding.UTF8.GetBytes(value))
            {
                char c = (char)b;
                bool unreserved = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_' || c == '.' || c == '~';
                if (unreserved || (c == '/' && !encodeSlash)) sb.Append(c);
                else sb.Append('%').Append(b.ToString("X2"));
            }

            return sb.ToString();
        }

        private static byte[] Sha256(byte[] data)
        {
            using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create()) return sha.ComputeHash(data);
        }

        private static byte[] Hmac(byte[] key, string data)
        {
            using (System.Security.Cryptography.HMACSHA256 hmac = new System.Security.Cryptography.HMACSHA256(key)) return hmac.ComputeHash(Encoding.UTF8.GetBytes(data));
        }

        private static string Hex(byte[] data)
        {
            return Convert.ToHexString(data).ToLowerInvariant();
        }

        private static string RemoveParameter(string url, string name)
        {
            int queryStart = url.IndexOf('?');
            List<string> kept = new List<string>();
            foreach (string part in url.Substring(queryStart + 1).Split('&'))
            {
                if (!part.StartsWith(name + "=", StringComparison.Ordinal)) kept.Add(part);
            }

            return url.Substring(0, queryStart) + "?" + String.Join("&", kept);
        }

        private static async Task<HttpResponseMessage> SendUnsigned(S3TestServer server, HttpMethod method, string url, CancellationToken ct)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(method, url))
            {
                return await server.HttpClient.SendAsync(request, ct).ConfigureAwait(false);
            }
        }

        private static async Task<string> AssertPresignedError(S3TestServer server, string url, HttpStatusCode status, string code, CancellationToken ct)
        {
            int readsBefore = server.ObjectReadCount;
            HttpResponseMessage response = await SendUnsigned(server, HttpMethod.Get, url, ct).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            AssertHelper.StatusCodeEquals(status, response, "presigned rejection status");
            AssertHelper.StringContains(body, "<Code>" + code + "</Code>", "presigned rejection code");
            AssertHelper.AreEqual(readsBefore, server.ObjectReadCount, "object read callback not invoked");
            return body;
        }

        private static async Task<AmazonS3Exception> CaptureAmazonS3Exception(Func<Task> action)
        {
            try
            {
                await action().ConfigureAwait(false);
            }
            catch (AmazonS3Exception s3e)
            {
                return s3e;
            }

            throw new Exception("Expected AmazonS3Exception.");
        }
    }
}
