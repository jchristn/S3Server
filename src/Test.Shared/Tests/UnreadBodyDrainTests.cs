namespace Test.Shared.Tests
{
    using System;
    using System.IO;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using S3ServerLibrary;
    using Test.Shared.Compatibility;

    /// <summary>
    /// Early refusals (8.5.0): when S3Server answers an HTTP/1.1 request before reading its body, it first reads and
    /// discards the rest of the body (up to OperationLimitsSettings.UnreadBodyDrainMaxBytes or UnreadBodyDrainTimeoutMs),
    /// so a client still writing a large body receives the error instead of a TCP reset.  Each case repeats on new
    /// connections to show the client receives the response every time.
    /// </summary>
    public static class UnreadBodyDrainTests
    {
        #region Private-Members

        private const int _Iterations = 20;
        private const int _LargeBody = 16 * 1024 * 1024;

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
            await SettingsTests(runner, token).ConfigureAwait(false);
            await RefusalTests(runner, token).ConfigureAwait(false);
        }

        #endregion

        #region Private-Methods

        private static async Task SettingsTests(TestRunner runner, CancellationToken token)
        {
            await runner.RunTestAsync("UnreadBodyDrainMaxBytes defaults to 64 MiB and UnreadBodyDrainTimeoutMs to 5000", async (ct) =>
            {
                OperationLimitsSettings limits = new OperationLimitsSettings();
                AssertHelper.AreEqual(64L * 1024 * 1024, limits.UnreadBodyDrainMaxBytes, "max bytes");
                AssertHelper.AreEqual(5000, limits.UnreadBodyDrainTimeoutMs, "timeout");
                limits.UnreadBodyDrainMaxBytes = 0;
                limits.UnreadBodyDrainTimeoutMs = 0;
                limits.UnreadBodyDrainTimeoutMs = 300000;
                await AssertHelper.ThrowsAsync<ArgumentOutOfRangeException>(() => { limits.UnreadBodyDrainMaxBytes = -1; return Task.CompletedTask; }, "negative max bytes").ConfigureAwait(false);
                await AssertHelper.ThrowsAsync<ArgumentOutOfRangeException>(() => { limits.UnreadBodyDrainTimeoutMs = -1; return Task.CompletedTask; }, "negative timeout").ConfigureAwait(false);
                await AssertHelper.ThrowsAsync<ArgumentOutOfRangeException>(() => { limits.UnreadBodyDrainTimeoutMs = 300001; return Task.CompletedTask; }, "timeout over 300000").ConfigureAwait(false);
            }, token).ConfigureAwait(false);
        }

        private static async Task RefusalTests(TestRunner runner, CancellationToken token)
        {
            await runner.RunTestAsync("A PutObject refused on its Content-Length (EntityTooLarge) reaches HttpClient while it writes a 16 MiB body, " + _Iterations + " times", async (ct) =>
            {
                using (S3TestServer s = new S3TestServer())
                {
                    int calls = 0;
                    s.Server.Object.Write = (ctx) => { calls++; return Task.CompletedTask; };

                    for (int i = 0; i < _Iterations; i++)
                    {
                        using (HttpClient client = NewClient())
                        using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, s.BaseUrl + "/test-bucket/large.bin"))
                        {
                            request.Content = new ByteArrayContent(new byte[_LargeBody]);
                            BucketLifecycleTests.Result r = await SendAsync(client, request, "iteration " + i, ct).ConfigureAwait(false);
                            AssertHelper.AreEqual(400, r.Status, "status (iteration " + i + "): " + r.Body);
                            AssertHelper.StringContains(r.Body, "<Code>EntityTooLarge</Code>", "code (iteration " + i + ")");
                            AssertHelper.StringContains(r.Body, "<ProposedSize>" + _LargeBody + "</ProposedSize><MaxSizeAllowed>1024</MaxSizeAllowed>", "sizes");
                        }
                    }

                    AssertHelper.AreEqual(0, calls, "callback never invoked");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A request refused on its signature (SignatureDoesNotMatch) reaches HttpClient while it writes a 16 MiB body, " + _Iterations + " times", async (ct) =>
            {
                using (S3TestServer s = new S3TestServer(enableSignatures: true, configure: (settings) => settings.OperationLimits.MaxPutObjectSize = 1024L * 1024 * 1024))
                {
                    for (int i = 0; i < _Iterations; i++)
                    {
                        using (HttpClient client = NewClient())
                        using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, s.BaseUrl + "/test-bucket/large.bin"))
                        {
                            request.Content = new ByteArrayContent(new byte[_LargeBody]);
                            SigV4Signer.Sign(request, null, s.AccessKey, "not-the-secret-key", "us-west-1", DateTime.UtcNow, "UNSIGNED-PAYLOAD");
                            BucketLifecycleTests.Result r = await SendAsync(client, request, "iteration " + i, ct).ConfigureAwait(false);
                            AssertHelper.AreEqual(403, r.Status, "status (iteration " + i + "): " + r.Body);
                            AssertHelper.StringContains(r.Body, "<Code>SignatureDoesNotMatch</Code>", "code (iteration " + i + ")");
                        }
                    }
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A POST upload over its policy's content-length-range reaches HttpClient while it writes a 16 MiB file, " + _Iterations + " times", async (ct) =>
            {
                using (S3TestServer s = new S3TestServer())
                {
                    s.Server.Object.Post = async (ctx) =>
                    {
                        await ctx.Request.PostFile.CopyToAsync(Stream.Null).ConfigureAwait(false);
                        return null;
                    };

                    string policy = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"expiration\": \"2036-01-01T00:00:00Z\", \"conditions\": [[\"content-length-range\", 0, 10]]}"));
                    byte[] form = PostForm(policy, _LargeBody);

                    for (int i = 0; i < _Iterations; i++)
                    {
                        using (HttpClient client = NewClient())
                        using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, s.BaseUrl + "/test-bucket"))
                        {
                            ByteArrayContent content = new ByteArrayContent(form);
                            content.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=" + _Boundary);
                            request.Content = content;
                            BucketLifecycleTests.Result r = await SendAsync(client, request, "iteration " + i, ct).ConfigureAwait(false);
                            AssertHelper.AreEqual(400, r.Status, "status (iteration " + i + "): " + r.Body);
                            AssertHelper.StringContains(r.Body, "<Code>EntityTooLarge</Code>", "code (iteration " + i + ")");
                        }
                    }
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A Transfer-Encoding: chunked upload refused before its body (RejectChunkedTransferEncoding) reaches HttpClient, " + _Iterations + " times", async (ct) =>
            {
                using (S3TestServer s = new S3TestServer(configure: (settings) => settings.RejectChunkedTransferEncoding = true))
                {
                    for (int i = 0; i < _Iterations; i++)
                    {
                        using (HttpClient client = NewClient())
                        using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, s.BaseUrl + "/test-bucket/large.bin"))
                        {
                            request.Content = new StreamContent(new UnknownLengthStream(_LargeBody), 65536);
                            request.Headers.TransferEncodingChunked = true;
                            BucketLifecycleTests.Result r = await SendAsync(client, request, "iteration " + i, ct).ConfigureAwait(false);
                            AssertHelper.AreEqual(501, r.Status, "status (iteration " + i + "): " + r.Body);
                            AssertHelper.StringContains(r.Body, "<Code>NotImplemented</Code>", "code (iteration " + i + ")");
                        }
                    }
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A raw client that writes its whole 16 MiB body before reading receives the early EntityTooLarge, " + _Iterations + " times", async (ct) =>
            {
                using (S3TestServer s = new S3TestServer())
                {
                    byte[] body = new byte[_LargeBody];
                    for (int i = 0; i < _Iterations; i++)
                    {
                        using (TcpClient client = new TcpClient())
                        {
                            await client.ConnectAsync(s.Hostname, s.Port, ct).ConfigureAwait(false);
                            NetworkStream network = client.GetStream();
                            byte[] head = Encoding.ASCII.GetBytes("PUT /test-bucket/large.bin HTTP/1.1\r\nHost: " + s.Hostname + ":" + s.Port + "\r\nContent-Length: " + body.Length + "\r\n\r\n");

                            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                            {
                                cts.CancelAfter(20000);
                                await network.WriteAsync(head, 0, head.Length, cts.Token).ConfigureAwait(false);
                                await network.WriteAsync(body, 0, body.Length, cts.Token).ConfigureAwait(false);

                                string response = await ReadToEndAsync(network, cts.Token).ConfigureAwait(false);
                                AssertHelper.StartsWith(response, "HTTP/1.1 400", "status (iteration " + i + ")");
                                AssertHelper.StringContains(response, "<Code>EntityTooLarge</Code>", "code (iteration " + i + ")");
                            }
                        }
                    }
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A refusal sent from AuthenticatedRequestHandler reaches HttpClient while it writes a 16 MiB body, " + _Iterations + " times", async (ct) =>
            {
                using (S3TestServer s = new S3TestServer(configure: (settings) =>
                {
                    settings.OperationLimits.MaxPutObjectSize = 1024L * 1024 * 1024;
                    settings.AuthenticatedRequestHandler = async (ctx) =>
                    {
                        await ctx.Response.Send(new S3ServerLibrary.S3Objects.Error(S3ServerLibrary.S3Objects.ErrorCode.AccessDenied)).ConfigureAwait(false);
                        return true;
                    };
                }))
                {
                    for (int i = 0; i < _Iterations; i++)
                    {
                        using (HttpClient client = NewClient())
                        using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, s.BaseUrl + "/test-bucket/large.bin"))
                        {
                            request.Content = new ByteArrayContent(new byte[_LargeBody]);
                            BucketLifecycleTests.Result r = await SendAsync(client, request, "iteration " + i, ct).ConfigureAwait(false);
                            AssertHelper.AreEqual(403, r.Status, "status (iteration " + i + "): " + r.Body);
                            AssertHelper.StringContains(r.Body, "<Code>AccessDenied</Code><Message>Access Denied</Message>", "code (iteration " + i + ")");
                        }
                    }
                }
            }, token).ConfigureAwait(false);
        }

        private static HttpClient NewClient()
        {
            SocketsHttpHandler handler = new SocketsHttpHandler();
            handler.PooledConnectionLifetime = TimeSpan.Zero;
            HttpClient client = new HttpClient(handler);
            client.Timeout = TimeSpan.FromSeconds(30);
            return client;
        }

        private static async Task<BucketLifecycleTests.Result> SendAsync(HttpClient client, HttpRequestMessage request, string label, CancellationToken token)
        {
            try
            {
                using (HttpResponseMessage response = await client.SendAsync(request, token).ConfigureAwait(false))
                {
                    BucketLifecycleTests.Result result = new BucketLifecycleTests.Result();
                    result.Status = (int)response.StatusCode;
                    result.Body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    return result;
                }
            }
            catch (HttpRequestException e)
            {
                throw new InvalidOperationException("The client did not receive the response (" + label + "): " + e.Message, e);
            }
        }

        private static async Task<string> ReadToEndAsync(NetworkStream network, CancellationToken token)
        {
            StringBuilder received = new StringBuilder();
            byte[] buffer = new byte[8192];

            while (true)
            {
                string text = received.ToString();
                int headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (headerEnd >= 0)
                {
                    int lengthAt = text.IndexOf("Content-Length: ", StringComparison.OrdinalIgnoreCase);
                    if (lengthAt >= 0 && lengthAt < headerEnd)
                    {
                        int lineEnd = text.IndexOf("\r\n", lengthAt, StringComparison.Ordinal);
                        int length = Int32.Parse(text.Substring(lengthAt + 16, lineEnd - lengthAt - 16).Trim());
                        if (text.Length >= headerEnd + 4 + length) return text;
                    }
                }

                int read = await network.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
                if (read < 1) return received.ToString();
                received.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }
        }

        private const string _Boundary = "----S3ServerDrainBoundary";

        private static byte[] PostForm(string policy, int fileSize)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                byte[] head = Encoding.ASCII.GetBytes(
                    "--" + _Boundary + "\r\nContent-Disposition: form-data; name=\"key\"\r\n\r\nlarge.bin\r\n"
                    + "--" + _Boundary + "\r\nContent-Disposition: form-data; name=\"policy\"\r\n\r\n" + policy + "\r\n"
                    + "--" + _Boundary + "\r\nContent-Disposition: form-data; name=\"file\"; filename=\"large.bin\"\r\n\r\n");
                ms.Write(head, 0, head.Length);
                ms.Write(new byte[fileSize], 0, fileSize);
                byte[] tail = Encoding.ASCII.GetBytes("\r\n--" + _Boundary + "--\r\n");
                ms.Write(tail, 0, tail.Length);
                return ms.ToArray();
            }
        }

        #endregion

        #region Private-Classes

        private sealed class UnknownLengthStream : Stream
        {
            private readonly long _Length;
            private long _Position = 0;

            public UnknownLengthStream(long length)
            {
                _Length = length;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }

            public override int Read(byte[] buffer, int offset, int count)
            {
                int n = (int)Math.Min(count, _Length - _Position);
                Array.Clear(buffer, offset, n);
                _Position += n;
                return n;
            }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        #endregion
    }
}
