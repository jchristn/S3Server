namespace Test.Shared.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// ListBuckets paging and filtering: max-buckets, continuation-token, prefix, and bucket-region reach the callback,
    /// max-buckets is validated with Amazon S3's errors, and the result can carry a token, the prefix, and bucket regions.
    /// Expected errors and element order were recorded from Amazon S3 (us-west-1) on 2026-12-12.
    /// </summary>
    public static class ListBucketsPagingTests
    {
        /// <summary>
        /// Run all ListBuckets paging tests.
        /// </summary>
        /// <param name="runner">Test runner.</param>
        /// <param name="server">S3 test server.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task RunAllAsync(TestRunner runner, S3TestServer server, CancellationToken token = default)
        {
            Func<S3Context, Task<ListAllMyBucketsResult>> original = server.Server.Service.ListBuckets;
            try
            {
                await RunCasesAsync(runner, server, token).ConfigureAwait(false);
            }
            finally
            {
                server.Server.Service.ListBuckets = original;
            }
        }

        private static async Task RunCasesAsync(TestRunner runner, S3TestServer server, CancellationToken token)
        {
            foreach (string[] c in new[]
            {
                new[] { "1", "1" },
                new[] { "10000", "10000" },
                new[] { "", "" },
                new[] { null, "" }
            })
            {
                string value = c[0];
                string expected = c[1];
                await runner.RunTestAsync("ListBuckets max-buckets=" + (value ?? "(absent)") + " reaches the callback as " + (expected.Length > 0 ? expected : "null"), async (ct) =>
                {
                    int? seen = -1;
                    server.Server.Service.ListBuckets = async (ctx) =>
                    {
                        seen = ctx.Request.MaxBuckets;
                        return new ListAllMyBucketsResult();
                    };

                    HttpResponseMessage response = await Get(server, value == null ? "" : "?max-buckets=" + value, ct).ConfigureAwait(false);
                    AssertHelper.StatusCodeEquals(HttpStatusCode.OK, response, "status");
                    AssertHelper.AreEqual(expected.Length > 0 ? (int?)Int32.Parse(expected) : null, seen, "MaxBuckets");
                }, token).ConfigureAwait(false);
            }

            foreach (string[] c in new[]
            {
                new[] { "0", "Argument max-buckets must be an integer between 1 and 10000" },
                new[] { "10001", "Argument max-buckets must be an integer between 1 and 10000" },
                new[] { "-1", "Argument max-buckets must be an integer between 1 and 10000" },
                new[] { "abc", "Provided max-buckets not an integer or within integer range" },
                new[] { "1.5", "Provided max-buckets not an integer or within integer range" }
            })
            {
                string value = c[0];
                string message = c[1];
                await runner.RunTestAsync("ListBuckets max-buckets=" + value + " is 400 InvalidArgument before the callback", async (ct) =>
                {
                    bool called = false;
                    server.Server.Service.ListBuckets = async (ctx) =>
                    {
                        called = true;
                        return new ListAllMyBucketsResult();
                    };

                    HttpResponseMessage response = await Get(server, "?max-buckets=" + value, ct).ConfigureAwait(false);
                    string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    AssertHelper.StatusCodeEquals(HttpStatusCode.BadRequest, response, "status");
                    AssertHelper.StringContains(body, "<Code>InvalidArgument</Code>", "code");
                    AssertHelper.StringContains(body, "<Message>" + message + "</Message>", "message");
                    AssertHelper.StringContains(body, "<ArgumentName>max-buckets</ArgumentName>", "argument name");
                    AssertHelper.StringContains(body, "<ArgumentValue>" + value + "</ArgumentValue>", "argument value");
                    AssertHelper.IsFalse(called, "callback not invoked");
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("ListBuckets prefix, continuation-token, and bucket-region reach the callback decoded", async (ct) =>
            {
                string prefix = null;
                string continuation = null;
                string region = null;
                server.Server.Service.ListBuckets = async (ctx) =>
                {
                    prefix = ctx.Request.Prefix;
                    continuation = ctx.Request.ContinuationToken;
                    region = ctx.Request.BucketRegion;
                    return new ListAllMyBucketsResult();
                };

                HttpResponseMessage response = await Get(server, "?prefix=logs%2F&continuation-token=abc%3D%3D&bucket-region=us-west-1", ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(HttpStatusCode.OK, response, "status");
                AssertHelper.AreEqual("logs/", prefix, "Prefix");
                AssertHelper.AreEqual("abc==", continuation, "ContinuationToken");
                AssertHelper.AreEqual("us-west-1", region, "BucketRegion");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("ListAllMyBucketsResult serializes Prefix then ContinuationToken after Buckets, and BucketRegion and BucketArn per bucket", async (ct) =>
            {
                ListAllMyBucketsResult result = new ListAllMyBucketsResult();
                result.Owner = new S3ServerLibrary.S3Objects.Owner("owner-id", null);
                Bucket bucket = new Bucket("alpha", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
                bucket.BucketRegion = "us-west-1";
                bucket.BucketArn = "arn:aws:s3:::alpha";
                result.Buckets.BucketList.Add(bucket);
                result.Prefix = "a";
                result.ContinuationToken = "next";

                string xml = SerializationHelper.SerializeXml(result);
                AssertInOrder(xml, "<Owner>", "<Buckets>", "<Prefix>a</Prefix>", "<ContinuationToken>next</ContinuationToken>", "</ListAllMyBucketsResult>");
                AssertInOrder(xml, "<Name>alpha</Name>", "<CreationDate>", "<BucketRegion>us-west-1</BucketRegion>", "<BucketArn>arn:aws:s3:::alpha</BucketArn>", "</Bucket>");
                await Task.CompletedTask.ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("ListAllMyBucketsResult omits Prefix, ContinuationToken, BucketRegion, and BucketArn when not set", async (ct) =>
            {
                ListAllMyBucketsResult result = new ListAllMyBucketsResult();
                result.Buckets.BucketList.Add(new Bucket("alpha", DateTime.UtcNow));
                string xml = SerializationHelper.SerializeXml(result);
                AssertHelper.StringDoesNotContain(xml, "<Prefix", "Prefix");
                AssertHelper.StringDoesNotContain(xml, "<ContinuationToken", "ContinuationToken");
                AssertHelper.StringDoesNotContain(xml, "<BucketRegion", "BucketRegion");
                AssertHelper.StringDoesNotContain(xml, "<BucketArn", "BucketArn");
                await Task.CompletedTask.ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("AWSSDK.S3 pages through 2500 buckets with MaxBuckets and ContinuationToken", async (ct) =>
            {
                List<string> all = Enumerable.Range(0, 2500).Select(i => "bucket-" + i.ToString("D5")).ToList();
                server.Server.Service.ListBuckets = async (ctx) => Page(ctx, all);

                List<string> seen = new List<string>();
                string continuation = null;
                int pages = 0;

                do
                {
                    Amazon.S3.Model.ListBucketsRequest request = new Amazon.S3.Model.ListBucketsRequest();
                    request.MaxBuckets = 1000;
                    request.ContinuationToken = continuation;
                    request.Prefix = "bucket-";
                    Amazon.S3.Model.ListBucketsResponse page = await server.S3Client.ListBucketsAsync(request, ct).ConfigureAwait(false);
                    seen.AddRange(page.Buckets.Select(b => b.BucketName));
                    AssertHelper.AreEqual("bucket-", page.Prefix, "Prefix echoed");
                    continuation = page.ContinuationToken;
                    pages++;
                }
                while (!String.IsNullOrEmpty(continuation) && pages < 10);

                AssertHelper.AreEqual(3, pages, "pages");
                AssertHelper.AreEqual(2500, seen.Count, "buckets");
                AssertHelper.IsTrue(seen.SequenceEqual(all), "every bucket once, in order");
            }, token).ConfigureAwait(false);
        }

        private static ListAllMyBucketsResult Page(S3Context ctx, List<string> all)
        {
            int start = String.IsNullOrEmpty(ctx.Request.ContinuationToken) ? 0 : Int32.Parse(ctx.Request.ContinuationToken);
            int max = ctx.Request.MaxBuckets ?? 10000;
            List<string> matching = all.Where(n => ctx.Request.Prefix == null || n.StartsWith(ctx.Request.Prefix, StringComparison.Ordinal)).ToList();
            List<string> page = matching.Skip(start).Take(max).ToList();

            ListAllMyBucketsResult result = new ListAllMyBucketsResult();
            result.Owner = new S3ServerLibrary.S3Objects.Owner("owner-id", null);
            result.Buckets = new Buckets(page.Select(n => new Bucket(n, DateTime.UtcNow) { BucketRegion = "us-west-1" }).ToList());
            result.Prefix = ctx.Request.Prefix;
            if (start + page.Count < matching.Count) result.ContinuationToken = (start + page.Count).ToString();
            return result;
        }

        private static async Task<HttpResponseMessage> Get(S3TestServer server, string query, CancellationToken token)
        {
            return await server.HttpClient.GetAsync(server.BaseUrl + "/" + query, token).ConfigureAwait(false);
        }

        private static void AssertInOrder(string text, params string[] parts)
        {
            int position = -1;
            foreach (string part in parts)
            {
                int index = text.IndexOf(part, position + 1, StringComparison.Ordinal);
                AssertHelper.IsTrue(index > position, "'" + part + "' appears after the previous element in " + text);
                position = index;
            }
        }
    }
}
