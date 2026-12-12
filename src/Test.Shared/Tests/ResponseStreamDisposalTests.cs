namespace Test.Shared.Tests
{
    using System;
    using System.IO;
    using System.Net;
    using System.Net.Http;
    using System.Net.Sockets;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// S3Server owns the stream in the S3Object a read callback returns, and disposes it however the request ends.
    /// Applications release locks and file handles when that happens.
    /// </summary>
    public static class ResponseStreamDisposalTests
    {
        /// <summary>
        /// Run all response stream disposal tests.
        /// </summary>
        /// <param name="runner">Test runner.</param>
        /// <param name="server">S3 test server.</param>
        /// <param name="token">Cancellation token.</param>
        public static async Task RunAllAsync(TestRunner runner, S3TestServer server, CancellationToken token = default)
        {
            await runner.RunTestAsync("Object.Read stream is disposed after a complete response", async (ct) =>
            {
                TrackedStream stream = ServeRead(server, 1000);
                HttpResponseMessage response = await GetAsync(server, null, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(HttpStatusCode.OK, response, "read");
                AssertHelper.AreEqual(1000, (await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false)).Length, "body length");
                await AssertDisposedAsync(stream).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Object.Read stream is disposed for a zero-byte object", async (ct) =>
            {
                TrackedStream stream = ServeRead(server, 0);
                HttpResponseMessage response = await GetAsync(server, null, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(HttpStatusCode.OK, response, "empty read");
                AssertHelper.AreEqual(0, (await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false)).Length, "body length");
                await AssertDisposedAsync(stream).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Object.Read returning no stream for a zero-byte object still succeeds", async (ct) =>
            {
                server.Server.Object.Read = async (ctx) => Build(0, null);
                HttpResponseMessage response = await GetAsync(server, null, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(HttpStatusCode.OK, response, "null stream");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Object.Read stream is disposed when the client disconnects mid-download", async (ct) =>
            {
                // Far larger than any socket buffer, so the server is still sending when the client leaves.
                TrackedStream stream = ServeRead(server, 1024L * 1024 * 1024);

                using (TcpClient client = new TcpClient())
                {
                    await client.ConnectAsync(server.Hostname, server.Port).ConfigureAwait(false);
                    client.LingerState = new LingerOption(true, 0);
                    NetworkStream network = client.GetStream();
                    byte[] request = Encoding.ASCII.GetBytes("GET /" + server.Bucket + "/tracked.bin HTTP/1.1\r\nHost: " + server.Hostname + ":" + server.Port + "\r\n\r\n");
                    await network.WriteAsync(request, 0, request.Length, ct).ConfigureAwait(false);
                    byte[] buffer = new byte[4096];
                    AssertHelper.IsGreaterThan(await network.ReadAsync(buffer, 0, buffer.Length, ct).ConfigureAwait(false), 0, "bytes received before disconnecting");
                }

                await AssertDisposedAsync(stream).ConfigureAwait(false);
                AssertHelper.IsTrue(stream.Position < stream.Length, "the download was cut short");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Object.Read stream is disposed when reading it fails", async (ct) =>
            {
                TrackedStream stream = new TrackedStream(1024 * 1024, 100000);
                server.Server.Object.Read = async (ctx) => Build(stream.Length, stream);

                try
                {
                    HttpResponseMessage response = await GetAsync(server, null, ct).ConfigureAwait(false);
                    await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                }
                catch (Exception e) when (e is HttpRequestException || e is IOException)
                {
                    // The response is cut off, which the client may report as an error.
                }

                await AssertDisposedAsync(stream).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Object.ReadRange stream is disposed for a suffix range of a zero-byte object", async (ct) =>
            {
                TrackedStream stream = ServeRange(server, 0, 0);
                HttpResponseMessage response = await GetAsync(server, "bytes=-1", ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(HttpStatusCode.OK, response, "empty suffix range");
                await AssertDisposedAsync(stream).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Object.ReadRange stream is disposed when the range is unsatisfiable", async (ct) =>
            {
                TrackedStream stream = ServeRange(server, 5, 5);
                HttpResponseMessage response = await GetAsync(server, "bytes=100-200", ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(HttpStatusCode.RequestedRangeNotSatisfiable, response, "unsatisfiable range");
                await AssertDisposedAsync(stream).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Object.ReadRange stream is disposed when a suffix range has no TotalSize", async (ct) =>
            {
                TrackedStream stream = ServeRange(server, 3, null);
                HttpResponseMessage response = await GetAsync(server, "bytes=-3", ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(HttpStatusCode.InternalServerError, response, "missing TotalSize");
                await AssertDisposedAsync(stream).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("S3Response.Send disposes a stream sent from PreRequestHandler", async (ct) =>
            {
                TrackedStream stream = new TrackedStream(0);
                server.Server.Settings.PreRequestHandler = async (ctx) =>
                {
                    ctx.Response.StatusCode = 200;
                    await ctx.Response.Send(0, stream).ConfigureAwait(false);
                    return true;
                };

                HttpResponseMessage response = await GetAsync(server, null, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(HttpStatusCode.OK, response, "pre-request handler");
                await AssertDisposedAsync(stream).ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("S3Response.Send of the request body leaves the connection open for the next request", async (ct) =>
            {
                S3ServerSettings settings = new S3ServerSettings();
                settings.Webserver.Hostname = "127.0.0.1";
                settings.Webserver.Port = S3TestServer.GetAvailablePort();
                settings.Webserver.Ssl.Enable = false;
                settings.Webserver.IO.EnableKeepAlive = true;
                settings.PreRequestHandler = async (ctx) =>
                {
                    ctx.Response.StatusCode = 200;
                    await ctx.Response.Send(ctx.Http.Request.ContentLength, ctx.Http.Request.Data).ConfigureAwait(false);
                    return true;
                };

                // One raw connection, so a closed connection cannot be hidden by the client opening another.
                using (S3Server keepAlive = new S3Server(settings))
                using (TcpClient client = new TcpClient())
                {
                    keepAlive.Start();
                    await client.ConnectAsync("127.0.0.1", settings.Webserver.Port).ConfigureAwait(false);
                    NetworkStream network = client.GetStream();

                    foreach (string body in new[] { "first", "", "third" })
                    {
                        byte[] request = Encoding.ASCII.GetBytes("PUT /" + server.Bucket + "/echo.bin HTTP/1.1\r\nHost: 127.0.0.1:" + settings.Webserver.Port + "\r\nContent-Length: " + body.Length + "\r\n\r\n" + body);
                        await network.WriteAsync(request, 0, request.Length, ct).ConfigureAwait(false);
                        string response = await ReadResponseAsync(network, body.Length, ct).ConfigureAwait(false);
                        AssertHelper.StartsWith(response, "HTTP/1.1 200", "echo status for '" + body + "'");
                        AssertHelper.IsTrue(response.EndsWith("\r\n\r\n" + body, StringComparison.Ordinal), "echo body for '" + body + "'");
                    }
                }
            }, token).ConfigureAwait(false);
        }

        private static async Task<string> ReadResponseAsync(NetworkStream network, int bodyLength, CancellationToken token)
        {
            StringBuilder received = new StringBuilder();
            byte[] buffer = new byte[4096];

            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                cts.CancelAfter(5000);

                while (true)
                {
                    int headerEnd = received.ToString().IndexOf("\r\n\r\n", StringComparison.Ordinal);
                    if (headerEnd >= 0 && received.Length >= headerEnd + 4 + bodyLength) return received.ToString();

                    int read = await network.ReadAsync(buffer, 0, buffer.Length, cts.Token).ConfigureAwait(false);
                    if (read < 1) throw new IOException("The server closed the connection.");
                    received.Append(Encoding.ASCII.GetString(buffer, 0, read));
                }
            }
        }

        private static S3Object Build(long size, Stream stream)
        {
            return new S3Object("tracked.bin", "1", true, DateTime.UtcNow, "etag", size, new Owner("owner", "owner"), stream, "application/octet-stream");
        }

        private static TrackedStream ServeRead(S3TestServer server, long size)
        {
            TrackedStream stream = new TrackedStream(size);
            server.Server.Object.Read = async (ctx) => Build(size, stream);
            return stream;
        }

        private static TrackedStream ServeRange(S3TestServer server, long size, long? totalSize)
        {
            TrackedStream stream = new TrackedStream(size);
            server.Server.Object.ReadRange = async (ctx) =>
            {
                S3Object obj = Build(size, stream);
                obj.TotalSize = totalSize;
                return obj;
            };
            return stream;
        }

        private static async Task<HttpResponseMessage> GetAsync(S3TestServer server, string range, CancellationToken token)
        {
            HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, server.BaseUrl + "/" + server.Bucket + "/tracked.bin");
            if (range != null) request.Headers.TryAddWithoutValidation("Range", range);
            return await server.HttpClient.SendAsync(request, token).ConfigureAwait(false);
        }

        private static async Task AssertDisposedAsync(TrackedStream stream)
        {
            Task first = await Task.WhenAny(stream.Disposed, Task.Delay(5000)).ConfigureAwait(false);
            AssertHelper.IsTrue(first == stream.Disposed, "the stream was disposed");
        }
    }
}
