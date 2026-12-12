namespace Test.Shared.Tests
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using System.Net;
    using System.Net.Http;
    using System.Runtime.CompilerServices;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// GetObject and HeadObject with partNumber: the requested part reaches the callback, a part answer is 206 with
    /// Content-Range and x-amz-mp-parts-count, a part past the last one is 416 InvalidPartNumber, and partNumber with a
    /// Range header is 400 InvalidRequest.  Expected responses were recorded from Amazon S3 (us-west-1) on 2026-12-12.
    /// </summary>
    public static class PartNumberReadTests
    {
        private static readonly string[] _Parts = new[] { "aaaaa", "bbb" };

        /// <summary>
        /// Run all part-number read tests.
        /// </summary>
        /// <param name="runner">Test runner.</param>
        /// <param name="server">S3 test server (unused; each test starts its own).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task RunAllAsync(TestRunner runner, S3TestServer server, CancellationToken token = default)
        {
            await runner.RunTestAsync("GetObject partNumber=2 of a two-part object is 206 with the part, Content-Range, and x-amz-mp-parts-count", async (ct) =>
            {
                using (S3TestServer s = PartServer())
                using (HttpResponseMessage response = await Send(s, HttpMethod.Get, "/test-bucket/mp.bin?partNumber=2", null, ct).ConfigureAwait(false))
                {
                    AssertHelper.AreEqual(206, (int)response.StatusCode, "status");
                    AssertHelper.AreEqual("bytes 5-7/8", Header(response, "Content-Range"), "Content-Range");
                    AssertHelper.AreEqual("3", Header(response, "Content-Length"), "Content-Length");
                    AssertHelper.AreEqual("2", Header(response, "x-amz-mp-parts-count"), "parts count");
                    AssertHelper.AreEqual("bbb", await response.Content.ReadAsStringAsync().ConfigureAwait(false), "body");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("HeadObject partNumber=1 of a two-part object is 206 with the part's length and Content-Range", async (ct) =>
            {
                using (S3TestServer s = PartServer())
                using (HttpResponseMessage response = await Send(s, HttpMethod.Head, "/test-bucket/mp.bin?partNumber=1", null, ct).ConfigureAwait(false))
                {
                    AssertHelper.AreEqual(206, (int)response.StatusCode, "status");
                    AssertHelper.AreEqual("bytes 0-4/8", Header(response, "Content-Range"), "Content-Range");
                    AssertHelper.AreEqual("5", Header(response, "Content-Length"), "Content-Length");
                    AssertHelper.AreEqual("2", Header(response, "x-amz-mp-parts-count"), "parts count");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("GetObject partNumber past the last part is 416 InvalidPartNumber with PartNumberRequested and ActualPartCount", async (ct) =>
            {
                using (S3TestServer s = PartServer())
                using (HttpResponseMessage response = await Send(s, HttpMethod.Get, "/test-bucket/mp.bin?partNumber=3", null, ct).ConfigureAwait(false))
                {
                    string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    AssertHelper.AreEqual(416, (int)response.StatusCode, "status");
                    AssertHelper.StringContains(body, "<Code>InvalidPartNumber</Code>", "code");
                    AssertHelper.StringContains(body, "<Message>The requested partnumber is not satisfiable</Message>", "message");
                    AssertHelper.StringContains(body, "<PartNumberRequested>3</PartNumberRequested><ActualPartCount>2</ActualPartCount>", "details");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("HeadObject partNumber past the last part is 416 with no body", async (ct) =>
            {
                using (S3TestServer s = PartServer())
                using (HttpResponseMessage response = await Send(s, HttpMethod.Head, "/test-bucket/mp.bin?partNumber=3", null, ct).ConfigureAwait(false))
                {
                    AssertHelper.AreEqual(416, (int)response.StatusCode, "status");
                    byte[] body = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    AssertHelper.AreEqual(0, body.Length, "body length");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("GetObject partNumber=1 of a single-part object is 206 bytes 0-9/10 without x-amz-mp-parts-count", async (ct) =>
            {
                using (S3TestServer s = PartServer())
                using (HttpResponseMessage response = await Send(s, HttpMethod.Get, "/test-bucket/single.txt?partNumber=1", null, ct).ConfigureAwait(false))
                {
                    AssertHelper.AreEqual(206, (int)response.StatusCode, "status");
                    AssertHelper.AreEqual("bytes 0-9/10", Header(response, "Content-Range"), "Content-Range");
                    AssertHelper.IsNull(Header(response, "x-amz-mp-parts-count"), "no parts count");
                    AssertHelper.AreEqual("0123456789", await response.Content.ReadAsStringAsync().ConfigureAwait(false), "body");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("GetObject partNumber=1 of an empty object is 200 without Content-Range", async (ct) =>
            {
                using (S3TestServer s = PartServer())
                using (HttpResponseMessage response = await Send(s, HttpMethod.Get, "/test-bucket/empty.bin?partNumber=1", null, ct).ConfigureAwait(false))
                {
                    AssertHelper.AreEqual(200, (int)response.StatusCode, "status");
                    AssertHelper.IsNull(Header(response, "Content-Range"), "no Content-Range");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("GetObject without partNumber is a 200 and RequestedPartNumber is null", async (ct) =>
            {
                using (S3TestServer s = PartServer())
                using (HttpResponseMessage response = await Send(s, HttpMethod.Get, "/test-bucket/mp.bin", null, ct).ConfigureAwait(false))
                {
                    AssertHelper.AreEqual(200, (int)response.StatusCode, "status");
                    AssertHelper.AreEqual("aaaaabbb", await response.Content.ReadAsStringAsync().ConfigureAwait(false), "body");
                    AssertHelper.IsNull(Header(response, "Content-Range"), "no Content-Range");
                }
            }, token).ConfigureAwait(false);

            foreach (string[] c in new[]
            {
                new[] { "GET", "partNumber=1", "bytes=0-1" },
                new[] { "GET", "partNumber=1", "garbage" },
                new[] { "GET", "partNumber=0", "bytes=0-1" },
                new[] { "GET", "partNumber=abc", "bytes=-3" },
                new[] { "HEAD", "partNumber=1", "bytes=0-1" }
            })
            {
                string method = c[0];
                string query = c[1];
                string range = c[2];
                await runner.RunTestAsync(method + " with " + query + " and Range " + range + " is 400 InvalidRequest before the callback", async (ct) =>
                {
                    StrongBox<int> calls = new StrongBox<int>(0);
                    using (S3TestServer s = PartServer(calls))
                    using (HttpResponseMessage response = await Send(s, new HttpMethod(method), "/test-bucket/mp.bin?" + query, range, ct).ConfigureAwait(false))
                    {
                        AssertHelper.AreEqual(400, (int)response.StatusCode, "status");
                        AssertHelper.AreEqual(0, calls.Value, "no object callback ran");
                        if (method == "GET")
                        {
                            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            AssertHelper.StringContains(body, "<Code>InvalidRequest</Code>", "code");
                            AssertHelper.StringContains(body, "<Message>Cannot specify both Range header and partNumber query parameter</Message>", "message");
                        }
                    }
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("AWSSDK.S3 GetObject PartNumber=2 reports PartsCount and ContentRange", async (ct) =>
            {
                using (S3TestServer s = PartServer())
                {
                    Amazon.S3.Model.GetObjectRequest request = new Amazon.S3.Model.GetObjectRequest();
                    request.BucketName = "test-bucket";
                    request.Key = "mp.bin";
                    request.PartNumber = 2;
                    using (Amazon.S3.Model.GetObjectResponse response = await s.S3Client.GetObjectAsync(request, ct).ConfigureAwait(false))
                    using (StreamReader reader = new StreamReader(response.ResponseStream))
                    {
                        AssertHelper.AreEqual(2, response.PartsCount, "PartsCount");
                        AssertHelper.AreEqual("bytes 5-7/8", response.ContentRange, "ContentRange");
                        AssertHelper.AreEqual("bbb", await reader.ReadToEndAsync().ConfigureAwait(false), "body");
                    }
                }
            }, token).ConfigureAwait(false);
        }

        #region Helpers

        /// <summary>
        /// A test server whose objects are mp.bin (two parts: "aaaaa", "bbb"), single.txt (one part, 10 bytes), and
        /// empty.bin (0 bytes), answering part reads the way the library documents.
        /// </summary>
        private static S3TestServer PartServer(StrongBox<int> calls = null)
        {
            if (calls == null) calls = new StrongBox<int>(0);
            S3TestServer s = new S3TestServer();
            s.Server.Object.Read = async (ctx) => { calls.Value++; return Describe(ctx, true); };
            s.Server.Object.ReadRange = async (ctx) => { calls.Value++; return Describe(ctx, true); };
            s.Server.Object.Exists = async (ctx) =>
            {
                calls.Value++;
                S3Object obj = Describe(ctx, false);
                ObjectMetadata md = new ObjectMetadata(ctx.Request.Key, DateTime.UtcNow, obj.ETag, obj.Size, null);
                md.ContentType = "application/octet-stream";
                md.PartsCount = obj.PartsCount;
                md.ContentRangeStart = obj.ContentRangeStart;
                md.TotalSize = obj.TotalSize;
                obj.Dispose();
                return md;
            };
            return s;
        }

        private static S3Object Describe(S3Context ctx, bool withData)
        {
            string[] parts;
            if (ctx.Request.Key == "mp.bin") parts = _Parts;
            else if (ctx.Request.Key == "single.txt") parts = new[] { "0123456789" };
            else parts = new[] { "" };

            string whole = String.Concat(parts);
            string content = whole;
            S3Object obj = new S3Object();
            obj.Key = ctx.Request.Key;
            obj.ETag = parts.Length > 1
                ? "\"0123456789abcdef0123456789abcdef-" + parts.Length + "\""
                : "\"" + Convert.ToHexString(System.Security.Cryptography.MD5.HashData(Encoding.ASCII.GetBytes(whole))).ToLowerInvariant() + "\"";
            obj.ContentType = "application/octet-stream";
            obj.LastModified = DateTime.UtcNow;

            if (ctx.Request.RequestedPartNumber != null)
            {
                int n = ctx.Request.RequestedPartNumber.Value;
                if (n > parts.Length)
                {
                    Error error = new Error(ErrorCode.InvalidPartNumber);
                    error.ActualPartCount = parts.Length;
                    throw new S3Exception(error);
                }

                content = parts[n - 1];
                obj.ContentRangeStart = parts.Take(n - 1).Sum(p => (long)p.Length);
                obj.TotalSize = whole.Length;
                if (parts.Length > 1) obj.PartsCount = parts.Length;
            }

            obj.Size = content.Length;
            if (withData) obj.Data = new MemoryStream(Encoding.ASCII.GetBytes(content));
            return obj;
        }

        private static async Task<HttpResponseMessage> Send(S3TestServer s, HttpMethod method, string pathAndQuery, string range, CancellationToken token)
        {
            HttpRequestMessage request = new HttpRequestMessage(method, s.BaseUrl + pathAndQuery);
            if (range != null) request.Headers.TryAddWithoutValidation("Range", range);
            return await s.HttpClient.SendAsync(request, token).ConfigureAwait(false);
        }

        private static string Header(HttpResponseMessage response, string name)
        {
            if (response.Headers.TryGetValues(name, out IEnumerable<string> values)) return String.Join(",", values);
            if (response.Content.Headers.TryGetValues(name, out IEnumerable<string> contentValues)) return String.Join(",", contentValues);
            return null;
        }

        #endregion
    }
}
