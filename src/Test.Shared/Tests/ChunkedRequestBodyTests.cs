namespace Test.Shared.Tests
{
    using System;
    using System.Collections.Generic;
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
    /// Request bodies sent with HTTP/1.1 Transfer-Encoding: chunked reach the application as the entity body, without
    /// their HTTP framing, for plain and aws-chunked bodies; and the two chunk layers are reported separately.
    /// Requests are written over raw sockets so the exact bytes are under the test's control.
    /// </summary>
    public static class ChunkedRequestBodyTests
    {
        /// <summary>
        /// Run all chunked request body tests.
        /// </summary>
        /// <param name="runner">Test runner.</param>
        /// <param name="server">S3 test server (unused; each test starts its own server with keep-alive enabled).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task RunAllAsync(TestRunner runner, S3TestServer server, CancellationToken token = default)
        {
            await runner.RunTestAsync("Transfer-Encoding chunked PUT: Data is the body and the connection stays open", async (ct) =>
            {
                using (ChunkedServer s = new ChunkedServer())
                using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                {
                    NetworkStream network = client.GetStream();
                    await WriteAsync(network, ChunkedPut(s, "/bucket/one.txt", null, HttpChunks(Encoding.ASCII.GetBytes("hello chunked"), 5, 100)), ct).ConfigureAwait(false);
                    RawResponse first = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, first.StatusCode, "first status");
                    AssertHelper.AreEqual("hello chunked", Encoding.ASCII.GetString(s.LastBody), "body seen by Object.Write");
                    AssertHelper.IsTrue(s.LastTransferChunked, "TransferChunked");
                    AssertHelper.IsFalse(s.LastAwsChunked, "AwsChunked");

                    await WriteAsync(network, ChunkedPut(s, "/bucket/two.txt", null, HttpChunks(Encoding.ASCII.GetBytes("second"), 3)), ct).ConfigureAwait(false);
                    RawResponse second = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, second.StatusCode, "second status on the same connection");
                    AssertHelper.AreEqual("second", Encoding.ASCII.GetString(s.LastBody), "second body");
                }
            }, token).ConfigureAwait(false);

            foreach (int[] shape in new[] { new[] { 1, 65536 }, new[] { 7, 1024 * 1024 }, new[] { 65536, 3 * 1024 * 1024 } })
            {
                int chunkSize = shape[0];
                int bodySize = shape[1];
                await runner.RunTestAsync("Transfer-Encoding chunked PUT of " + bodySize + " bytes in " + chunkSize + "-byte chunks arrives intact", async (ct) =>
                {
                    byte[] body = Pattern(bodySize);
                    using (ChunkedServer s = new ChunkedServer())
                    using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                    {
                        NetworkStream network = client.GetStream();
                        await WriteAsync(network, ChunkedPut(s, "/bucket/big.bin", null, HttpChunks(body, chunkSize)), ct).ConfigureAwait(false);
                        RawResponse response = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(200, response.StatusCode, "status");
                        AssertHelper.AreEqual(body.Length, s.LastBody.Length, "length");
                        AssertHelper.IsTrue(Equal(body, s.LastBody), "bytes");
                    }
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("aws-chunked inside Transfer-Encoding chunked: ReadChunk returns the aws-chunked data and trailers", async (ct) =>
            {
                // The shape the AWS SDK for JavaScript v3 sends for a stream Body (recorded against Amazon S3, which stores "abc").
                byte[] aws = Encoding.ASCII.GetBytes("3\r\nabc\r\n0\r\nx-amz-checksum-crc32:NSRBwg==\r\n\r\n");
                Dictionary<string, string> headers = new Dictionary<string, string>
                {
                    { "Content-Encoding", "aws-chunked" },
                    { "x-amz-content-sha256", "STREAMING-UNSIGNED-PAYLOAD-TRAILER" },
                    { "x-amz-decoded-content-length", "3" },
                    { "x-amz-trailer", "x-amz-checksum-crc32" }
                };

                using (ChunkedServer s = new ChunkedServer(useReadChunk: true))
                using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                {
                    NetworkStream network = client.GetStream();
                    await WriteAsync(network, ChunkedPut(s, "/bucket/js.txt", headers, HttpChunks(aws, 4, 7, 1000)), ct).ConfigureAwait(false);
                    RawResponse response = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, response.StatusCode, "status");
                    AssertHelper.IsTrue(s.LastTransferChunked, "TransferChunked");
                    AssertHelper.IsTrue(s.LastAwsChunked, "AwsChunked");
                    AssertHelper.AreEqual(3L, s.LastDecodedContentLength, "DecodedContentLength");
                    AssertHelper.AreEqual("abc", Encoding.ASCII.GetString(s.LastBody), "decoded data");
                    AssertHelper.AreEqual("NSRBwg==", s.LastTrailers["x-amz-checksum-crc32"], "trailer");

                    await WriteAsync(network, ChunkedPut(s, "/bucket/js2.txt", headers, HttpChunks(aws, 100)), ct).ConfigureAwait(false);
                    RawResponse second = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, second.StatusCode, "second status on the same connection");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("aws-chunked inside Transfer-Encoding chunked: Data is the aws-chunked body without HTTP framing", async (ct) =>
            {
                string awsText = "3\r\nabc\r\n0\r\nx-amz-checksum-crc32:NSRBwg==\r\n\r\n";
                Dictionary<string, string> headers = new Dictionary<string, string>
                {
                    { "Content-Encoding", "aws-chunked" },
                    { "x-amz-content-sha256", "STREAMING-UNSIGNED-PAYLOAD-TRAILER" },
                    { "x-amz-decoded-content-length", "3" }
                };

                using (ChunkedServer s = new ChunkedServer())
                using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                {
                    NetworkStream network = client.GetStream();
                    await WriteAsync(network, ChunkedPut(s, "/bucket/js.txt", headers, HttpChunks(Encoding.ASCII.GetBytes(awsText), 5)), ct).ConfigureAwait(false);
                    RawResponse response = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, response.StatusCode, "status");
                    AssertHelper.AreEqual(awsText, Encoding.ASCII.GetString(s.LastBody), "aws-chunked body");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Signed aws-chunked with Content-Length: ReadChunk returns each frame and its signature", async (ct) =>
            {
                // The AWS CLI's shape: Content-Length, STREAMING-AWS4-HMAC-SHA256-PAYLOAD, no HTTP chunking.
                string sig1 = new string('a', 64);
                string sig2 = new string('b', 64);
                string sig3 = new string('c', 64);
                byte[] aws = Encoding.ASCII.GetBytes(
                    "5;chunk-signature=" + sig1 + "\r\nhello\r\n" +
                    "6;chunk-signature=" + sig2 + "\r\n world\r\n" +
                    "0;chunk-signature=" + sig3 + "\r\n\r\n");
                Dictionary<string, string> headers = new Dictionary<string, string>
                {
                    { "x-amz-content-sha256", "STREAMING-AWS4-HMAC-SHA256-PAYLOAD" },
                    { "x-amz-decoded-content-length", "11" }
                };

                using (ChunkedServer s = new ChunkedServer(useReadChunk: true))
                using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                {
                    NetworkStream network = client.GetStream();
                    await WriteAsync(network, ContentLengthPut(s, "/bucket/cli.txt", headers, aws), ct).ConfigureAwait(false);
                    RawResponse response = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, response.StatusCode, "status");
                    AssertHelper.IsFalse(s.LastTransferChunked, "TransferChunked");
                    AssertHelper.IsTrue(s.LastAwsChunked, "AwsChunked");
                    AssertHelper.AreEqual("hello world", Encoding.ASCII.GetString(s.LastBody), "decoded data");
                    AssertHelper.AreEqual(3, s.LastChunkMetadata.Count, "chunks");
                    AssertHelper.AreEqual("chunk-signature=" + sig1, s.LastChunkMetadata[0], "first signature");
                    AssertHelper.AreEqual("chunk-signature=" + sig3, s.LastChunkMetadata[2], "final signature");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Transfer-Encoding chunked: a client that closes before the terminal chunk makes Data throw", async (ct) =>
            {
                using (ChunkedServer s = new ChunkedServer())
                {
                    using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                    {
                        NetworkStream network = client.GetStream();
                        byte[] partial = ChunkedPut(s, "/bucket/cut.txt", null, Encoding.ASCII.GetBytes("5\r\nhello\r\n3\r\nab"));
                        await WriteAsync(network, partial, ct).ConfigureAwait(false);
                        client.Client.Shutdown(SocketShutdown.Send);
                        await Task.WhenAny(s.WriteCompleted.Task, Task.Delay(4000, ct)).ConfigureAwait(false);
                    }

                    AssertHelper.IsTrue(s.WriteCompleted.Task.IsCompleted, "Object.Write finished instead of hanging");
                    AssertHelper.IsNotNull(s.LastException, "reading Data threw");
                    AssertHelper.IsTrue(s.LastException is IOException, "an IOException, not a silent end of the body: " + s.LastException?.GetType().Name);
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Transfer-Encoding chunked: a malformed chunk size is answered with 400, never a hang", async (ct) =>
            {
                using (ChunkedServer s = new ChunkedServer())
                using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                {
                    NetworkStream network = client.GetStream();
                    await WriteAsync(network, ChunkedPut(s, "/bucket/bad.txt", null, Encoding.ASCII.GetBytes("zz\r\nhello\r\n0\r\n\r\n")), ct).ConfigureAwait(false);
                    RawResponse response = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(400, response.StatusCode, "status");
                    AssertHelper.StringContains(response.Body, "<Code>IncompleteBody</Code>", "error code");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Transfer-Encoding chunked: a body over MaxPutObjectSize without a decoded length is 400 EntityTooLarge", async (ct) =>
            {
                using (ChunkedServer s = new ChunkedServer(maxPutObjectSize: 1000))
                using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                {
                    NetworkStream network = client.GetStream();
                    await WriteAsync(network, ChunkedPut(s, "/bucket/large.bin", null, HttpChunks(Pattern(5000), 100)), ct).ConfigureAwait(false);
                    RawResponse response = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(400, response.StatusCode, "status");
                    AssertHelper.StringContains(response.Body, "<Code>EntityTooLarge</Code>", "error code");
                    AssertHelper.StringContains(response.Body, "<MaxSizeAllowed>1000</MaxSizeAllowed>", "limit");
                    AssertHelper.IsFalse(response.Body.Contains("<ProposedSize>"), "no ProposedSize: the body is not read past the limit");
                    AssertHelper.IsTrue(s.BytesSeen <= 1000, "the callback saw no more than the limit (" + s.BytesSeen + ")");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Transfer-Encoding chunked: an error before the body is read still reaches the client", async (ct) =>
            {
                using (ChunkedServer s = new ChunkedServer(throwBeforeReading: true))
                using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                {
                    NetworkStream network = client.GetStream();
                    await WriteAsync(network, ChunkedPut(s, "/bucket/denied.txt", null, HttpChunks(Encoding.ASCII.GetBytes("unread body"), 4)), ct).ConfigureAwait(false);
                    RawResponse response = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(403, response.StatusCode, "status");
                    AssertHelper.StringContains(response.Body, "<Code>AccessDenied</Code>", "error code");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Transfer-Encoding chunked UploadPart: Data is the body", async (ct) =>
            {
                using (ChunkedServer s = new ChunkedServer())
                using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                {
                    NetworkStream network = client.GetStream();
                    await WriteAsync(network, ChunkedPut(s, "/bucket/part.bin?partNumber=2&uploadId=abc", null, HttpChunks(Encoding.ASCII.GetBytes("part body"), 2)), ct).ConfigureAwait(false);
                    RawResponse response = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, response.StatusCode, "status");
                    AssertHelper.AreEqual("part body", Encoding.ASCII.GetString(s.LastBody), "part body");
                    AssertHelper.AreEqual("UploadPart", s.LastCallback, "callback");
                }
            }, token).ConfigureAwait(false);

            foreach (string[] c in new[]
            {
                new[] { "no trailer", "3\r\nabc\r\n0\r\n\r\n" },
                new[] { "a different trailer", "3\r\nabc\r\n0\r\nx-amz-checksum-sha256:AAAA\r\n\r\n" },
                new[] { "an extra trailer", "3\r\nabc\r\n0\r\nx-amz-checksum-crc32:NSRBwg==\r\nx-amz-checksum-sha1:AAAA\r\n\r\n" }
            })
            {
                string what = c[0];
                byte[] framed = Encoding.ASCII.GetBytes(c[1]);
                await runner.RunTestAsync("aws-chunked PutObject naming x-amz-checksum-crc32 in x-amz-trailer but sending " + what + " is 400 MalformedTrailerError and nothing is stored", async (ct) =>
                {
                    Dictionary<string, string> headers = new Dictionary<string, string>
                    {
                        { "Content-Encoding", "aws-chunked" },
                        { "x-amz-content-sha256", "STREAMING-UNSIGNED-PAYLOAD-TRAILER" },
                        { "x-amz-decoded-content-length", "3" },
                        { "x-amz-trailer", "x-amz-checksum-crc32" }
                    };

                    using (ChunkedServer s = new ChunkedServer(useReadChunk: true))
                    using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                    {
                        NetworkStream network = client.GetStream();
                        await WriteAsync(network, ChunkedPut(s, "/bucket/trailer.txt", headers, HttpChunks(framed, 5)), ct).ConfigureAwait(false);
                        RawResponse response = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(400, response.StatusCode, "status: " + response.Body);
                        AssertHelper.StringContains(response.Body, "<Code>MalformedTrailerError</Code>", "code");
                        AssertHelper.StringContains(response.Body, "The request contained trailing data that was not well-formed or did not conform to our published schema.", "message");
                        AssertHelper.AreEqual(0, s.LastBody.Length, "the callback never finished storing");
                        AssertHelper.IsTrue(s.LastException is S3Exception, "ReadChunk threw S3Exception");
                    }
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("aws-chunked ACL body (DataAsBytes) missing the trailer x-amz-trailer names is 400 MalformedTrailerError", async (ct) =>
            {
                string acp = "<AccessControlPolicy><Owner><ID>admin</ID></Owner><AccessControlList></AccessControlList></AccessControlPolicy>";
                string aws = acp.Length.ToString("x") + "\r\n" + acp + "\r\n0\r\n\r\n";
                Dictionary<string, string> headers = new Dictionary<string, string>
                {
                    { "Content-Encoding", "aws-chunked" },
                    { "x-amz-content-sha256", "STREAMING-UNSIGNED-PAYLOAD-TRAILER" },
                    { "x-amz-trailer", "x-amz-checksum-crc32" }
                };

                using (ChunkedServer s = new ChunkedServer())
                using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                {
                    NetworkStream network = client.GetStream();
                    await WriteAsync(network, ChunkedPut(s, "/bucket/key.txt?acl", headers, HttpChunks(Encoding.ASCII.GetBytes(aws), 40)), ct).ConfigureAwait(false);
                    RawResponse response = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(400, response.StatusCode, "status: " + response.Body);
                    AssertHelper.StringContains(response.Body, "<Code>MalformedTrailerError</Code>", "code");
                    AssertHelper.AreEqual(0, s.Callbacks, "callback not invoked");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Transfer-Encoding chunked PutObjectAcl with an aws-chunked body: the policy is decoded", async (ct) =>
            {
                string acp = "<AccessControlPolicy><Owner><ID>admin</ID></Owner><AccessControlList></AccessControlList></AccessControlPolicy>";
                string aws = acp.Length.ToString("x") + "\r\n" + acp + "\r\n0\r\nx-amz-checksum-crc32:AAAAAA==\r\n\r\n";
                Dictionary<string, string> headers = new Dictionary<string, string>
                {
                    { "Content-Encoding", "aws-chunked" },
                    { "x-amz-content-sha256", "STREAMING-UNSIGNED-PAYLOAD-TRAILER" },
                    { "x-amz-trailer", "x-amz-checksum-crc32" }
                };

                using (ChunkedServer s = new ChunkedServer())
                using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                {
                    NetworkStream network = client.GetStream();
                    await WriteAsync(network, ChunkedPut(s, "/bucket/key.txt?acl", headers, HttpChunks(Encoding.ASCII.GetBytes(aws), 9)), ct).ConfigureAwait(false);
                    RawResponse response = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, response.StatusCode, "status: " + response.Body);
                    AssertHelper.AreEqual("WriteAcl", s.LastCallback, "callback");
                    AssertHelper.AreEqual("admin", s.LastPolicy.Owner.ID, "owner");
                    AssertHelper.AreEqual("AAAAAA==", s.LastTrailers["x-amz-checksum-crc32"], "trailer");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Transfer-Encoding chunked PutBucketOwnershipControls: the body is de-framed", async (ct) =>
            {
                string xml = "<OwnershipControls><Rule><ObjectOwnership>BucketOwnerPreferred</ObjectOwnership></Rule></OwnershipControls>";
                using (ChunkedServer s = new ChunkedServer())
                using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                {
                    NetworkStream network = client.GetStream();
                    await WriteAsync(network, ChunkedPut(s, "/bucket?ownershipControls", null, HttpChunks(Encoding.ASCII.GetBytes(xml), 11)), ct).ConfigureAwait(false);
                    RawResponse response = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, response.StatusCode, "status: " + response.Body);
                    AssertHelper.AreEqual(S3ServerLibrary.S3Objects.ObjectOwnershipEnum.BucketOwnerPreferred, s.LastOwnership.Rules[0].ObjectOwnership, "rule");
                }
            }, token).ConfigureAwait(false);

            foreach (string path in new[] { "/bucket/te.txt", "/bucket/te.bin?partNumber=1&uploadId=abc" })
            {
                string captured = path;
                await runner.RunTestAsync("RejectChunkedTransferEncoding: plain chunked " + (path.Contains("partNumber") ? "UploadPart" : "PutObject") + " is 501 NotImplemented naming Transfer-Encoding", async (ct) =>
                {
                    using (ChunkedServer s = new ChunkedServer(rejectChunked: true))
                    using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                    {
                        NetworkStream network = client.GetStream();
                        await WriteAsync(network, ChunkedPut(s, captured, null, HttpChunks(Encoding.ASCII.GetBytes("plain chunked body"), 5)), ct).ConfigureAwait(false);
                        RawResponse response = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(501, response.StatusCode, "status");
                        AssertHelper.StringContains(response.Body,
                            "<Code>NotImplemented</Code><Message>A header you provided implies functionality that is not implemented</Message><Header>Transfer-Encoding</Header>",
                            "error");
                        AssertHelper.AreEqual(0, s.Callbacks, "no callback ran");
                    }
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("RejectChunkedTransferEncoding: aws-chunked inside Transfer-Encoding chunked is still accepted", async (ct) =>
            {
                byte[] aws = Encoding.ASCII.GetBytes("3\r\nabc\r\n0\r\nx-amz-checksum-crc32:NSRBwg==\r\n\r\n");
                Dictionary<string, string> headers = new Dictionary<string, string>
                {
                    { "Content-Encoding", "aws-chunked" },
                    { "x-amz-content-sha256", "STREAMING-UNSIGNED-PAYLOAD-TRAILER" },
                    { "x-amz-decoded-content-length", "3" }
                };

                using (ChunkedServer s = new ChunkedServer(useReadChunk: true, rejectChunked: true))
                using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                {
                    NetworkStream network = client.GetStream();
                    await WriteAsync(network, ChunkedPut(s, "/bucket/js.txt", headers, HttpChunks(aws, 7)), ct).ConfigureAwait(false);
                    RawResponse response = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, response.StatusCode, "status");
                    AssertHelper.AreEqual("abc", Encoding.ASCII.GetString(s.LastBody), "decoded data");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("RejectChunkedTransferEncoding: a Content-Length PutObject and a chunked ACL body are unaffected", async (ct) =>
            {
                using (ChunkedServer s = new ChunkedServer(rejectChunked: true))
                using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                {
                    NetworkStream network = client.GetStream();
                    await WriteAsync(network, ContentLengthPut(s, "/bucket/cl.txt", null, Encoding.ASCII.GetBytes("sized")), ct).ConfigureAwait(false);
                    RawResponse first = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, first.StatusCode, "Content-Length PUT");
                    AssertHelper.AreEqual("sized", Encoding.ASCII.GetString(s.LastBody), "body");

                }

                using (ChunkedServer s = new ChunkedServer(rejectChunked: true))
                using (TcpClient client = await s.ConnectAsync().ConfigureAwait(false))
                {
                    NetworkStream network = client.GetStream();
                    string acp = "<AccessControlPolicy><Owner><ID>admin</ID></Owner><AccessControlList></AccessControlList></AccessControlPolicy>";
                    await WriteAsync(network, ChunkedPut(s, "/bucket/cl.txt?acl", null, HttpChunks(Encoding.ASCII.GetBytes(acp), 20)), ct).ConfigureAwait(false);
                    RawResponse second = await RawResponse.ReadAsync(network, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, second.StatusCode, "chunked PutObjectAcl");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("HTTP/2 (h2c) PUT: Data is the body, unchanged", async (ct) =>
            {
                using (ChunkedServer s = new ChunkedServer(http2: true))
                using (HttpClient client = new HttpClient())
                {
                    client.DefaultRequestVersion = HttpVersion.Version20;
                    client.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
                    byte[] body = Pattern(100000);
                    using (HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Put, "http://127.0.0.1:" + s.Port + "/bucket/h2.bin"))
                    {
                        request.Version = HttpVersion.Version20;
                        request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
                        request.Content = new StreamContent(new MemoryStream(body));
                        using (HttpResponseMessage response = await client.SendAsync(request, ct).ConfigureAwait(false))
                        {
                            AssertHelper.AreEqual(2, response.Version.Major, "HTTP/2 was used");
                            AssertHelper.StatusCodeEquals(HttpStatusCode.OK, response, "status");
                        }
                    }

                    AssertHelper.IsFalse(s.LastTransferChunked, "TransferChunked");
                    AssertHelper.IsTrue(Equal(body, s.LastBody), "bytes");
                }
            }, token).ConfigureAwait(false);
        }

        #region Helpers

        private sealed class ChunkedServer : IDisposable
        {
            public int Port { get; private set; }
            public byte[] LastBody { get; private set; } = Array.Empty<byte>();
            public bool LastTransferChunked { get; private set; }
            public bool LastAwsChunked { get; private set; }
            public long? LastDecodedContentLength { get; private set; }
            public System.Collections.Specialized.NameValueCollection LastTrailers { get; private set; }
            public List<string> LastChunkMetadata { get; private set; } = new List<string>();
            public Exception LastException { get; private set; }
            public string LastCallback { get; private set; }
            public long BytesSeen { get; private set; }
            public TaskCompletionSource<bool> WriteCompleted { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            private S3Server _Server;
            private bool _UseReadChunk;
            private bool _ThrowBeforeReading;

            public int Callbacks { get; private set; }
            public S3ServerLibrary.S3Objects.AccessControlPolicy LastPolicy { get; private set; }
            public S3ServerLibrary.S3Objects.OwnershipControls LastOwnership { get; private set; }

            public ChunkedServer(bool useReadChunk = false, long maxPutObjectSize = 64L * 1024 * 1024, bool throwBeforeReading = false, bool http2 = false, bool rejectChunked = false)
            {
                _UseReadChunk = useReadChunk;
                _ThrowBeforeReading = throwBeforeReading;
                Port = S3TestServer.GetAvailablePort();

                S3ServerSettings settings = new S3ServerSettings();
                settings.Webserver.Hostname = "127.0.0.1";
                settings.Webserver.Port = Port;
                settings.Webserver.Ssl.Enable = false;
                settings.Webserver.IO.EnableKeepAlive = true;
                if (http2)
                {
                    settings.Webserver.Protocols.EnableHttp2 = true;
                    settings.Webserver.Protocols.EnableHttp2Cleartext = true;
                }

                settings.OperationLimits.MaxPutObjectSize = maxPutObjectSize;
                settings.RejectChunkedTransferEncoding = rejectChunked;

                _Server = new S3Server(settings);
                _Server.Object.Write = (ctx) => Capture(ctx, "Write");
                _Server.Object.UploadPart = (ctx) => Capture(ctx, "UploadPart");
                _Server.Object.WriteAcl = async (ctx, acp) =>
                {
                    Callbacks++;
                    LastCallback = "WriteAcl";
                    LastPolicy = acp;
                    LastTrailers = ctx.Request.Trailers;
                };
                _Server.Bucket.WriteOwnershipControls = async (ctx, oc) =>
                {
                    Callbacks++;
                    LastCallback = "WriteOwnershipControls";
                    LastOwnership = oc;
                };
                _Server.Start();
            }

            public async Task<TcpClient> ConnectAsync()
            {
                TcpClient client = new TcpClient();
                await client.ConnectAsync("127.0.0.1", Port).ConfigureAwait(false);
                return client;
            }

            private async Task Capture(S3Context ctx, string callback)
            {
                Callbacks++;
                LastCallback = callback;
                LastTransferChunked = ctx.Request.TransferChunked;
                LastAwsChunked = ctx.Request.AwsChunked;
                LastDecodedContentLength = ctx.Request.DecodedContentLength;
                LastChunkMetadata = new List<string>();
                BytesSeen = 0;

                try
                {
                    if (_ThrowBeforeReading) throw new S3Exception(new Error(ErrorCode.AccessDenied));

                    using (MemoryStream ms = new MemoryStream())
                    {
                        if (_UseReadChunk)
                        {
                            while (true)
                            {
                                WatsonWebserver.Core.Chunk chunk = await ctx.Request.ReadChunk().ConfigureAwait(false);
                                LastChunkMetadata.Add(chunk.Metadata);
                                if (chunk.Data != null) ms.Write(chunk.Data, 0, chunk.Data.Length);
                                if (chunk.IsFinal) break;
                            }

                            LastTrailers = ctx.Request.Trailers;
                        }
                        else
                        {
                            byte[] buffer = new byte[8192];
                            while (true)
                            {
                                int read = await ctx.Request.Data.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                                if (read < 1) break;
                                ms.Write(buffer, 0, read);
                                BytesSeen += read;
                            }
                        }

                        LastBody = ms.ToArray();
                    }
                }
                catch (Exception e)
                {
                    LastException = e;
                    throw;
                }
                finally
                {
                    WriteCompleted.TrySetResult(true);
                }
            }

            public void Dispose()
            {
                _Server?.Stop();
                _Server?.Dispose();
            }
        }

        private sealed class RawResponse
        {
            public int StatusCode { get; private set; }
            public string Body { get; private set; } = "";

            public static async Task<RawResponse> ReadAsync(NetworkStream network, CancellationToken token)
            {
                using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    cts.CancelAfter(4000);
                    List<byte> buffer = new List<byte>();
                    byte[] one = new byte[1];

                    while (true)
                    {
                        int read = await network.ReadAsync(one, 0, 1, cts.Token).ConfigureAwait(false);
                        if (read < 1) throw new IOException("The server closed the connection without a complete response.");
                        buffer.Add(one[0]);
                        int n = buffer.Count;
                        if (n >= 4 && buffer[n - 4] == '\r' && buffer[n - 3] == '\n' && buffer[n - 2] == '\r' && buffer[n - 1] == '\n') break;
                    }

                    string head = Encoding.ASCII.GetString(buffer.ToArray());
                    RawResponse response = new RawResponse();
                    response.StatusCode = Int32.Parse(head.Split(' ')[1]);

                    long contentLength = 0;
                    foreach (string line in head.Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                            contentLength = Int64.Parse(line.Substring(15).Trim());
                    }

                    byte[] body = new byte[contentLength];
                    int offset = 0;
                    while (offset < body.Length)
                    {
                        int read = await network.ReadAsync(body, offset, body.Length - offset, cts.Token).ConfigureAwait(false);
                        if (read < 1) throw new IOException("The server closed the connection inside the response body.");
                        offset += read;
                    }

                    response.Body = Encoding.UTF8.GetString(body);
                    return response;
                }
            }
        }

        private static byte[] ChunkedPut(ChunkedServer s, string pathAndQuery, Dictionary<string, string> headers, byte[] framedBody)
        {
            return Request("PUT", s, pathAndQuery, headers, "Transfer-Encoding: chunked\r\n", framedBody);
        }

        private static byte[] ContentLengthPut(ChunkedServer s, string pathAndQuery, Dictionary<string, string> headers, byte[] body)
        {
            return Request("PUT", s, pathAndQuery, headers, "Content-Length: " + body.Length + "\r\n", body);
        }

        private static byte[] Request(string method, ChunkedServer s, string pathAndQuery, Dictionary<string, string> headers, string framingHeader, byte[] body)
        {
            StringBuilder head = new StringBuilder();
            head.Append(method + " " + pathAndQuery + " HTTP/1.1\r\n");
            head.Append("Host: 127.0.0.1:" + s.Port + "\r\n");
            head.Append(framingHeader);
            if (headers != null)
            {
                foreach (KeyValuePair<string, string> h in headers) head.Append(h.Key + ": " + h.Value + "\r\n");
            }

            head.Append("\r\n");
            byte[] headBytes = Encoding.ASCII.GetBytes(head.ToString());
            byte[] ret = new byte[headBytes.Length + body.Length];
            Buffer.BlockCopy(headBytes, 0, ret, 0, headBytes.Length);
            Buffer.BlockCopy(body, 0, ret, headBytes.Length, body.Length);
            return ret;
        }

        /// <summary>
        /// Frame data as HTTP chunks of the given sizes (the last size repeats), ending with the terminal chunk.
        /// </summary>
        private static byte[] HttpChunks(byte[] data, params int[] sizes)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                int offset = 0;
                int index = 0;
                while (offset < data.Length)
                {
                    int size = Math.Min(sizes[Math.Min(index, sizes.Length - 1)], data.Length - offset);
                    byte[] header = Encoding.ASCII.GetBytes(size.ToString("x") + "\r\n");
                    ms.Write(header, 0, header.Length);
                    ms.Write(data, offset, size);
                    ms.Write(new byte[] { 13, 10 }, 0, 2);
                    offset += size;
                    index++;
                }

                byte[] end = Encoding.ASCII.GetBytes("0\r\n\r\n");
                ms.Write(end, 0, end.Length);
                return ms.ToArray();
            }
        }

        private static byte[] Pattern(int length)
        {
            byte[] ret = new byte[length];
            for (int i = 0; i < length; i++) ret[i] = (byte)((i * 31 + 7) % 251);
            return ret;
        }

        private static bool Equal(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }

            return true;
        }

        private static async Task WriteAsync(NetworkStream network, byte[] data, CancellationToken token)
        {
            await network.WriteAsync(data, 0, data.Length, token).ConfigureAwait(false);
            await network.FlushAsync(token).ConfigureAwait(false);
        }

        #endregion
    }
}
