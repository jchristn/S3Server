namespace Test.Shared.Tests
{
    using System;
    using System.Collections.Concurrent;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Ownership controls callbacks, and requests naming an Amazon S3 subresource S3Server does not route: they are never
    /// handled as the plain bucket or object operation (DELETE /bucket?cors must not delete the bucket), and are answered
    /// with 501 NotImplemented, or 405 MethodNotAllowed where Amazon S3 does not accept the method on the subresource.
    /// Expected responses were recorded from Amazon S3 (us-west-1) on 2026-12-12.
    /// </summary>
    public static class SubresourceRoutingTests
    {
        /// <summary>
        /// Run all subresource routing tests.
        /// </summary>
        /// <param name="runner">Test runner.</param>
        /// <param name="server">S3 test server (unused; each test starts its own).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task RunAllAsync(TestRunner runner, S3TestServer server, CancellationToken token = default)
        {
            #region Ownership-Controls

            await runner.RunTestAsync("GET ?ownershipControls returns the callback's controls in Amazon S3's XML", async (ct) =>
            {
                using (RoutingServer s = new RoutingServer())
                {
                    s.Server.Server.Bucket.ReadOwnershipControls = async (ctx) => new OwnershipControls(ObjectOwnershipEnum.BucketOwnerEnforced);
                    Result r = await s.SendAsync("GET", "/test-bucket?ownershipControls", null, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, r.Status, "status");
                    AssertHelper.StringContains(r.Body, "<OwnershipControls xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Rule><ObjectOwnership>BucketOwnerEnforced</ObjectOwnership></Rule></OwnershipControls>", "body");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("GET ?ownershipControls with none is 404 OwnershipControlsNotFoundError naming the bucket", async (ct) =>
            {
                using (RoutingServer s = new RoutingServer())
                {
                    s.Server.Server.Bucket.ReadOwnershipControls = async (ctx) => throw new S3Exception(new Error(ErrorCode.OwnershipControlsNotFoundError));
                    Result r = await s.SendAsync("GET", "/test-bucket?ownershipControls", null, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(404, r.Status, "status");
                    AssertHelper.StringContains(r.Body, "<Code>OwnershipControlsNotFoundError</Code>", "code");
                    AssertHelper.StringContains(r.Body, "<Message>The bucket ownership controls were not found</Message>", "message");
                    AssertHelper.StringContains(r.Body, "<BucketName>test-bucket</BucketName>", "bucket name");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("PUT ?ownershipControls passes the parsed rule to the callback and answers 200", async (ct) =>
            {
                using (RoutingServer s = new RoutingServer())
                {
                    OwnershipControls seen = null;
                    s.Server.Server.Bucket.WriteOwnershipControls = async (ctx, oc) => { seen = oc; };
                    string body = "<OwnershipControls xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Rule><ObjectOwnership>ObjectWriter</ObjectOwnership></Rule></OwnershipControls>";
                    Result r = await s.SendAsync("PUT", "/test-bucket?ownershipControls", body, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, r.Status, "status");
                    AssertHelper.IsNotNull(seen, "callback invoked");
                    AssertHelper.AreEqual(ObjectOwnershipEnum.ObjectWriter, seen.Rules[0].ObjectOwnership, "rule");
                    AssertHelper.IsFalse(s.Called.ContainsKey("Bucket.Write"), "not routed to Bucket.Write");
                }
            }, token).ConfigureAwait(false);

            foreach (string bad in new[]
            {
                "<OwnershipControls xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Rule><ObjectOwnership>Nobody</ObjectOwnership></Rule></OwnershipControls>",
                "not xml"
            })
            {
                await runner.RunTestAsync("PUT ?ownershipControls with " + (bad.StartsWith("<") ? "an unknown ObjectOwnership" : "garbage") + " is 400 MalformedXML", async (ct) =>
                {
                    using (RoutingServer s = new RoutingServer())
                    {
                        bool called = false;
                        s.Server.Server.Bucket.WriteOwnershipControls = async (ctx, oc) => { called = true; };
                        Result r = await s.SendAsync("PUT", "/test-bucket?ownershipControls", bad, ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(400, r.Status, "status");
                        AssertHelper.StringContains(r.Body, "<Code>MalformedXML</Code>", "code");
                        AssertHelper.IsFalse(called, "callback not invoked");
                    }
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("DELETE ?ownershipControls answers 204 and does not delete the bucket", async (ct) =>
            {
                using (RoutingServer s = new RoutingServer())
                {
                    bool called = false;
                    s.Server.Server.Bucket.DeleteOwnershipControls = async (ctx) => { called = true; };
                    Result r = await s.SendAsync("DELETE", "/test-bucket?ownershipControls", null, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(204, r.Status, "status");
                    AssertHelper.IsTrue(called, "callback invoked");
                    AssertHelper.IsFalse(s.Called.ContainsKey("Bucket.Delete"), "bucket not deleted");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("AWSSDK.S3 Put, Get, and Delete BucketOwnershipControls round-trip", async (ct) =>
            {
                using (RoutingServer s = new RoutingServer())
                {
                    OwnershipControls stored = null;
                    s.Server.Server.Bucket.WriteOwnershipControls = async (ctx, oc) => { stored = oc; };
                    s.Server.Server.Bucket.ReadOwnershipControls = async (ctx) =>
                    {
                        if (stored == null) throw new S3Exception(new Error(ErrorCode.OwnershipControlsNotFoundError));
                        return stored;
                    };
                    s.Server.Server.Bucket.DeleteOwnershipControls = async (ctx) => { stored = null; };

                    Amazon.S3.Model.PutBucketOwnershipControlsRequest put = new Amazon.S3.Model.PutBucketOwnershipControlsRequest();
                    put.BucketName = "test-bucket";
                    put.OwnershipControls = new Amazon.S3.Model.OwnershipControls();
                    put.OwnershipControls.Rules = new System.Collections.Generic.List<Amazon.S3.Model.OwnershipControlsRule>
                    {
                        new Amazon.S3.Model.OwnershipControlsRule { ObjectOwnership = Amazon.S3.ObjectOwnership.BucketOwnerPreferred }
                    };
                    await s.Server.S3Client.PutBucketOwnershipControlsAsync(put, ct).ConfigureAwait(false);

                    Amazon.S3.Model.GetBucketOwnershipControlsResponse got = await s.Server.S3Client.GetBucketOwnershipControlsAsync(
                        new Amazon.S3.Model.GetBucketOwnershipControlsRequest { BucketName = "test-bucket" }, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual("BucketOwnerPreferred", got.OwnershipControls.Rules[0].ObjectOwnership.Value, "read back");

                    await s.Server.S3Client.DeleteBucketOwnershipControlsAsync(
                        new Amazon.S3.Model.DeleteBucketOwnershipControlsRequest { BucketName = "test-bucket" }, ct).ConfigureAwait(false);
                    AssertHelper.IsNull(stored, "deleted");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Ownership controls request types need the bucket ACP permissions", async (ct) =>
            {
                using (RoutingServer s = new RoutingServer())
                {
                    S3PermissionType read = S3PermissionType.NotApplicable;
                    S3PermissionType write = S3PermissionType.NotApplicable;
                    S3PermissionType delete = S3PermissionType.NotApplicable;
                    s.Server.Server.Bucket.ReadOwnershipControls = async (ctx) => { read = ctx.Request.PermissionsRequired; return new OwnershipControls(ObjectOwnershipEnum.ObjectWriter); };
                    s.Server.Server.Bucket.WriteOwnershipControls = async (ctx, oc) => { write = ctx.Request.PermissionsRequired; };
                    s.Server.Server.Bucket.DeleteOwnershipControls = async (ctx) => { delete = ctx.Request.PermissionsRequired; };
                    await s.SendAsync("GET", "/test-bucket?ownershipControls", null, ct).ConfigureAwait(false);
                    await s.SendAsync("PUT", "/test-bucket?ownershipControls", "<OwnershipControls><Rule><ObjectOwnership>ObjectWriter</ObjectOwnership></Rule></OwnershipControls>", ct).ConfigureAwait(false);
                    await s.SendAsync("DELETE", "/test-bucket?ownershipControls", null, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(S3PermissionType.BucketReadAcp, read, "read");
                    AssertHelper.AreEqual(S3PermissionType.BucketWriteAcp, write, "write");
                    AssertHelper.AreEqual(S3PermissionType.BucketWriteAcp, delete, "delete");
                }
            }, token).ConfigureAwait(false);

            #endregion

            #region Unsupported-Subresources

            foreach (string[] c in new[]
            {
                new[] { "DELETE", "/test-bucket?cors", "Bucket.Delete" },
                new[] { "GET", "/test-bucket?cors", "Bucket.Read" },
                new[] { "PUT", "/test-bucket?replication", "Bucket.Write" },
                new[] { "DELETE", "/test-bucket?policy", "Bucket.Delete" },
                new[] { "GET", "/test-bucket?encryption", "Bucket.Read" },
                new[] { "DELETE", "/test-bucket/key.txt?cors", "Object.Delete" },
                new[] { "GET", "/test-bucket/key.txt?attributes", "Object.Read" },
                new[] { "POST", "/test-bucket/key.txt?select", null }
            })
            {
                string method = c[0];
                string path = c[1];
                string plain = c[2];
                await runner.RunTestAsync(method + " " + path + " is 501 NotImplemented, never " + (plain ?? "a plain operation"), async (ct) =>
                {
                    using (RoutingServer s = new RoutingServer())
                    {
                        Result r = await s.SendAsync(method, path, method == "PUT" ? "<x/>" : null, ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(501, r.Status, "status");
                        AssertHelper.StringContains(r.Body, "<Code>NotImplemented</Code>", "code");
                        AssertHelper.AreEqual(0, s.Called.Count, "no callback ran: " + String.Join(",", s.Called.Keys));
                    }
                }, token).ConfigureAwait(false);
            }

            foreach (string[] c in new[]
            {
                new[] { "DELETE", "/test-bucket?versioning", "VERSIONING" },
                new[] { "DELETE", "/test-bucket?location", "LOCATION" },
                new[] { "DELETE", "/test-bucket?uploads", "UPLOADS" },
                new[] { "DELETE", "/test-bucket?logging", "LOGGING_STATUS" },
                new[] { "PUT", "/test-bucket?location", "LOCATION" },
                new[] { "PUT", "/test-bucket?uploads", "UPLOADS" },
                new[] { "PUT", "/test-bucket?versions", "BUCKETVERSIONS" },
                new[] { "GET", "/test-bucket?delete", "MULTI_OBJECT_DELETE" },
                new[] { "POST", "/test-bucket?cors", "CORS" },
                new[] { "GET", "/test-bucket?torrent", "TORRENT" },
                new[] { "DELETE", "/test-bucket/key.txt?legal-hold", "OBJECT_LOCK_LEGALHOLD" },
                new[] { "DELETE", "/test-bucket/key.txt?retention", "OBJECT_LOCK_RETENTION" },
                new[] { "PUT", "/test-bucket/key.txt?restore", "RESTORE" },
                new[] { "GET", "/test-bucket/key.txt?restore", "RESTORE" }
            })
            {
                string method = c[0];
                string path = c[1];
                string resourceType = c[2];
                await runner.RunTestAsync(method + " " + path + " is 405 MethodNotAllowed with ResourceType " + resourceType, async (ct) =>
                {
                    using (RoutingServer s = new RoutingServer())
                    {
                        Result r = await s.SendAsync(method, path, method == "PUT" ? "<x/>" : null, ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(405, r.Status, "status");
                        AssertHelper.StringContains(r.Body, "<Code>MethodNotAllowed</Code>", "code");
                        AssertHelper.StringContains(r.Body, "<Message>The specified method is not allowed against this resource.</Message>", "message");
                        AssertHelper.StringContains(r.Body, "<Method>" + method + "</Method><ResourceType>" + resourceType + "</ResourceType>", "details");
                        AssertHelper.AreEqual(0, s.Called.Count, "no callback ran: " + String.Join(",", s.Called.Keys));
                    }
                }, token).ConfigureAwait(false);
            }

            foreach (string path in new[] { "/test-bucket?cors", "/test-bucket/key.txt?tagging" })
            {
                await runner.RunTestAsync("HEAD " + path + " is 405 with no body", async (ct) =>
                {
                    using (RoutingServer s = new RoutingServer())
                    {
                        Result r = await s.SendAsync("HEAD", path, null, ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(405, r.Status, "status");
                        AssertHelper.AreEqual(0, s.Called.Count, "no callback ran");
                    }
                }, token).ConfigureAwait(false);
            }

            foreach (string[] c in new[]
            {
                new[] { "GET", "/test-bucket?foo", "Bucket.Read" },
                new[] { "GET", "/test-bucket/key.txt?foo=bar", "Object.Read" }
            })
            {
                string method = c[0];
                string path = c[1];
                string expected = c[2];
                await runner.RunTestAsync(method + " " + path + " is still " + expected + ", as on Amazon S3", async (ct) =>
                {
                    using (RoutingServer s = new RoutingServer())
                    {
                        Result r = await s.SendAsync(method, path, null, ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(200, r.Status, "status");
                        AssertHelper.IsTrue(s.Called.ContainsKey(expected), expected + " ran");
                    }
                }, token).ConfigureAwait(false);
            }

            foreach (string[] c in new[]
            {
                new[] { "GET", "/test-bucket/key.txt?versioning", "Bucket.ReadVersioning" },
                new[] { "DELETE", "/test-bucket/key.txt?website", "Bucket.DeleteWebsite" },
                new[] { "GET", "/test-bucket/key.txt?location", "Bucket.ReadLocation" }
            })
            {
                string method = c[0];
                string path = c[1];
                string expected = c[2];
                await runner.RunTestAsync(method + " " + path + " is the bucket operation " + expected + ", as on Amazon S3, and leaves the object alone", async (ct) =>
                {
                    using (RoutingServer s = new RoutingServer())
                    {
                        string seenKey = "unset";
                        s.Server.Server.Bucket.ReadVersioning = async (ctx) => { seenKey = ctx.Request.Key; s.Called["Bucket.ReadVersioning"] = true; return new VersioningConfiguration(); };
                        s.Server.Server.Bucket.DeleteWebsite = async (ctx) => { seenKey = ctx.Request.Key; s.Called["Bucket.DeleteWebsite"] = true; };
                        s.Server.Server.Bucket.ReadLocation = async (ctx) => { seenKey = ctx.Request.Key; s.Called["Bucket.ReadLocation"] = true; return new LocationConstraint("us-west-1"); };
                        Result r = await s.SendAsync(method, path, null, ct).ConfigureAwait(false);
                        AssertHelper.IsTrue(r.Status < 300, "status " + r.Status);
                        AssertHelper.IsTrue(s.Called.ContainsKey(expected), expected + " ran: " + String.Join(",", s.Called.Keys));
                        AssertHelper.IsFalse(s.Called.ContainsKey("Object.Read") || s.Called.ContainsKey("Object.Delete"), "no object operation");
                        AssertHelper.IsNull(seenKey, "Key is null for the bucket operation");
                    }
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("PUT /bucket/key?versioning is PutBucketVersioning: a bad body is 400 MalformedXML, as on Amazon S3, and no object is written", async (ct) =>
            {
                using (RoutingServer s = new RoutingServer())
                {
                    s.Server.Server.Bucket.WriteVersioning = async (ctx, vc) => { s.Called["Bucket.WriteVersioning"] = true; };
                    Result r = await s.SendAsync("PUT", "/test-bucket/key.txt?versioning", "<x/>", ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(400, r.Status, "status");
                    AssertHelper.StringContains(r.Body, "<Code>MalformedXML</Code>", "code");
                    AssertHelper.IsFalse(s.Called.ContainsKey("Object.Write"), "no object written");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("DELETE /bucket/key?cors is never DeleteObject", async (ct) =>
            {
                using (RoutingServer s = new RoutingServer())
                {
                    Result r = await s.SendAsync("DELETE", "/test-bucket/key.txt?cors", null, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(501, r.Status, "status");
                    AssertHelper.AreEqual(0, s.Called.Count, "no callback ran");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("GET with a Range header and ?tagging routes to Object.ReadTagging", async (ct) =>
            {
                using (RoutingServer s = new RoutingServer())
                {
                    s.Server.Server.Object.ReadTagging = async (ctx) => { s.Called["Object.ReadTagging"] = true; return new Tagging(); };
                    Result r = await s.SendAsync("GET", "/test-bucket/key.txt?tagging", null, ct, "bytes=0-1").ConfigureAwait(false);
                    AssertHelper.AreEqual(200, r.Status, "status");
                    AssertHelper.IsTrue(s.Called.ContainsKey("Object.ReadTagging"), "Object.ReadTagging ran");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("An unsupported subresource reaches DefaultRequestHandler with UnsupportedSubresource set", async (ct) =>
            {
                string seenSubresource = null;
                S3RequestType seenType = S3RequestType.Unknown;
                using (RoutingServer s = new RoutingServer(settings => settings.DefaultRequestHandler = async (ctx) =>
                {
                    seenSubresource = ctx.Request.UnsupportedSubresource;
                    seenType = ctx.Request.RequestType;
                    ctx.Response.StatusCode = 204;
                    await ctx.Response.Send().ConfigureAwait(false);
                }))
                {
                    Result r = await s.SendAsync("DELETE", "/test-bucket?cors", null, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(204, r.Status, "status");
                    AssertHelper.AreEqual("cors", seenSubresource, "UnsupportedSubresource");
                    AssertHelper.AreEqual(S3RequestType.Unsupported, seenType, "RequestType");
                    AssertHelper.AreEqual(0, s.Called.Count, "bucket not deleted");
                }
            }, token).ConfigureAwait(false);

            #endregion
        }

        #region Helpers

        private sealed class Result
        {
            public int Status { get; set; }
            public string Body { get; set; } = "";
        }

        private sealed class RoutingServer : IDisposable
        {
            public S3TestServer Server { get; private set; }
            public ConcurrentDictionary<string, bool> Called { get; } = new ConcurrentDictionary<string, bool>();

            public RoutingServer(Action<S3ServerSettings> configure = null)
            {
                Server = new S3TestServer(configure: settings =>
                {
                    settings.DefaultRequestHandler = null;
                    configure?.Invoke(settings);
                });

                S3Server srv = Server.Server;
                srv.Bucket.Read = async (ctx) => { Called["Bucket.Read"] = true; return new ListBucketResult(); };
                srv.Bucket.Write = async (ctx) => { Called["Bucket.Write"] = true; };
                srv.Bucket.Delete = async (ctx) => { Called["Bucket.Delete"] = true; };
                srv.Bucket.Exists = async (ctx) => { Called["Bucket.Exists"] = true; return true; };
                srv.Object.Read = async (ctx) => { Called["Object.Read"] = true; return new S3Object("key.txt", "1", true, DateTime.UtcNow, "\"e\"", 0, null, "", "text/plain"); };
                srv.Object.ReadRange = async (ctx) => { Called["Object.ReadRange"] = true; return null; };
                srv.Object.Write = async (ctx) => { Called["Object.Write"] = true; };
                srv.Object.Delete = async (ctx) => { Called["Object.Delete"] = true; };
                srv.Object.Exists = async (ctx) => { Called["Object.Exists"] = true; return null; };
            }

            public async Task<Result> SendAsync(string method, string pathAndQuery, string body, CancellationToken token, string range = null)
            {
                using (HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(method), Server.BaseUrl + pathAndQuery))
                {
                    if (body != null) request.Content = new StringContent(body, Encoding.UTF8, "application/xml");
                    if (range != null) request.Headers.TryAddWithoutValidation("Range", range);
                    using (HttpResponseMessage response = await Server.HttpClient.SendAsync(request, token).ConfigureAwait(false))
                    {
                        Result r = new Result();
                        r.Status = (int)response.StatusCode;
                        r.Body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        return r;
                    }
                }
            }

            public void Dispose()
            {
                Server?.Dispose();
            }
        }

        #endregion
    }
}
