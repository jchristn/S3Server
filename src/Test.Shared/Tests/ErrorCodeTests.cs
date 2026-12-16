namespace Test.Shared.Tests
{
    using System;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Error codes added in 8.3.0 (ConditionalRequestConflict, MalformedTrailerError, AccessControlListNotSupported,
    /// NoSuchTagSet), NoSuchTagSetError sent as Amazon S3's NoSuchTagSet, and errors with any code, status, and message
    /// (Error.CustomCode, Error(string, int, string), and the HttpStatusCode setter).
    /// </summary>
    public static class ErrorCodeTests
    {
        /// <summary>
        /// Run all error code tests.
        /// </summary>
        /// <param name="runner">Test runner.</param>
        /// <param name="server">S3 test server (unused; each test starts its own server).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task RunAllAsync(TestRunner runner, S3TestServer server, CancellationToken token = default)
        {
            // Code, status, and the message Amazon S3 sends.
            object[][] codes = new object[][]
            {
                new object[] { ErrorCode.ConditionalRequestConflict, 409, "The conditional request cannot succeed due to a conflicting operation against this resource." },
                new object[] { ErrorCode.MalformedTrailerError, 400, "The request contained trailing data that was not well-formed or did not conform to our published schema." },
                new object[] { ErrorCode.AccessControlListNotSupported, 400, "The bucket does not allow ACLs" },
                new object[] { ErrorCode.NoSuchTagSet, 404, "The TagSet does not exist" },

                // Default messages confirmed against Amazon S3 (us-west-1, 2026-12-13); 8.5.0 removed trailing periods and
                // wording Amazon S3 does not send.
                new object[] { ErrorCode.MalformedXML, 400, "The XML you provided was not well-formed or did not validate against our published schema" },
                new object[] { ErrorCode.MalformedACLError, 400, "The XML you provided was not well-formed or did not validate against our published schema" },
                new object[] { ErrorCode.AccessDenied, 403, "Access Denied" },
                new object[] { ErrorCode.NoSuchBucket, 404, "The specified bucket does not exist" },
                new object[] { ErrorCode.NoSuchKey, 404, "The specified key does not exist." },
                new object[] { ErrorCode.NoSuchUpload, 404, "The specified upload does not exist. The upload ID may be invalid, or the upload may have been aborted or completed." },
                new object[] { ErrorCode.NoSuchBucketPolicy, 404, "The bucket policy does not exist" },
                new object[] { ErrorCode.MissingRequestBodyError, 400, "Request Body is empty" },
                new object[] { ErrorCode.NotImplemented, 501, "A header you provided implies functionality that is not implemented" },
                new object[] { ErrorCode.KeyTooLongError, 400, "Your key is too long" },
                new object[] { ErrorCode.InvalidStorageClass, 400, "The storage class you specified is not valid" },
                new object[] { ErrorCode.InvalidDigest, 400, "The Content-MD5 you specified was invalid." },
                new object[] { ErrorCode.BadDigest, 400, "The Content-MD5 you specified did not match what we received." },
                new object[] { ErrorCode.InvalidPartOrder, 400, "The list of parts was not in ascending order. Parts must be ordered by part number." },
                new object[] { ErrorCode.EntityTooSmall, 400, "Your proposed upload is smaller than the minimum allowed size" },
                new object[] { ErrorCode.MethodNotAllowed, 405, "The specified method is not allowed against this resource." },
                new object[] { ErrorCode.PreconditionFailed, 412, "At least one of the pre-conditions you specified did not hold" },
                new object[] { ErrorCode.InvalidRange, 416, "The requested range is not satisfiable" },
                new object[] { ErrorCode.InvalidAccessKeyId, 403, "The AWS Access Key Id you provided does not exist in our records." },
                new object[] { ErrorCode.SignatureDoesNotMatch, 403, "The request signature we calculated does not match the signature you provided. Check your key and signing method." },
                new object[] { ErrorCode.RequestTimeTooSkewed, 403, "The difference between the request time and the current time is too large." },
                new object[] { ErrorCode.XAmzContentSHA256Mismatch, 400, "The provided 'x-amz-content-sha256' header does not match what was computed." },
                new object[] { ErrorCode.InvalidTag, 400, "The tag provided was not a valid tag. This error can occur if the tag did not pass input validation." }
            };

            foreach (object[] c in codes)
            {
                ErrorCode code = (ErrorCode)c[0];
                int status = (int)c[1];
                string message = (string)c[2];
                await runner.RunTestAsync("ErrorCode." + code + " is sent as " + status + " " + code + " with Amazon S3's message", async (ct) =>
                {
                    using (S3TestServer s = new S3TestServer())
                    {
                        s.Server.Object.Write = (ctx) => throw new S3Exception(new Error(code));
                        BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s, "PUT", "/test-bucket/key.txt", "data", ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(status, r.Status, "status");
                        AssertHelper.StringContains(r.Body, "<Code>" + code + "</Code>", "code");
                        AssertHelper.StringContains(r.Body, "<Message>" + message + "</Message>", "message");
                        AssertHelper.StringContains(r.Body, "<RequestId>", "request id");
                    }
                }, token).ConfigureAwait(false);
            }

            // An empty XML body is refused before it is parsed (8.5.0; before, it was 500 InternalError).  Amazon S3 answers
            // MissingRequestBodyError for PutObjectTagging and DeleteObjects, and InvalidRequest for CompleteMultipartUpload
            // (us-west-1, 2026-12-13).
            foreach (string[] c in new[]
            {
                new[] { "PUT", "/test-bucket/key.txt?tagging", "MissingRequestBodyError", "Request Body is empty" },
                new[] { "PUT", "/test-bucket?tagging", "MissingRequestBodyError", "Request Body is empty" },
                new[] { "POST", "/test-bucket?delete", "MissingRequestBodyError", "Request Body is empty" },
                new[] { "PUT", "/test-bucket?versioning", "MissingRequestBodyError", "Request Body is empty" },
                new[] { "PUT", "/test-bucket?logging", "MissingRequestBodyError", "Request Body is empty" },
                new[] { "PUT", "/test-bucket?website", "MissingRequestBodyError", "Request Body is empty" },
                new[] { "PUT", "/test-bucket/key.txt?legal-hold", "MissingRequestBodyError", "Request Body is empty" },
                new[] { "PUT", "/test-bucket/key.txt?retention", "MissingRequestBodyError", "Request Body is empty" },
                new[] { "POST", "/test-bucket/key.txt?uploadId=abc", "InvalidRequest", "You must specify at least one part" }
            })
            {
                string[] captured = c;
                await runner.RunTestAsync(captured[0] + " " + captured[1] + " with an empty body is 400 " + captured[2] + ", not 500", async (ct) =>
                {
                    using (S3TestServer s = new S3TestServer())
                    {
                        int calls = 0;
                        s.Server.Object.WriteTagging = (ctx, t) => { calls++; return Task.CompletedTask; };
                        s.Server.Bucket.WriteTagging = (ctx, t) => { calls++; return Task.CompletedTask; };
                        s.Server.Bucket.WriteVersioning = (ctx, v) => { calls++; return Task.CompletedTask; };
                        s.Server.Bucket.WriteLogging = (ctx, l) => { calls++; return Task.CompletedTask; };
                        s.Server.Bucket.WriteWebsite = (ctx, w) => { calls++; return Task.CompletedTask; };
                        s.Server.Object.WriteLegalHold = (ctx, l) => { calls++; return Task.CompletedTask; };
                        s.Server.Object.WriteRetention = (ctx, r) => { calls++; return Task.CompletedTask; };
                        s.Server.Object.DeleteMultiple = (ctx, d) => { calls++; return Task.FromResult(new DeleteResult()); };
                        s.Server.Object.CompleteMultipartUpload = (ctx, m) => { calls++; return Task.FromResult(new CompleteMultipartUploadResult()); };

                        BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s, captured[0], captured[1], "", ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(400, r.Status, "status: " + r.Body);
                        AssertHelper.StringContains(r.Body, "<Code>" + captured[2] + "</Code><Message>" + captured[3] + "</Message>", "code and message");
                        AssertHelper.AreEqual(0, calls, "callback not invoked");
                    }
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("InvalidPart's default message is Amazon S3's, with two spaces after the first sentence", async (ct) =>
            {
                AssertHelper.AreEqual(
                    "One or more of the specified parts could not be found.  The part may not have been uploaded, or the specified entity tag may not match the part's entity tag.",
                    new Error(ErrorCode.InvalidPart).Message, "message");
                await Task.CompletedTask.ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A callback can send MalformedTrailerError", async (ct) =>
            {
                using (S3TestServer s = new S3TestServer())
                {
                    s.Server.Object.Write = (ctx) => throw new S3Exception(new Error(ErrorCode.MalformedTrailerError));
                    BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s, "PUT", "/test-bucket/key.txt", "data", ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(400, r.Status, "status");
                    AssertHelper.StringContains(r.Body, "<Code>MalformedTrailerError</Code>", "code");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("New ErrorCode members are appended: existing values keep their numbers", async (ct) =>
            {
                int last = (int)ErrorCode.AuthorizationQueryParametersError;
                AssertHelper.AreEqual(last + 1, (int)ErrorCode.ConditionalRequestConflict, "ConditionalRequestConflict");
                AssertHelper.AreEqual(last + 2, (int)ErrorCode.MalformedTrailerError, "MalformedTrailerError");
                AssertHelper.AreEqual(last + 3, (int)ErrorCode.AccessControlListNotSupported, "AccessControlListNotSupported");
                AssertHelper.AreEqual(last + 4, (int)ErrorCode.NoSuchTagSet, "NoSuchTagSet");
                AssertHelper.AreEqual(last + 5, (int)ErrorCode.XAmzContentSHA256Mismatch, "XAmzContentSHA256Mismatch");
                AssertHelper.AreEqual(last + 6, (int)ErrorCode.InvalidTag, "InvalidTag");
                AssertHelper.AreEqual(0, (int)ErrorCode.AccessDenied, "first member unchanged");
                await Task.CompletedTask.ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("NoSuchTagSetError is sent as Amazon S3's NoSuchTagSet, naming the bucket", async (ct) =>
            {
                using (S3TestServer s = new S3TestServer())
                {
                    s.Server.Bucket.ReadTagging = (ctx) => throw new S3Exception(new Error(ErrorCode.NoSuchTagSetError));
                    BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s, "GET", "/test-bucket?tagging", null, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(404, r.Status, "status");
                    AssertHelper.StringContains(r.Body, "<Code>NoSuchTagSet</Code>", "wire code");
                    AssertHelper.StringDoesNotContain(r.Body, "NoSuchTagSetError", "old code not sent");
                    AssertHelper.StringContains(r.Body, "<BucketName>test-bucket</BucketName>", "bucket name");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("AWSSDK.S3 GetBucketTagging sees NoSuchTagSet", async (ct) =>
            {
                using (S3TestServer s = new S3TestServer())
                {
                    s.Server.Bucket.ReadTagging = (ctx) => throw new S3Exception(new Error(ErrorCode.NoSuchTagSet));
                    try
                    {
                        await s.S3Client.GetBucketTaggingAsync(new Amazon.S3.Model.GetBucketTaggingRequest { BucketName = "test-bucket" }, ct).ConfigureAwait(false);
                        throw new Exception("Expected AmazonS3Exception.");
                    }
                    catch (Amazon.S3.AmazonS3Exception e)
                    {
                        AssertHelper.AreEqual("NoSuchTagSet", e.ErrorCode, "SDK error code");
                        AssertHelper.AreEqual(404, (int)e.StatusCode, "SDK status");
                    }
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A callback can answer with any code, status, and message: Error(string, int, string)", async (ct) =>
            {
                using (S3TestServer s = new S3TestServer())
                {
                    s.Server.Object.Read = (ctx) => throw new S3Exception(new Error("SlowDown", 503, "Please reduce your request rate."));
                    BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s, "GET", "/test-bucket/key.txt", null, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(503, r.Status, "status");
                    AssertHelper.StringContains(r.Body, "<Error><Code>SlowDown</Code><Message>Please reduce your request rate.</Message>", "code and message");
                    AssertHelper.StringContains(r.Body, "<RequestId>", "request id");
                    AssertHelper.StringContains(r.Body, "<HostId>", "host id");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Error.CustomCode and the HttpStatusCode setter override a listed code", async (ct) =>
            {
                using (S3TestServer s = new S3TestServer())
                {
                    Func<Error> build = () =>
                    {
                        Error e = new Error(ErrorCode.InvalidRequest);
                        e.CustomCode = "InvalidObjectState";
                        e.HttpStatusCode = 403;
                        e.Message = "The operation is not valid for the object's storage class";
                        return e;
                    };

                    s.Server.Object.Read = (ctx) => throw new S3Exception(build());
                    s.Server.Object.Exists = (ctx) => throw new S3Exception(build());

                    BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s, "GET", "/test-bucket/key.txt", null, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(403, r.Status, "status");
                    AssertHelper.StringContains(r.Body, "<Code>InvalidObjectState</Code>", "custom code sent");
                    AssertHelper.StringDoesNotContain(r.Body, "<Code>InvalidRequest</Code>", "listed code not sent");

                    BucketLifecycleTests.Result head = await BucketLifecycleTests.SendAsync(s, "HEAD", "/test-bucket/key.txt", null, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(403, head.Status, "HEAD status");
                    AssertHelper.AreEqual("", head.Body, "HEAD body");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Error model: CustomCode, WireCode, and HttpStatusCode", async (ct) =>
            {
                Error listed = new Error("NoSuchKey", 404);
                AssertHelper.AreEqual(ErrorCode.NoSuchKey, listed.Code, "a listed name sets Code");
                AssertHelper.IsNull(listed.CustomCode, "no custom code");
                AssertHelper.AreEqual("The specified key does not exist.", listed.Message, "default message kept");

                Error custom = new Error("BrandNewError", 418);
                AssertHelper.AreEqual("BrandNewError", custom.CustomCode, "custom code");
                AssertHelper.AreEqual("BrandNewError", custom.WireCode, "wire code");
                AssertHelper.AreEqual(418, custom.HttpStatusCode, "status");
                AssertHelper.IsNull(custom.Message, "no message unless given");

                Error plainCustom = new Error();
                plainCustom.CustomCode = "Unlisted";
                AssertHelper.AreEqual(500, plainCustom.HttpStatusCode, "a custom code without a status is 500");

                AssertHelper.AreEqual("NoSuchTagSet", new Error(ErrorCode.NoSuchTagSetError).WireCode, "NoSuchTagSetError wire code");
                AssertHelper.AreEqual(404, new Error(ErrorCode.NoSuchTagSetError).HttpStatusCode, "NoSuchTagSetError status");

                Error parsed = SerializationHelper.DeserializeXml<Error>("<Error><Code>SomethingNew</Code><Message>m</Message></Error>");
                AssertHelper.AreEqual("SomethingNew", parsed.CustomCode, "unknown code read into CustomCode");
                Error parsedListed = SerializationHelper.DeserializeXml<Error>("<Error><Code>NoSuchTagSet</Code></Error>");
                AssertHelper.AreEqual(ErrorCode.NoSuchTagSet, parsedListed.Code, "listed code read into Code");
                AssertHelper.IsNull(parsedListed.CustomCode, "no custom code");

                string xml = SerializationHelper.SerializeXml(new Error(ErrorCode.AccessDenied));
                AssertHelper.StringContains(xml, "<Error><Code>AccessDenied</Code><Message>", "Code is the first element");
                AssertHelper.StringDoesNotContain(xml, "HttpStatusCode", "status is not serialized");

                bool threw = false;
                try { custom.HttpStatusCode = 99; } catch (ArgumentOutOfRangeException) { threw = true; }
                AssertHelper.IsTrue(threw, "status below 100 refused");

                threw = false;
                try { new Error((string)null, 400); } catch (ArgumentNullException) { threw = true; }
                AssertHelper.IsTrue(threw, "null code refused");
                await Task.CompletedTask.ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Error elements Header, MissingHeaderName, X-Amz-Expires, Expires, ServerTime serialize before RequestId", async (ct) =>
            {
                Error e = new Error(ErrorCode.AccessDenied);
                e.Message = "Request has expired";
                e.Header = "Transfer-Encoding";
                e.MissingHeaderName = "x-amz-acl";
                e.AmzExpires = "60";
                e.Expires = "2026-01-01T00:01:00Z";
                e.ServerTime = "2026-01-01T00:05:00Z";
                e.RequestId = "req";
                string xml = SerializationHelper.SerializeXml(e);
                AssertHelper.StringContains(xml,
                    "<Message>Request has expired</Message><Header>Transfer-Encoding</Header><MissingHeaderName>x-amz-acl</MissingHeaderName>"
                    + "<X-Amz-Expires>60</X-Amz-Expires><Expires>2026-01-01T00:01:00Z</Expires><ServerTime>2026-01-01T00:05:00Z</ServerTime><RequestId>req</RequestId>",
                    "element order");

                string bare = SerializationHelper.SerializeXml(new Error(ErrorCode.AccessDenied));
                AssertHelper.StringDoesNotContain(bare, "<Header>", "omitted when null");
                AssertHelper.StringDoesNotContain(bare, "<Expires>", "omitted when null");
                await Task.CompletedTask.ConfigureAwait(false);
            }, token).ConfigureAwait(false);
        }
    }
}
