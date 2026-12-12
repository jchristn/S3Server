namespace Test.Shared.Tests
{
    using System;
    using System.Net.Http;
    using System.Threading;
    using System.Threading.Tasks;
    using S3ServerLibrary;

    /// <summary>
    /// Virtual-hosted-style and path-style requests are told apart by the hostname the client addressed (the Host
    /// header), not by the address the server is bound to; the bare base domain is path-style; and bucket names and keys
    /// are decoded as Amazon S3 decodes them.  The server under test binds to 127.0.0.1, a specific address.
    /// </summary>
    public static class VirtualHostingTests
    {
        private static readonly string[] _BaseDomains = new[] { "s3.example.com", "s3.other.test" };

        /// <summary>
        /// Run all virtual hosting tests.
        /// </summary>
        /// <param name="runner">Test runner.</param>
        /// <param name="server">S3 test server (unused; each test starts its own).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task RunAllAsync(TestRunner runner, S3TestServer server, CancellationToken token = default)
        {
            foreach (string[] c in new[]
            {
                // host, path, expected style, bucket, key, base domain
                new[] { "photos.s3.example.com", "/cat.jpg", "VirtualHostedStyle", "photos", "cat.jpg", "s3.example.com" },
                new[] { "photos.s3.other.test", "/a/b/c.txt", "VirtualHostedStyle", "photos", "a/b/c.txt", "s3.other.test" },
                new[] { "my.dotted.bucket.s3.example.com", "/k.txt", "VirtualHostedStyle", "my.dotted.bucket", "k.txt", "s3.example.com" },
                new[] { "photos.s3.example.com", "/a%2Fb.txt", "VirtualHostedStyle", "photos", "a/b.txt", "s3.example.com" },
                new[] { "photos.s3.example.com", "/with%20space.txt", "VirtualHostedStyle", "photos", "with space.txt", "s3.example.com" },
                new[] { "photos.s3.example.com", "/%C3%A9t%C3%A9.txt", "VirtualHostedStyle", "photos", "été.txt", "s3.example.com" },
                new[] { "photos.s3.example.com", "/a+b.txt", "VirtualHostedStyle", "photos", "a b.txt", "s3.example.com" },
                new[] { "s3.example.com", "/photos/a+b.txt", "PathStyle", "photos", "a b.txt", "s3.example.com" },
                new[] { "s3.example.com", "/photos/dir/k.txt", "PathStyle", "photos", "dir/k.txt", "s3.example.com" },
                new[] { "S3.Example.COM", "/photos/k.txt", "PathStyle", "photos", "k.txt", "s3.example.com" },
                new[] { "unrelated.host", "/photos/k.txt", "PathStyle", "photos", "k.txt", null }
            })
            {
                string host = c[0];
                string path = c[1];
                string style = c[2];
                string bucket = c[3];
                string key = c[4];
                string baseDomain = c[5];
                await runner.RunTestAsync("Host " + host + " GET " + path + " is " + style + " bucket '" + bucket + "' key '" + key + "'", async (ct) =>
                {
                    using (HostServer s = new HostServer())
                    {
                        await s.SendAsync("GET", host, path, ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(style, s.Style.ToString(), "style");
                        AssertHelper.AreEqual(bucket, s.Bucket, "bucket");
                        AssertHelper.AreEqual(key, s.Key, "key");
                        AssertHelper.AreEqual(baseDomain, s.BaseDomain, "base domain");
                        AssertHelper.AreEqual(host, s.Hostname, "Hostname is the Host header's name, not the bind address");
                    }
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("The bare base domain with GET / is ListBuckets", async (ct) =>
            {
                using (HostServer s = new HostServer())
                {
                    await s.SendAsync("GET", "s3.example.com", "/", ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(S3RequestType.ListBuckets, s.Type, "type");
                    AssertHelper.AreEqual(S3RequestStyle.PathStyle, s.Style, "style");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("The bare base domain with PUT /bucket is CreateBucket for that bucket", async (ct) =>
            {
                using (HostServer s = new HostServer())
                {
                    await s.SendAsync("PUT", "s3.example.com", "/new-bucket", ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(S3RequestType.BucketWrite, s.Type, "type");
                    AssertHelper.AreEqual("new-bucket", s.Bucket, "bucket");
                    AssertHelper.IsNull(s.Key, "key");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A virtual-hosted GET / is ListObjects on the bucket", async (ct) =>
            {
                using (HostServer s = new HostServer())
                {
                    await s.SendAsync("GET", "photos.s3.example.com", "/", ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(S3RequestType.BucketRead, s.Type, "type");
                    AssertHelper.AreEqual("photos", s.Bucket, "bucket");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A Host header with a port matches the base domain", async (ct) =>
            {
                using (HostServer s = new HostServer())
                {
                    await s.SendAsync("GET", "photos.s3.example.com:8443", "/k.txt", ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(S3RequestStyle.VirtualHostedStyle, s.Style, "style");
                    AssertHelper.AreEqual("photos", s.Bucket, "bucket");
                    AssertHelper.AreEqual("photos.s3.example.com", s.Hostname, "Hostname");
                }
            }, token).ConfigureAwait(false);

            foreach (string[] c in new[]
            {
                new[] { "example.com", "example.com" },
                new[] { "example.com:9000", "example.com" },
                new[] { "[::1]:9000", "::1" },
                new[] { "[::1]", "::1" },
                new[] { "::1", "::1" },
                new[] { "", null }
            })
            {
                string input = c[0];
                string expected = c[1];
                await runner.RunTestAsync("Host '" + input + "' has hostname '" + (expected ?? "(null)") + "'", async (ct) =>
                {
                    AssertHelper.AreEqual(expected, S3Request.HostWithoutPort(input), "hostname");
                    await Task.CompletedTask.ConfigureAwait(false);
                }, token).ConfigureAwait(false);
            }
        }

        #region Helpers

        private sealed class HostServer : IDisposable
        {
            public S3TestServer Server { get; private set; }
            public S3RequestType Type { get; private set; }
            public S3RequestStyle Style { get; private set; }
            public string Bucket { get; private set; }
            public string Key { get; private set; }
            public string Hostname { get; private set; }
            public string BaseDomain { get; private set; }

            public HostServer()
            {
                Server = new S3TestServer(configure: settings =>
                {
                    settings.PreRequestHandler = async (ctx) =>
                    {
                        Type = ctx.Request.RequestType;
                        Style = ctx.Request.RequestStyle;
                        Bucket = ctx.Request.Bucket;
                        Key = ctx.Request.Key;
                        Hostname = ctx.Request.Hostname;
                        BaseDomain = ctx.Request.BaseDomain;
                        ctx.Response.StatusCode = 200;
                        await ctx.Response.Send().ConfigureAwait(false);
                        return true;
                    };
                });

                Server.Server.Service.FindMatchingBaseDomain = (hostname) =>
                {
                    foreach (string domain in _BaseDomains)
                    {
                        if (hostname.Equals(domain, StringComparison.OrdinalIgnoreCase)
                            || hostname.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase))
                        {
                            return domain;
                        }
                    }

                    return null;
                };
            }

            public async Task SendAsync(string method, string host, string pathAndQuery, CancellationToken token)
            {
                using (HttpRequestMessage request = new HttpRequestMessage(new HttpMethod(method), Server.BaseUrl + pathAndQuery))
                {
                    request.Headers.Host = host;
                    using (HttpResponseMessage response = await Server.HttpClient.SendAsync(request, token).ConfigureAwait(false))
                    {
                        AssertHelper.AreEqual(200, (int)response.StatusCode, "status");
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
