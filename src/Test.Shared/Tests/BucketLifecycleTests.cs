namespace Test.Shared.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using Amazon.S3.Model;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Bucket lifecycle configuration: GetBucketLifecycleConfiguration, PutBucketLifecycleConfiguration, and
    /// DeleteBucketLifecycle (Bucket.ReadLifecycle, Bucket.WriteLifecycle, Bucket.DeleteLifecycle), the LifecycleConfiguration
    /// model's Amazon S3 XML, NoSuchLifecycleConfiguration, and the checks S3Server makes before the write callback.
    /// </summary>
    public static class BucketLifecycleTests
    {
        private const string _Ns = "http://s3.amazonaws.com/doc/2006-03-01/";

        /// <summary>
        /// Run all bucket lifecycle tests.
        /// </summary>
        /// <param name="runner">Test runner.</param>
        /// <param name="server">S3 test server.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task RunAllAsync(TestRunner runner, S3TestServer server, CancellationToken token = default)
        {
            await runner.RunTestAsync("AWSSDK.S3 Put, Get, and Delete LifecycleConfiguration round-trip", async (ct) =>
            {
                string bucket = "lifecycle-sdk";
                PutLifecycleConfigurationRequest put = new PutLifecycleConfigurationRequest();
                put.BucketName = bucket;
                put.Configuration = new Amazon.S3.Model.LifecycleConfiguration
                {
                    Rules = new List<Amazon.S3.Model.LifecycleRule>
                    {
                        new Amazon.S3.Model.LifecycleRule
                        {
                            Id = "logs",
                            Status = Amazon.S3.LifecycleRuleStatus.Enabled,
                            Filter = new Amazon.S3.Model.LifecycleFilter { LifecycleFilterPredicate = new LifecyclePrefixPredicate { Prefix = "logs/" } },
                            Expiration = new Amazon.S3.Model.LifecycleRuleExpiration { Days = 30 },
                            NoncurrentVersionExpiration = new LifecycleRuleNoncurrentVersionExpiration { NoncurrentDays = 7 },
                            AbortIncompleteMultipartUpload = new LifecycleRuleAbortIncompleteMultipartUpload { DaysAfterInitiation = 2 }
                        }
                    }
                };

                await server.S3Client.PutLifecycleConfigurationAsync(put, ct).ConfigureAwait(false);

                S3ServerLibrary.S3Objects.LifecycleConfiguration stored = server.LastLifecycle;
                AssertHelper.IsNotNull(stored, "callback received the configuration");
                AssertHelper.AreEqual(1, stored.Rules.Count, "rules");
                AssertHelper.AreEqual("logs", stored.Rules[0].ID, "ID");
                AssertHelper.AreEqual("logs/", stored.Rules[0].Filter.Prefix, "prefix");
                AssertHelper.AreEqual(30, stored.Rules[0].Expiration.Days, "days");
                AssertHelper.AreEqual(7, stored.Rules[0].NoncurrentVersionExpiration.NoncurrentDays, "noncurrent days");
                AssertHelper.AreEqual(2, stored.Rules[0].AbortIncompleteMultipartUpload.DaysAfterInitiation, "abort days");

                GetLifecycleConfigurationResponse got = await server.S3Client.GetLifecycleConfigurationAsync(bucket, ct).ConfigureAwait(false);
                AssertHelper.AreEqual(1, got.Configuration.Rules.Count, "read back rules");
                Amazon.S3.Model.LifecycleRule rule = got.Configuration.Rules[0];
                AssertHelper.AreEqual("logs", rule.Id, "read back ID");
                AssertHelper.AreEqual(30, rule.Expiration.Days, "read back days");
                AssertHelper.AreEqual(7, rule.NoncurrentVersionExpiration.NoncurrentDays, "read back noncurrent days");
                AssertHelper.AreEqual(2, rule.AbortIncompleteMultipartUpload.DaysAfterInitiation, "read back abort days");
                AssertHelper.AreEqual("logs/", ((LifecyclePrefixPredicate)rule.Filter.LifecycleFilterPredicate).Prefix, "read back prefix");

                await server.S3Client.DeleteLifecycleConfigurationAsync(bucket, ct).ConfigureAwait(false);
                Result after = await SendAsync(server, "GET", "/" + bucket + "?lifecycle", null, ct).ConfigureAwait(false);
                AssertHelper.AreEqual(404, after.Status, "deleted");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("GET ?lifecycle with none is 404 NoSuchLifecycleConfiguration naming the bucket", async (ct) =>
            {
                Result r = await SendAsync(server, "GET", "/lifecycle-none?lifecycle", null, ct).ConfigureAwait(false);
                AssertHelper.AreEqual(404, r.Status, "status");
                AssertHelper.StringContains(r.Body, "<Code>NoSuchLifecycleConfiguration</Code>", "code");
                AssertHelper.StringContains(r.Body, "<Message>The lifecycle configuration does not exist</Message>", "message");
                AssertHelper.StringContains(r.Body, "<BucketName>lifecycle-none</BucketName>", "bucket name");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("GET ?lifecycle returns Amazon S3's XML and the transition size header", async (ct) =>
            {
                string body = "<LifecycleConfiguration xmlns=\"" + _Ns + "\"><Rule><ID>wholebucket</ID><Filter><Prefix></Prefix></Filter><Status>Enabled</Status><Expiration><Days>7</Days></Expiration></Rule></LifecycleConfiguration>";
                Result put = await SendAsync(server, "PUT", "/lifecycle-xml?lifecycle", body, ct).ConfigureAwait(false);
                AssertHelper.AreEqual(200, put.Status, "put status: " + put.Body);
                AssertHelper.AreEqual("all_storage_classes_128K", put.Header("x-amz-transition-default-minimum-object-size"), "put header");
                AssertHelper.AreEqual("", server.LastLifecycle.Rules[0].Filter.Prefix, "empty prefix kept");

                Result get = await SendAsync(server, "GET", "/lifecycle-xml?lifecycle", null, ct).ConfigureAwait(false);
                AssertHelper.AreEqual(200, get.Status, "get status");
                AssertHelper.StringContains(get.Body, body, "body");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("PUT ?lifecycle echoes x-amz-transition-default-minimum-object-size and GET returns it", async (ct) =>
            {
                Result put = await SendAsync(server, "PUT", "/lifecycle-size?lifecycle", Rule("<ID>a</ID><Filter/><Status>Enabled</Status><Expiration><Days>1</Days></Expiration>"), ct,
                    "x-amz-transition-default-minimum-object-size", "varies_by_storage_class").ConfigureAwait(false);
                AssertHelper.AreEqual(200, put.Status, "status");
                AssertHelper.AreEqual("varies_by_storage_class", put.Header("x-amz-transition-default-minimum-object-size"), "put header");
                AssertHelper.AreEqual("varies_by_storage_class", server.LastLifecycle.TransitionDefaultMinimumObjectSize, "model");

                Result get = await SendAsync(server, "GET", "/lifecycle-size?lifecycle", null, ct).ConfigureAwait(false);
                AssertHelper.AreEqual("varies_by_storage_class", get.Header("x-amz-transition-default-minimum-object-size"), "get header");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Lifecycle Date, transitions, tags, and sizes serialize in Amazon S3's form", async (ct) =>
            {
                S3ServerLibrary.S3Objects.LifecycleConfiguration config = new S3ServerLibrary.S3Objects.LifecycleConfiguration();
                S3ServerLibrary.S3Objects.LifecycleRule rule = new S3ServerLibrary.S3Objects.LifecycleRule();
                rule.ID = "archive";
                rule.Filter = new LifecycleRuleFilter();
                rule.Filter.And = new S3ServerLibrary.S3Objects.LifecycleRuleAndOperator();
                rule.Filter.And.Prefix = "docs/";
                rule.Filter.And.Tags.Add(new S3ServerLibrary.S3Objects.Tag("class", "cold"));
                rule.Filter.And.ObjectSizeGreaterThan = 1024;
                rule.Status = LifecycleRuleStatusEnum.Disabled;
                rule.Transitions.Add(new S3ServerLibrary.S3Objects.LifecycleTransition { Days = 30, StorageClass = "GLACIER" });
                rule.Expiration = new LifecycleExpiration { Date = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
                rule.NoncurrentVersionTransitions.Add(new NoncurrentVersionTransition { NoncurrentDays = 10, StorageClass = "STANDARD_IA" });
                rule.NoncurrentVersionExpiration = new NoncurrentVersionExpiration { NewerNoncurrentVersions = 3, NoncurrentDays = 60 };
                config.Rules.Add(rule);

                string xml = SerializationHelper.SerializeXml(config);
                AssertHelper.StringContains(xml,
                    "<Rule><ID>archive</ID><Filter><And><Prefix>docs/</Prefix><Tag><Key>class</Key><Value>cold</Value></Tag><ObjectSizeGreaterThan>1024</ObjectSizeGreaterThan></And></Filter>"
                    + "<Status>Disabled</Status><Transition><Days>30</Days><StorageClass>GLACIER</StorageClass></Transition>"
                    + "<Expiration><Date>2030-01-01T00:00:00.000Z</Date></Expiration>"
                    + "<NoncurrentVersionTransition><NoncurrentDays>10</NoncurrentDays><StorageClass>STANDARD_IA</StorageClass></NoncurrentVersionTransition>"
                    + "<NoncurrentVersionExpiration><NoncurrentDays>60</NoncurrentDays><NewerNoncurrentVersions>3</NewerNoncurrentVersions></NoncurrentVersionExpiration></Rule>",
                    "rule XML");

                S3ServerLibrary.S3Objects.LifecycleConfiguration back = SerializationHelper.DeserializeXml<S3ServerLibrary.S3Objects.LifecycleConfiguration>(xml);
                AssertHelper.AreEqual(new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc), back.Rules[0].Expiration.Date.Value.ToUniversalTime(), "date round-trip");
                AssertHelper.AreEqual("cold", back.Rules[0].Filter.And.Tags[0].Value, "tag round-trip");
                AssertHelper.AreEqual(1024L, back.Rules[0].Filter.And.ObjectSizeGreaterThan, "size round-trip");
                AssertHelper.AreEqual(LifecycleRuleStatusEnum.Disabled, back.Rules[0].Status, "status round-trip");
                back.Validate();
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Legacy rule Prefix and ExpiredObjectDeleteMarker are accepted", async (ct) =>
            {
                Result put = await SendAsync(server, "PUT", "/lifecycle-legacy?lifecycle",
                    Rule("<ID>old</ID><Prefix>tmp/</Prefix><Status>Enabled</Status><Expiration><ExpiredObjectDeleteMarker>true</ExpiredObjectDeleteMarker></Expiration>"), ct).ConfigureAwait(false);
                AssertHelper.AreEqual(200, put.Status, "status: " + put.Body);
                AssertHelper.AreEqual("tmp/", server.LastLifecycle.Rules[0].Prefix, "prefix");
                AssertHelper.AreEqual(true, server.LastLifecycle.Rules[0].Expiration.ExpiredObjectDeleteMarker, "marker");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("PUT ?lifecycle with an empty body is 400 MissingRequestBodyError and the callback does not run", async (ct) =>
            {
                server.Server.Bucket.WriteLifecycle = WrapWrite(server, out Func<bool> called);
                try
                {
                    Result r = await SendAsync(server, "PUT", "/lifecycle-empty?lifecycle", "", ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(400, r.Status, "status");
                    AssertHelper.StringContains(r.Body, "<Code>MissingRequestBodyError</Code>", "code");
                    AssertHelper.IsFalse(called(), "callback not invoked");
                }
                finally
                {
                    RestoreWrite(server);
                }
            }, token).ConfigureAwait(false);

            // Body, status, code, and (optionally) ArgumentName.  Amazon S3's answers for each.
            string[][] rejected = new[]
            {
                new[] { "not xml", "400", "MalformedXML", null },
                new[] { "<LifecycleConfiguration xmlns=\"" + _Ns + "\"></LifecycleConfiguration>", "400", "MalformedXML", null },
                new[] { Rule("<ID>a</ID><Status>Enabled</Status><Expiration><Days>1</Days></Expiration>"), "400", "MalformedXML", null },
                new[] { Rule("<ID>a</ID><Prefix>x</Prefix><Filter><Prefix>x</Prefix></Filter><Status>Enabled</Status><Expiration><Days>1</Days></Expiration>"), "400", "MalformedXML", null },
                new[] { Rule("<ID>a</ID><Filter><Prefix>x</Prefix><ObjectSizeLessThan>10</ObjectSizeLessThan></Filter><Status>Enabled</Status><Expiration><Days>1</Days></Expiration>"), "400", "MalformedXML", null },
                new[] { Rule("<ID>a</ID><Filter/><Status>Enabled</Status><Expiration><Days>1</Days><ExpiredObjectDeleteMarker>true</ExpiredObjectDeleteMarker></Expiration>"), "400", "MalformedXML", null },
                new[] { Rule("<ID>a</ID><Filter/><Status>Enabled</Status><NoncurrentVersionExpiration></NoncurrentVersionExpiration>"), "400", "MalformedXML", null },
                new[] { Rule("<ID>a</ID><Filter/><Status>Enabled</Status><AbortIncompleteMultipartUpload></AbortIncompleteMultipartUpload>"), "400", "MalformedXML", null },
                new[] { Rule("<ID>a</ID><Filter/><Status>Sometimes</Status><Expiration><Days>1</Days></Expiration>"), "400", "MalformedXML", null },
                new[] { Rule("<ID>a</ID><Filter/><Status>Enabled</Status><Expiration><Days>0</Days></Expiration>"), "400", "InvalidArgument", null },
                new[] { Rule("<ID>a</ID><Filter/><Status>Enabled</Status><Expiration><Date>2030-01-01T12:00:00Z</Date></Expiration>"), "400", "InvalidArgument", "Date" },
                new[] { Rule("<ID>" + new string('i', 256) + "</ID><Filter/><Status>Enabled</Status><Expiration><Days>1</Days></Expiration>"), "400", "InvalidArgument", "ID" },
                new[] { "<LifecycleConfiguration xmlns=\"" + _Ns + "\"><Rule><ID>a</ID><Filter/><Status>Enabled</Status><Expiration><Days>1</Days></Expiration></Rule><Rule><ID>a</ID><Filter/><Status>Enabled</Status><Expiration><Days>2</Days></Expiration></Rule></LifecycleConfiguration>", "400", "InvalidArgument", "ID" },
                new[] { Rule("<ID>a</ID><Filter><And><Tag><Key>k</Key><Value>1</Value></Tag><Tag><Key>k</Key><Value>2</Value></Tag></And></Filter><Status>Enabled</Status><Expiration><Days>1</Days></Expiration>"), "400", "InvalidRequest", null }
            };

            for (int i = 0; i < rejected.Length; i++)
            {
                string[] c = rejected[i];
                await runner.RunTestAsync("PUT ?lifecycle rejection " + (i + 1) + " is " + c[1] + " " + c[2] + (c[3] != null ? " naming " + c[3] : "") + ", before the callback", async (ct) =>
                {
                    server.Server.Bucket.WriteLifecycle = WrapWrite(server, out Func<bool> called);
                    try
                    {
                        Result r = await SendAsync(server, "PUT", "/lifecycle-bad?lifecycle", c[0], ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(Int32.Parse(c[1]), r.Status, "status: " + r.Body);
                        AssertHelper.StringContains(r.Body, "<Code>" + c[2] + "</Code>", "code");
                        if (c[3] != null) AssertHelper.StringContains(r.Body, "<ArgumentName>" + c[3] + "</ArgumentName>", "argument name");
                        AssertHelper.IsFalse(called(), "callback not invoked");
                    }
                    finally
                    {
                        RestoreWrite(server);
                    }
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("PUT ?lifecycle with an unknown x-amz-transition-default-minimum-object-size is 400 InvalidRequest", async (ct) =>
            {
                Result r = await SendAsync(server, "PUT", "/lifecycle-badsize?lifecycle", Rule("<ID>a</ID><Filter/><Status>Enabled</Status><Expiration><Days>1</Days></Expiration>"), ct,
                    "x-amz-transition-default-minimum-object-size", "tiny").ConfigureAwait(false);
                AssertHelper.AreEqual(400, r.Status, "status");
                AssertHelper.StringContains(r.Body, "<Code>InvalidRequest</Code>", "code");
                AssertHelper.StringContains(r.Body, "Invalid TransitionDefaultMinimumObjectSize found: tiny", "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("DELETE ?lifecycle answers 204, also with none, and never deletes the bucket", async (ct) =>
            {
                await SendAsync(server, "PUT", "/lifecycle-del?lifecycle", Rule("<ID>a</ID><Filter/><Status>Enabled</Status><Expiration><Days>1</Days></Expiration>"), ct).ConfigureAwait(false);
                Result first = await SendAsync(server, "DELETE", "/lifecycle-del?lifecycle", null, ct).ConfigureAwait(false);
                AssertHelper.AreEqual(204, first.Status, "first delete");
                Result second = await SendAsync(server, "DELETE", "/lifecycle-del?lifecycle", null, ct).ConfigureAwait(false);
                AssertHelper.AreEqual(204, second.Status, "second delete");
                Result get = await SendAsync(server, "GET", "/lifecycle-del?lifecycle", null, ct).ConfigureAwait(false);
                AssertHelper.AreEqual(404, get.Status, "gone");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Lifecycle request types: bucket read for GET, bucket write for PUT and DELETE", async (ct) =>
            {
                List<string> seen = new List<string>();
                Func<S3Context, Task<S3ServerLibrary.S3Objects.LifecycleConfiguration>> read = server.Server.Bucket.ReadLifecycle;
                Func<S3Context, S3ServerLibrary.S3Objects.LifecycleConfiguration, Task> write = server.Server.Bucket.WriteLifecycle;
                Func<S3Context, Task> delete = server.Server.Bucket.DeleteLifecycle;
                server.Server.Bucket.ReadLifecycle = async (ctx) => { seen.Add(ctx.Request.RequestType + ":" + ctx.Request.PermissionsRequired); return null; };
                server.Server.Bucket.WriteLifecycle = async (ctx, l) => { seen.Add(ctx.Request.RequestType + ":" + ctx.Request.PermissionsRequired); };
                server.Server.Bucket.DeleteLifecycle = async (ctx) => { seen.Add(ctx.Request.RequestType + ":" + ctx.Request.PermissionsRequired); };
                try
                {
                    await SendAsync(server, "GET", "/lifecycle-perm?lifecycle", null, ct).ConfigureAwait(false);
                    await SendAsync(server, "PUT", "/lifecycle-perm?lifecycle", Rule("<ID>a</ID><Filter/><Status>Enabled</Status><Expiration><Days>1</Days></Expiration>"), ct).ConfigureAwait(false);
                    await SendAsync(server, "DELETE", "/lifecycle-perm/some-key?lifecycle", null, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(
                        "BucketReadLifecycle:BucketRead|BucketWriteLifecycle:BucketWrite|BucketDeleteLifecycle:BucketWrite",
                        String.Join("|", seen),
                        "request types and permissions (a key with ?lifecycle is the bucket request)");
                }
                finally
                {
                    server.Server.Bucket.ReadLifecycle = read;
                    server.Server.Bucket.WriteLifecycle = write;
                    server.Server.Bucket.DeleteLifecycle = delete;
                }
            }, token).ConfigureAwait(false);
        }

        #region Helpers

        private static Func<S3Context, S3ServerLibrary.S3Objects.LifecycleConfiguration, Task> _SavedWrite = null;

        private static Func<S3Context, S3ServerLibrary.S3Objects.LifecycleConfiguration, Task> WrapWrite(S3TestServer server, out Func<bool> called)
        {
            _SavedWrite = server.Server.Bucket.WriteLifecycle;
            bool[] flag = new bool[1];
            called = () => flag[0];
            return async (ctx, l) => { flag[0] = true; };
        }

        private static void RestoreWrite(S3TestServer server)
        {
            if (_SavedWrite != null) server.Server.Bucket.WriteLifecycle = _SavedWrite;
            _SavedWrite = null;
        }

        private static string Rule(string inner)
        {
            return "<LifecycleConfiguration xmlns=\"" + _Ns + "\"><Rule>" + inner + "</Rule></LifecycleConfiguration>";
        }

        internal sealed class Result
        {
            public int Status { get; set; }
            public string Body { get; set; } = "";
            public Dictionary<string, string> Headers { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            public string Header(string name)
            {
                return Headers.TryGetValue(name, out string value) ? value : null;
            }
        }

        internal static async Task<Result> SendAsync(S3TestServer server, string method, string pathAndQuery, string body, CancellationToken token, params string[] headerPairs)
        {
            using (HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(method), server.BaseUrl + pathAndQuery))
            {
                if (body != null) request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
                for (int i = 0; i + 1 < headerPairs.Length; i += 2)
                {
                    if (request.Content != null && headerPairs[i].StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
                        request.Content.Headers.TryAddWithoutValidation(headerPairs[i], headerPairs[i + 1]);
                    else
                        request.Headers.TryAddWithoutValidation(headerPairs[i], headerPairs[i + 1]);
                }

                using (HttpResponseMessage response = await server.HttpClient.SendAsync(request, token).ConfigureAwait(false))
                {
                    Result r = new Result();
                    r.Status = (int)response.StatusCode;
                    r.Body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    foreach (KeyValuePair<string, IEnumerable<string>> h in response.Headers) r.Headers[h.Key] = String.Join(", ", h.Value);
                    foreach (KeyValuePair<string, IEnumerable<string>> h in response.Content.Headers) r.Headers[h.Key] = String.Join(", ", h.Value);
                    return r;
                }
            }
        }

        #endregion
    }
}
