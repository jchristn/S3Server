namespace Test.Shared.Tests
{
    using System;
    using System.Collections.Specialized;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// The request bodies of PutBucketAcl, PutObjectAcl, PutBucketOwnershipControls, and PutBucketLifecycleConfiguration:
    /// aws-chunked bodies are decoded (S3Request.DataAsBytes and DataAsString), and missing or conflicting bodies and
    /// headers get Amazon S3's answers.  Also CreateBucket's x-amz-object-ownership header.
    /// </summary>
    public static class AclAndOwnershipBodyTests
    {
        private const string _Ns = "http://s3.amazonaws.com/doc/2006-03-01/";

        private static readonly string _Acp =
            "<AccessControlPolicy xmlns=\"" + _Ns + "\"><Owner><ID>admin</ID><DisplayName>Administrator</DisplayName></Owner>"
            + "<AccessControlList><Grant><Grantee xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\" xsi:type=\"CanonicalUser\"><ID>admin</ID></Grantee>"
            + "<Permission>FULL_CONTROL</Permission></Grant></AccessControlList></AccessControlPolicy>";

        /// <summary>
        /// Run all tests.
        /// </summary>
        /// <param name="runner">Test runner.</param>
        /// <param name="server">S3 test server (unused; each test starts its own server).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task RunAllAsync(TestRunner runner, S3TestServer server, CancellationToken token = default)
        {
            foreach (string path in new[] { "/test-bucket?acl", "/test-bucket/key.txt?acl" })
            {
                string target = path.Contains("/key.txt") ? "PutObjectAcl" : "PutBucketAcl";

                await runner.RunTestAsync(target + " with an aws-chunked body passes the decoded policy to the callback", async (ct) =>
                {
                    using (Capture c = new Capture())
                    {
                        string framed = AwsChunked(_Acp, 37) + "x-amz-checksum-crc32:AAAAAA==\r\n\r\n";
                        BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(c.Server, "PUT", path, framed, ct,
                            "Content-Encoding", "aws-chunked",
                            "x-amz-content-sha256", "STREAMING-UNSIGNED-PAYLOAD-TRAILER",
                            "x-amz-decoded-content-length", Encoding.UTF8.GetByteCount(_Acp).ToString(),
                            "x-amz-trailer", "x-amz-checksum-crc32").ConfigureAwait(false);
                        AssertHelper.AreEqual(200, r.Status, "status: " + r.Body);
                        AssertHelper.IsNotNull(c.Policy, "policy decoded");
                        AssertHelper.AreEqual("admin", c.Policy.Owner.ID, "owner");
                        AssertHelper.AreEqual(1, c.Policy.Acl.Grants.Count, "grants");
                        AssertHelper.AreEqual(_Acp, c.BodySeen, "DataAsString is the decoded body");
                        AssertHelper.AreEqual("AAAAAA==", c.Trailers["x-amz-checksum-crc32"], "trailer");
                    }
                }, token).ConfigureAwait(false);

                await runner.RunTestAsync(target + " with no body and no ACL headers is 400 MissingSecurityHeader naming x-amz-acl", async (ct) =>
                {
                    using (Capture c = new Capture())
                    {
                        BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(c.Server, "PUT", path, "", ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(400, r.Status, "status");
                        AssertHelper.StringContains(r.Body, "<Code>MissingSecurityHeader</Code><Message>Your request was missing a required header</Message><MissingHeaderName>x-amz-acl</MissingHeaderName>", "error");
                        AssertHelper.AreEqual(0, c.Calls, "callback not invoked");
                    }
                }, token).ConfigureAwait(false);

                await runner.RunTestAsync(target + " with x-amz-acl and an x-amz-grant-* header is 400 InvalidRequest", async (ct) =>
                {
                    using (Capture c = new Capture())
                    {
                        BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(c.Server, "PUT", path, "", ct,
                            "x-amz-acl", "private", "x-amz-grant-read", "id=\"admin\"").ConfigureAwait(false);
                        AssertHelper.AreEqual(400, r.Status, "status");
                        AssertHelper.StringContains(r.Body, "<Code>InvalidRequest</Code><Message>Specifying both Canned ACLs and Header Grants is not allowed</Message>", "error");
                        AssertHelper.AreEqual(0, c.Calls, "callback not invoked");
                    }
                }, token).ConfigureAwait(false);

                await runner.RunTestAsync(target + " with x-amz-acl and a body is 400 UnexpectedContent", async (ct) =>
                {
                    using (Capture c = new Capture())
                    {
                        BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(c.Server, "PUT", path, _Acp, ct, "x-amz-acl", "private").ConfigureAwait(false);
                        AssertHelper.AreEqual(400, r.Status, "status");
                        AssertHelper.StringContains(r.Body, "<Code>UnexpectedContent</Code><Message>This request does not support content</Message>", "error");
                        AssertHelper.AreEqual(0, c.Calls, "callback not invoked");
                    }
                }, token).ConfigureAwait(false);

                await runner.RunTestAsync(target + " with a policy that has no Owner is 400 MalformedACLError", async (ct) =>
                {
                    using (Capture c = new Capture())
                    {
                        string noOwner = "<AccessControlPolicy xmlns=\"" + _Ns + "\"><AccessControlList></AccessControlList></AccessControlPolicy>";
                        BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(c.Server, "PUT", path, noOwner, ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(400, r.Status, "status");
                        AssertHelper.StringContains(r.Body, "<Code>MalformedACLError</Code>", "code");
                        AssertHelper.AreEqual(0, c.Calls, "callback not invoked");
                    }
                }, token).ConfigureAwait(false);

                await runner.RunTestAsync(target + " with only a grant header reaches the callback with a null policy", async (ct) =>
                {
                    using (Capture c = new Capture())
                    {
                        BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(c.Server, "PUT", path, "", ct, "x-amz-grant-full-control", "id=\"admin\"").ConfigureAwait(false);
                        AssertHelper.AreEqual(200, r.Status, "status");
                        AssertHelper.AreEqual(1, c.Calls, "callback invoked");
                        AssertHelper.IsNull(c.Policy, "no policy");
                    }
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("A malformed aws-chunked ACL body is 400 IncompleteBody", async (ct) =>
            {
                using (Capture c = new Capture())
                {
                    BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(c.Server, "PUT", "/test-bucket?acl", "zz\r\nnot a frame", ct,
                        "Content-Encoding", "aws-chunked", "x-amz-content-sha256", "STREAMING-UNSIGNED-PAYLOAD-TRAILER").ConfigureAwait(false);
                    AssertHelper.AreEqual(400, r.Status, "status");
                    AssertHelper.StringContains(r.Body, "<Code>IncompleteBody</Code>", "code");
                    AssertHelper.AreEqual(0, c.Calls, "callback not invoked");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("PutBucketOwnershipControls with an empty body is 400 MissingRequestBodyError", async (ct) =>
            {
                using (Capture c = new Capture())
                {
                    BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(c.Server, "PUT", "/test-bucket?ownershipControls", "", ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(400, r.Status, "status");
                    AssertHelper.StringContains(r.Body, "<Code>MissingRequestBodyError</Code>", "code");
                    AssertHelper.AreEqual(0, c.Calls, "callback not invoked");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("PutBucketOwnershipControls with an aws-chunked body (signed frames) is decoded", async (ct) =>
            {
                using (Capture c = new Capture())
                {
                    string xml = "<OwnershipControls xmlns=\"" + _Ns + "\"><Rule><ObjectOwnership>ObjectWriter</ObjectOwnership></Rule></OwnershipControls>";
                    string framed = AwsChunked(xml, 16, ";chunk-signature=" + new string('a', 64)) + "\r\n";
                    BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(c.Server, "PUT", "/test-bucket?ownershipControls", framed, ct,
                        "x-amz-content-sha256", "STREAMING-AWS4-HMAC-SHA256-PAYLOAD",
                        "x-amz-decoded-content-length", xml.Length.ToString()).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, r.Status, "status: " + r.Body);
                    AssertHelper.AreEqual(ObjectOwnershipEnum.ObjectWriter, c.Ownership.Rules[0].ObjectOwnership, "decoded rule");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("PutBucketLifecycleConfiguration with an aws-chunked body is decoded", async (ct) =>
            {
                using (S3TestServer s = new S3TestServer())
                {
                    string xml = "<LifecycleConfiguration xmlns=\"" + _Ns + "\"><Rule><ID>r</ID><Filter><Prefix>a/</Prefix></Filter><Status>Enabled</Status><Expiration><Days>3</Days></Expiration></Rule></LifecycleConfiguration>";
                    BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s, "PUT", "/test-bucket?lifecycle", AwsChunked(xml, 50) + "\r\n", ct,
                        "Content-Encoding", "aws-chunked", "x-amz-content-sha256", "STREAMING-UNSIGNED-PAYLOAD-TRAILER").ConfigureAwait(false);
                    AssertHelper.AreEqual(200, r.Status, "status: " + r.Body);
                    AssertHelper.AreEqual(3, s.LastLifecycle.Rules[0].Expiration.Days, "decoded days");
                }
            }, token).ConfigureAwait(false);

            foreach (string value in new[] { "RandomValue", "" })
            {
                await runner.RunTestAsync("CreateBucket with x-amz-object-ownership '" + value + "' is 400 InvalidArgument naming the header", async (ct) =>
                {
                    using (S3TestServer s = new S3TestServer())
                    {
                        bool called = false;
                        s.Server.Bucket.Write = async (ctx) => { called = true; };
                        BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s, "PUT", "/new-bucket", null, ct, "x-amz-object-ownership", value).ConfigureAwait(false);
                        AssertHelper.AreEqual(400, r.Status, "status");
                        AssertHelper.StringContains(r.Body, "<Code>InvalidArgument</Code><Message>Invalid x-amz-object-ownership header: " + value + "</Message>", "message");
                        AssertHelper.StringContains(r.Body, "<ArgumentName>x-amz-object-ownership</ArgumentName>", "argument name");
                        AssertHelper.IsFalse(called, "callback not invoked");
                    }
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("CreateBucket with a valid x-amz-object-ownership reaches the callback", async (ct) =>
            {
                using (S3TestServer s = new S3TestServer())
                {
                    string seen = null;
                    s.Server.Bucket.Write = async (ctx) => { seen = ctx.Request.RetrieveHeaderValue("x-amz-object-ownership"); };
                    BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s, "PUT", "/new-bucket", null, ct, "x-amz-object-ownership", "BucketOwnerPreferred").ConfigureAwait(false);
                    AssertHelper.AreEqual(200, r.Status, "status");
                    AssertHelper.AreEqual("BucketOwnerPreferred", seen, "header");
                }
            }, token).ConfigureAwait(false);
        }

        #region Helpers

        /// <summary>
        /// Frame text as aws-chunked frames of the given size, ending with the zero-length frame (trailers, if any, and the
        /// final CRLF are appended by the caller).
        /// </summary>
        private static string AwsChunked(string text, int size, string metadata = "")
        {
            byte[] data = Encoding.UTF8.GetBytes(text);
            StringBuilder sb = new StringBuilder();
            for (int offset = 0; offset < data.Length; offset += size)
            {
                int n = Math.Min(size, data.Length - offset);
                sb.Append(n.ToString("x")).Append(metadata).Append("\r\n");
                sb.Append(Encoding.UTF8.GetString(data, offset, n)).Append("\r\n");
            }

            sb.Append("0").Append(metadata).Append("\r\n");
            return sb.ToString();
        }

        private sealed class Capture : IDisposable
        {
            public S3TestServer Server { get; }
            public int Calls { get; private set; }
            public AccessControlPolicy Policy { get; private set; }
            public OwnershipControls Ownership { get; private set; }
            public string BodySeen { get; private set; }
            public NameValueCollection Trailers { get; private set; } = new NameValueCollection();

            public Capture()
            {
                Server = new S3TestServer();
                Server.Server.Bucket.WriteAcl = (ctx, acp) => Record(ctx, acp);
                Server.Server.Object.WriteAcl = (ctx, acp) => Record(ctx, acp);
                Server.Server.Bucket.WriteOwnershipControls = async (ctx, oc) =>
                {
                    Calls++;
                    Ownership = oc;
                };
            }

            private Task Record(S3Context ctx, AccessControlPolicy acp)
            {
                Calls++;
                Policy = acp;
                BodySeen = ctx.Request.DataAsString;
                Trailers = new NameValueCollection(ctx.Request.Trailers);
                return Task.CompletedTask;
            }

            public void Dispose()
            {
                Server.Dispose();
            }
        }

        #endregion
    }
}
