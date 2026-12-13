namespace Test.Shared.Tests
{
    using System;
    using System.Collections.Concurrent;
    using System.IO;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;
    using Test.Shared.Compatibility;
    using Chunk = WatsonWebserver.Core.Chunk;

    /// <summary>
    /// Signed payloads (8.5.0): a Signature Version 4 request whose x-amz-content-sha256 is a body hash is verified while
    /// the body streams, through S3Request.Data, DataAsBytes, and ReadChunk, so bodies over 2 GiB work; a mismatch is
    /// 400 XAmzContentSHA256Mismatch and an invalid value is 400 InvalidArgument, as Amazon S3 answers (us-west-1,
    /// 2026-12-13).  Also: a 500 is logged through S3ServerSettings.Logger.
    /// </summary>
    public static class PayloadVerificationTests
    {
        #region Private-Members

        private const string _InvalidHashMessage =
            "x-amz-content-sha256 must be UNSIGNED-PAYLOAD, STREAMING-UNSIGNED-PAYLOAD-TRAILER, STREAMING-AWS4-HMAC-SHA256-PAYLOAD, "
            + "STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER, STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD, "
            + "STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD-TRAILER or a valid sha256 value.";

        private const string _MismatchMessage = "The provided 'x-amz-content-sha256' header does not match what was computed.";

        #endregion

        #region Public-Methods

        /// <summary>
        /// Run all tests.
        /// </summary>
        /// <param name="runner">Test runner.</param>
        /// <param name="server">S3 test server (unused; each test starts its own server).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task RunAllAsync(TestRunner runner, S3TestServer server, CancellationToken token = default)
        {
            await StreamingTests(runner, token).ConfigureAwait(false);
            await BufferedTests(runner, token).ConfigureAwait(false);
            await HeaderTests(runner, token).ConfigureAwait(false);
            await LargeBodyTests(runner, token).ConfigureAwait(false);
            await LoggingTests(runner, token).ConfigureAwait(false);
        }

        /// <summary>
        /// Lowercase hexadecimal SHA-256 of a string's UTF-8 bytes.
        /// </summary>
        /// <param name="value">Value.</param>
        /// <returns>Hash.</returns>
        public static string Sha256Hex(string value)
        {
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
        }

        /// <summary>
        /// Send a SigV4-signed request (x-amz-content-sha256 set to payloadHash) to an S3TestServer.
        /// </summary>
        /// <param name="s">Server.</param>
        /// <param name="method">Method.</param>
        /// <param name="path">Path and query.</param>
        /// <param name="content">Content, or null.</param>
        /// <param name="payloadHash">x-amz-content-sha256 value.</param>
        /// <param name="token">Cancellation token.</param>
        /// <param name="client">Client, or null for a new one with a 30 second timeout.</param>
        /// <returns>Status and body.</returns>
        internal static async Task<BucketLifecycleTests.Result> SendSignedAsync(S3TestServer s, HttpMethod method, string path, HttpContent content, string payloadHash, CancellationToken token, HttpClient client = null)
        {
            bool own = client == null;
            if (own) client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

            try
            {
                using (HttpRequestMessage request = new HttpRequestMessage(method, s.BaseUrl + path))
                {
                    request.Content = content;
                    SigV4Signer.Sign(request, null, s.AccessKey, s.SecretKey, "us-west-1", DateTime.UtcNow, payloadHash);
                    using (HttpResponseMessage response = await client.SendAsync(request, token).ConfigureAwait(false))
                    {
                        BucketLifecycleTests.Result result = new BucketLifecycleTests.Result();
                        result.Status = (int)response.StatusCode;
                        result.Body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                        return result;
                    }
                }
            }
            finally
            {
                if (own) client.Dispose();
            }
        }

        #endregion

        #region Private-Methods

        private static S3TestServer NewServer(Action<S3ServerSettings> configure = null)
        {
            return new S3TestServer(enableSignatures: true, configure: (settings) =>
            {
                settings.OperationLimits.MaxPutObjectSize = 5L * 1024 * 1024 * 1024;
                configure?.Invoke(settings);
            });
        }

        private static HttpContent Bytes(string value)
        {
            ByteArrayContent content = new ByteArrayContent(Encoding.UTF8.GetBytes(value));
            content.Headers.ContentType = null;
            return content;
        }

        private static HttpContent Chunked(string value)
        {
            StreamContent content = new StreamContent(new NonSeekableStream(Encoding.UTF8.GetBytes(value)));
            content.Headers.ContentType = null;
            return content;
        }

        private static void ExpectMismatch(BucketLifecycleTests.Result r, string clientHash, string body)
        {
            AssertHelper.AreEqual(400, r.Status, "status: " + r.Body);
            AssertHelper.StringContains(r.Body, "<Code>XAmzContentSHA256Mismatch</Code><Message>" + _MismatchMessage + "</Message>", "code and message");
            AssertHelper.StringContains(r.Body, "<ClientComputedContentSHA256>" + clientHash + "</ClientComputedContentSHA256>", "client hash");
            AssertHelper.StringContains(r.Body, "<S3ComputedContentSHA256>" + Sha256Hex(body) + "</S3ComputedContentSHA256>", "server hash");
        }

        private static async Task<string> ReadAllAsync(Stream stream)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                await stream.CopyToAsync(ms).ConfigureAwait(false);
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static async Task<string> ReadChunksAsync(S3Request request)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                while (true)
                {
                    Chunk chunk = await request.ReadChunk().ConfigureAwait(false);
                    if (chunk.Data != null && chunk.Length > 0) ms.Write(chunk.Data, 0, chunk.Length);
                    if (chunk.IsFinal) break;
                }

                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }

        private static async Task StreamingTests(TestRunner runner, CancellationToken token)
        {
            foreach (bool chunked in new[] { false, true })
            {
                string framing = chunked ? " (Transfer-Encoding: chunked)" : "";

                await runner.RunTestAsync("A signed payload streamed through Data reaches the callback whole" + framing, async (ct) =>
                {
                    using (S3TestServer s = NewServer())
                    {
                        string received = null;
                        s.Server.Object.Write = async (ctx) => { received = await ReadAllAsync(ctx.Request.Data).ConfigureAwait(false); };
                        BucketLifecycleTests.Result r = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/a.txt", chunked ? Chunked("hello world") : Bytes("hello world"), Sha256Hex("hello world"), ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(200, r.Status, "status: " + r.Body);
                        AssertHelper.AreEqual("hello world", received, "body");
                    }
                }, token).ConfigureAwait(false);

                await runner.RunTestAsync("A signed payload whose hash differs fails the read at the end of Data with XAmzContentSHA256Mismatch" + framing, async (ct) =>
                {
                    using (S3TestServer s = NewServer())
                    {
                        bool committed = false;
                        Exception seen = null;
                        s.Server.Object.Write = async (ctx) =>
                        {
                            try
                            {
                                await ReadAllAsync(ctx.Request.Data).ConfigureAwait(false);
                                committed = true;
                            }
                            catch (Exception e)
                            {
                                seen = e;
                                throw;
                            }
                        };

                        string claimed = Sha256Hex("world");
                        BucketLifecycleTests.Result r = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/a.txt", chunked ? Chunked("hello") : Bytes("hello"), claimed, ct).ConfigureAwait(false);
                        ExpectMismatch(r, claimed, "hello");
                        AssertHelper.IsFalse(committed, "the callback never saw a successful end of body");
                        AssertHelper.IsTrue(seen is S3Exception, "the read threw S3Exception");
                    }
                }, token).ConfigureAwait(false);

                await runner.RunTestAsync("A signed payload streamed through ReadChunk is verified at the final chunk" + framing, async (ct) =>
                {
                    using (S3TestServer s = NewServer())
                    {
                        string received = null;
                        s.Server.Object.Write = async (ctx) => { received = await ReadChunksAsync(ctx.Request).ConfigureAwait(false); };
                        BucketLifecycleTests.Result ok = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/a.txt", chunked ? Chunked("chunks of data") : Bytes("chunks of data"), Sha256Hex("chunks of data"), ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(200, ok.Status, "status: " + ok.Body);
                        AssertHelper.AreEqual("chunks of data", received, "body");

                        received = null;
                        string claimed = Sha256Hex("other data");
                        BucketLifecycleTests.Result bad = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/a.txt", chunked ? Chunked("chunks of data") : Bytes("chunks of data"), claimed, ct).ConfigureAwait(false);
                        ExpectMismatch(bad, claimed, "chunks of data");
                        AssertHelper.IsNull(received, "the final chunk was never returned");
                    }
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("A callback that reads exactly Content-Length bytes and stops is verified on the read that reaches the length", async (ct) =>
            {
                using (S3TestServer s = NewServer())
                {
                    string body = new string('a', 200000) + "end";
                    string bad = new string('a', 200000) + "END";
                    long committedBytes = -1;
                    s.Server.Object.Write = async (ctx) =>
                    {
                        // Read the declared length and stop, never making the read that returns 0.
                        byte[] buffer = new byte[65536];
                        long remaining = ctx.Http.Request.ContentLength;
                        long total = 0;
                        while (remaining > 0)
                        {
                            int read = await ctx.Request.Data.ReadAsync(buffer, 0, (int)Math.Min(buffer.Length, remaining)).ConfigureAwait(false);
                            if (read <= 0) break;
                            total += read;
                            remaining -= read;
                        }

                        committedBytes = total;
                    };

                    BucketLifecycleTests.Result ok = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/a.txt", Bytes(body), Sha256Hex(body), ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, ok.Status, "status: " + ok.Body);
                    AssertHelper.AreEqual((long)body.Length, committedBytes, "matching body read whole");

                    committedBytes = -1;
                    string claimed = Sha256Hex(body);
                    BucketLifecycleTests.Result r = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/a.txt", Bytes(bad), claimed, ct).ConfigureAwait(false);
                    ExpectMismatch(r, claimed, bad);
                    AssertHelper.AreEqual(-1L, committedBytes, "the callback never finished reading a mismatched body");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A callback that catches the mismatch and returns is still answered XAmzContentSHA256Mismatch", async (ct) =>
            {
                using (S3TestServer s = NewServer())
                {
                    s.Server.Object.Write = async (ctx) =>
                    {
                        try
                        {
                            await ReadAllAsync(ctx.Request.Data).ConfigureAwait(false);
                        }
                        catch (Exception)
                        {
                        }
                    };

                    string claimed = Sha256Hex("tampered");
                    BucketLifecycleTests.Result r = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/a.txt", Bytes("original"), claimed, ct).ConfigureAwait(false);
                    ExpectMismatch(r, claimed, "original");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A callback that wraps the mismatch in another exception is answered XAmzContentSHA256Mismatch, not 500", async (ct) =>
            {
                using (S3TestServer s = NewServer())
                {
                    s.Server.Object.Write = async (ctx) =>
                    {
                        try
                        {
                            await ReadAllAsync(ctx.Request.Data).ConfigureAwait(false);
                        }
                        catch (Exception e)
                        {
                            throw new InvalidOperationException("storage failed", e);
                        }
                    };

                    string claimed = Sha256Hex("tampered");
                    BucketLifecycleTests.Result r = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/a.txt", Bytes("original"), claimed, ct).ConfigureAwait(false);
                    ExpectMismatch(r, claimed, "original");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A signed UploadPart is verified the same way", async (ct) =>
            {
                using (S3TestServer s = NewServer())
                {
                    s.Server.Object.UploadPart = async (ctx) => { await ReadAllAsync(ctx.Request.Data).ConfigureAwait(false); };
                    string claimed = Sha256Hex("part?");
                    BucketLifecycleTests.Result r = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/a.bin?partNumber=1&uploadId=abc", Bytes("part!"), claimed, ct).ConfigureAwait(false);
                    ExpectMismatch(r, claimed, "part!");
                }
            }, token).ConfigureAwait(false);
        }

        private static async Task BufferedTests(TestRunner runner, CancellationToken token)
        {
            await runner.RunTestAsync("A signed payload read through DataAsBytes is returned when its hash matches", async (ct) =>
            {
                using (S3TestServer s = NewServer())
                {
                    string received = null;
                    s.Server.Object.Write = (ctx) => { received = Encoding.UTF8.GetString(ctx.Request.DataAsBytes); return Task.CompletedTask; };
                    BucketLifecycleTests.Result r = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/a.txt", Bytes("buffered body"), Sha256Hex("buffered body"), ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, r.Status, "status: " + r.Body);
                    AssertHelper.AreEqual("buffered body", received, "body");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A signed payload read through DataAsBytes throws XAmzContentSHA256Mismatch when its hash differs", async (ct) =>
            {
                using (S3TestServer s = NewServer())
                {
                    bool returned = false;
                    s.Server.Object.Write = (ctx) => { byte[] b = ctx.Request.DataAsBytes; returned = true; return Task.CompletedTask; };
                    string claimed = Sha256Hex("something else");
                    BucketLifecycleTests.Result r = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/a.txt", Bytes("buffered body"), claimed, ct).ConfigureAwait(false);
                    ExpectMismatch(r, claimed, "buffered body");
                    AssertHelper.IsFalse(returned, "DataAsBytes did not return");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A signed XML body S3Server reads (PutObjectTagging) is verified", async (ct) =>
            {
                using (S3TestServer s = NewServer())
                {
                    int calls = 0;
                    s.Server.Object.WriteTagging = (ctx, tags) => { calls++; return Task.CompletedTask; };
                    string xml = "<Tagging><TagSet><Tag><Key>k</Key><Value>v</Value></Tag></TagSet></Tagging>";
                    string claimed = Sha256Hex(xml + " ");
                    BucketLifecycleTests.Result r = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/a.txt?tagging=", Bytes(xml), claimed, ct).ConfigureAwait(false);
                    ExpectMismatch(r, claimed, xml);
                    AssertHelper.AreEqual(0, calls, "callback not invoked");

                    BucketLifecycleTests.Result ok = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/a.txt?tagging=", Bytes(xml), Sha256Hex(xml), ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, ok.Status, "status: " + ok.Body);
                    AssertHelper.AreEqual(1, calls, "callback invoked");
                }
            }, token).ConfigureAwait(false);
        }

        private static async Task HeaderTests(TestRunner runner, CancellationToken token)
        {
            foreach (string value in new[] { "abc", new string('z', 64), Sha256Hex("x").Substring(1) })
            {
                string captured = value;
                await runner.RunTestAsync("x-amz-content-sha256 '" + (captured.Length > 20 ? captured.Substring(0, 20) + "..." : captured) + "' is 400 InvalidArgument before the callback", async (ct) =>
                {
                    using (S3TestServer s = NewServer())
                    {
                        int calls = 0;
                        s.Server.Object.Write = (ctx) => { calls++; return Task.CompletedTask; };
                        BucketLifecycleTests.Result r = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/a.txt", Bytes("hello"), captured, ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(400, r.Status, "status: " + r.Body);
                        AssertHelper.StringContains(r.Body, "<Code>InvalidArgument</Code><Message>" + _InvalidHashMessage + "</Message>", "code and message");
                        AssertHelper.StringContains(r.Body, "<ArgumentName>x-amz-content-sha256</ArgumentName><ArgumentValue>" + captured + "</ArgumentValue>", "argument");
                        AssertHelper.AreEqual(0, calls, "callback not invoked");
                    }
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("An uppercase x-amz-content-sha256 is accepted, as on Amazon S3", async (ct) =>
            {
                using (S3TestServer s = NewServer())
                {
                    string received = null;
                    s.Server.Object.Write = async (ctx) => { received = await ReadAllAsync(ctx.Request.Data).ConfigureAwait(false); };
                    BucketLifecycleTests.Result r = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/a.txt", Bytes("hello"), Sha256Hex("hello").ToUpperInvariant(), ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, r.Status, "status: " + r.Body);
                    AssertHelper.AreEqual("hello", received, "body");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("An empty body whose signed hash is not the empty hash is XAmzContentSHA256Mismatch before the callback", async (ct) =>
            {
                using (S3TestServer s = NewServer())
                {
                    int calls = 0;
                    s.Server.Object.Write = (ctx) => { calls++; return Task.CompletedTask; };
                    string claimed = Sha256Hex("x");
                    BucketLifecycleTests.Result r = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/a.txt", Bytes(""), claimed, ct).ConfigureAwait(false);
                    ExpectMismatch(r, claimed, "");
                    AssertHelper.AreEqual(0, calls, "callback not invoked");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A signature over a different x-amz-content-sha256 is still SignatureDoesNotMatch", async (ct) =>
            {
                using (S3TestServer s = NewServer())
                using (HttpClient client = new HttpClient())
                using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, s.BaseUrl + "/test-bucket/a.txt"))
                {
                    request.Content = Bytes("hello");
                    SigV4Signer.Sign(request, null, s.AccessKey, s.SecretKey, "us-west-1", DateTime.UtcNow, Sha256Hex("hello"));
                    request.Headers.Remove("x-amz-content-sha256");
                    request.Headers.TryAddWithoutValidation("x-amz-content-sha256", Sha256Hex("hellO"));
                    using (HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false))
                    {
                        string body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(403, (int)response.StatusCode, "status: " + body);
                        AssertHelper.StringContains(body, "<Code>SignatureDoesNotMatch</Code>", "code");
                    }
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("UNSIGNED-PAYLOAD bodies are not hashed", async (ct) =>
            {
                using (S3TestServer s = NewServer())
                {
                    string received = null;
                    s.Server.Object.Write = async (ctx) => { received = await ReadAllAsync(ctx.Request.Data).ConfigureAwait(false); };
                    BucketLifecycleTests.Result r = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/a.txt", Bytes("anything"), "UNSIGNED-PAYLOAD", ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, r.Status, "status: " + r.Body);
                    AssertHelper.AreEqual("anything", received, "body");
                }
            }, token).ConfigureAwait(false);
        }

        private static async Task LargeBodyTests(TestRunner runner, CancellationToken token)
        {
            await runner.RunTestAsync("A signed payload over 2 GiB streams through Data and is verified (no 500)", async (ct) =>
            {
                long size = 2L * 1024 * 1024 * 1024 + 3 * 1024 * 1024 + 17;
                string hash;
                using (PatternStream pattern = new PatternStream(size))
                using (SHA256 sha = SHA256.Create())
                {
                    hash = Convert.ToHexString(sha.ComputeHash(pattern)).ToLowerInvariant();
                }

                using (S3TestServer s = NewServer())
                using (HttpClient client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
                {
                    long received = 0;
                    s.Server.Object.Write = async (ctx) =>
                    {
                        byte[] buffer = new byte[1024 * 1024];
                        int read;
                        while ((read = await ctx.Request.Data.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0) received += read;
                    };

                    StreamContent content = new StreamContent(new PatternStream(size), 1024 * 1024);
                    content.Headers.ContentLength = size;
                    BucketLifecycleTests.Result r = await SendSignedAsync(s, HttpMethod.Put, "/test-bucket/large.bin", content, hash, ct, client).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, r.Status, "status: " + r.Body);
                    AssertHelper.AreEqual(size, received, "bytes received");
                }
            }, token).ConfigureAwait(false);
        }

        private static async Task LoggingTests(TestRunner runner, CancellationToken token)
        {
            await runner.RunTestAsync("A callback exception answered 500 InternalError is logged through Settings.Logger with the exception", async (ct) =>
            {
                ConcurrentQueue<string> log = new ConcurrentQueue<string>();
                using (S3TestServer s = new S3TestServer(configure: (settings) => settings.Logger = log.Enqueue))
                {
                    s.Server.Object.Write = (ctx) => throw new InvalidOperationException("storage backend unavailable");
                    BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s, "PUT", "/test-bucket/key.txt", "data", ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(500, r.Status, "status");
                    AssertHelper.StringContains(r.Body, "<Code>InternalError</Code>", "code");

                    bool logged = false;
                    foreach (string line in log)
                    {
                        if (line.Contains("answering 500 InternalError", StringComparison.Ordinal)
                            && line.Contains("storage backend unavailable", StringComparison.Ordinal)
                            && line.Contains("InvalidOperationException", StringComparison.Ordinal)) logged = true;
                    }

                    AssertHelper.IsTrue(logged, "500 logged with the exception: " + String.Join(" | ", log));
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A callback exception without a Logger is still answered 500 InternalError", async (ct) =>
            {
                using (S3TestServer s = new S3TestServer())
                {
                    s.Server.Object.Write = (ctx) => throw new InvalidOperationException("no logger");
                    BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s, "PUT", "/test-bucket/key.txt", "data", ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(500, r.Status, "status");
                    AssertHelper.StringContains(r.Body, "<Code>InternalError</Code>", "code");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A client error is logged on one line with its code and request ID", async (ct) =>
            {
                ConcurrentQueue<string> log = new ConcurrentQueue<string>();
                using (S3TestServer s = new S3TestServer(configure: (settings) => settings.Logger = log.Enqueue))
                {
                    s.Server.Object.Write = (ctx) => throw new S3Exception(new Error(ErrorCode.InvalidRequest));
                    BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s, "PUT", "/test-bucket/key.txt", "data", ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(400, r.Status, "status");

                    bool logged = false;
                    foreach (string line in log)
                    {
                        if (line.Contains("answering 400 InvalidRequest for request ", StringComparison.Ordinal)) logged = true;
                    }

                    AssertHelper.IsTrue(logged, "400 logged: " + String.Join(" | ", log));
                }
            }, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Classes

        private sealed class NonSeekableStream : Stream
        {
            private readonly MemoryStream _Inner;

            public NonSeekableStream(byte[] data)
            {
                _Inner = new MemoryStream(data, false);
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => _Inner.Read(buffer, offset, count);
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        /// <summary>
        /// A deterministic, generated stream of a given length (byte i is i % 251), so a body of any size needs no memory.
        /// </summary>
        internal sealed class PatternStream : Stream
        {
            private readonly long _Length;
            private long _Position = 0;

            public PatternStream(long length)
            {
                _Length = length;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => _Length;
            public override long Position { get => _Position; set => throw new NotSupportedException(); }
            public override void Flush() { }

            private static readonly byte[] _Pattern = BuildPattern();

            public override int Read(byte[] buffer, int offset, int count)
            {
                int n = (int)Math.Min(Math.Min(count, _Length - _Position), _Block);
                Buffer.BlockCopy(_Pattern, (int)(_Position % 251), buffer, offset, n);
                _Position += n;
                return n;
            }

            private const int _Block = 1024 * 1024;

            private static byte[] BuildPattern()
            {
                byte[] pattern = new byte[_Block + 251];
                for (int i = 0; i < pattern.Length; i++) pattern[i] = (byte)(i % 251);
                return pattern;
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        #endregion
    }
}
