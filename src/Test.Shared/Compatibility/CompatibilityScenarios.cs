namespace Test.Shared.Compatibility
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net.Http;
    using System.Security.Cryptography;
    using System.Text;
    using System.Text.RegularExpressions;
    using System.Threading;
    using System.Threading.Tasks;

    /// <summary>
    /// Wire-level S3 compatibility scenarios.  Every expectation was recorded from Amazon S3, so the same scenarios can run
    /// against Amazon S3 (Test.Compatibility --target s3) to confirm the expectations, and against S3Server with the
    /// reference backend (the Compatibility suite) to confirm S3Server matches.
    /// Scenarios only create, modify, and delete objects under the target's prefix in the target's bucket; bucket settings
    /// of that bucket are never changed.  The scenarios that send bucket-level writes (see BucketConfiguration) run only in
    /// a scratch bucket the run creates and deletes, and against Amazon S3 only when CompatTarget.AllowBucketConfigWrites
    /// is set; otherwise they are recorded as skipped.
    /// </summary>
    public static class CompatibilityScenarios
    {
        #region Private-Members

        private const string _S3Namespace = "http://s3.amazonaws.com/doc/2006-03-01/";
        private const string _Ten = "0123456789";

        // Default messages as Amazon S3 sends them (us-west-1, 2026-12-13).
        private const string _MsgInvalidRange = "The requested range is not satisfiable";
        private const string _MsgPreconditionFailed = "At least one of the pre-conditions you specified did not hold";
        private const string _MsgNoSuchKey = "The specified key does not exist.";
        private const string _MsgNoSuchUpload = "The specified upload does not exist. The upload ID may be invalid, or the upload may have been aborted or completed.";
        private const string _MsgMalformedXml = "The XML you provided was not well-formed or did not validate against our published schema";
        private const string _MsgMethodNotAllowed = "The specified method is not allowed against this resource.";
        private const string _MsgNotImplemented = "A header you provided implies functionality that is not implemented";
        private const string _MsgEntityTooSmall = "Your proposed upload is smaller than the minimum allowed size";
        private const string _MsgMismatch = "The provided 'x-amz-content-sha256' header does not match what was computed.";
        private const string _MsgInvalidPayloadHash = "x-amz-content-sha256 must be UNSIGNED-PAYLOAD, STREAMING-UNSIGNED-PAYLOAD-TRAILER, STREAMING-AWS4-HMAC-SHA256-PAYLOAD, STREAMING-AWS4-HMAC-SHA256-PAYLOAD-TRAILER, STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD, STREAMING-AWS4-ECDSA-P256-SHA256-PAYLOAD-TRAILER or a valid sha256 value.";
        private static readonly Regex _S3Timestamp = new Regex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$", RegexOptions.Compiled);

        private static readonly string[] _ListKeys = new[] { "list/a.txt", "list/b.txt", "list/sub/c.txt", "list/sub/d.txt", "list/z.txt" };

        // Key names under enc/ and the form Amazon S3 returns for each with encoding-type=url.
        private static readonly Dictionary<string, string> _EncodedKeys = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "enc/a b+c&d=e?f#g%h~é.txt", "enc/a+b%2Bc%26d%3De%3Ff%23g%25h%7E%C3%A9.txt" },
            { "enc/semi;colon,comma:@$!*'()[].txt", "enc/semi%3Bcolon%2Ccomma%3A%40%24%21*%27%28%29%5B%5D.txt" },
            { "enc/tab\tkey.txt", "enc/tab%09key.txt" },
            { "enc/sp ace/x.txt", "enc/sp+ace/x.txt" }
        };

        #endregion

        #region Public-Methods

        /// <summary>
        /// Create fixtures, run every scenario, and remove everything under the target's prefix.
        /// </summary>
        /// <param name="runner">Test runner.</param>
        /// <param name="target">Target.  Cannot be null.</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task RunAllAsync(TestRunner runner, CompatTarget target, CancellationToken token = default)
        {
            if (runner == null) throw new ArgumentNullException(nameof(runner));
            if (target == null) throw new ArgumentNullException(nameof(target));

            if (!runner.DiscoveryOnly) await CreateFixtures(target, token).ConfigureAwait(false);

            try
            {
                await Ranges(runner, target, token).ConfigureAwait(false);
                await Parameters(runner, target, token).ConfigureAwait(false);
                await Listings(runner, target, token).ConfigureAwait(false);
                await Encoding(runner, target, token).ConfigureAwait(false);
                await Conditionals(runner, target, token).ConfigureAwait(false);
                await Headers(runner, target, token).ConfigureAwait(false);
                await Copies(runner, target, token).ConfigureAwait(false);
                await Multipart(runner, target, token).ConfigureAwait(false);
                await Deletes(runner, target, token).ConfigureAwait(false);
                await AclsTagsAndErrors(runner, target, token).ConfigureAwait(false);
                await BucketConfiguration(runner, target, token).ConfigureAwait(false);
                await PartReads(runner, target, token).ConfigureAwait(false);
                await SubresourceRouting(runner, target, token).ConfigureAwait(false);
                await BucketListing(runner, target, token).ConfigureAwait(false);
                await ChunkedBodies(runner, target, token).ConfigureAwait(false);
                await PostUploads(runner, target, token).ConfigureAwait(false);
                await Authentication(runner, target, token).ConfigureAwait(false);
                await PayloadHashesAndMessages(runner, target, token).ConfigureAwait(false);
            }
            finally
            {
                if (!runner.DiscoveryOnly) await target.CleanupAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }

        #endregion

        #region Scenario-Groups

        /// <summary>
        /// Run the scenario groups that send bucket-level writes (PUT or DELETE on the bucket: CreateBucket, DeleteBucket,
        /// ?versioning, ?acl, ?ownershipControls, ?lifecycle, ?cors, ?policy, ?tagging, ?encryption, and so on).  They never
        /// run against the target's own bucket: each run creates a bucket with a unique name, runs the groups there, and
        /// deletes it, also when a scenario fails.  Against Amazon S3 they run only when AllowBucketConfigWrites is set, and
        /// they are recorded as skipped otherwise or when the bucket cannot be created.  Add every new scenario that
        /// writes bucket configuration to a group called here; CompatTarget refuses such a request to any other bucket.
        /// </summary>
        private static async Task BucketConfiguration(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            async Task Groups(CompatTarget target)
            {
                await Versioning(runner, target, token).ConfigureAwait(false);
            }

            if (runner.DiscoveryOnly)
            {
                await Groups(t).ConfigureAwait(false);
                return;
            }

            if (t.IsAmazon && !t.AllowBucketConfigWrites)
            {
                await SkipGroups(runner, "writes bucket configuration; pass --allow-bucket-config-writes to run it in a scratch bucket this run creates and deletes", () => Groups(t)).ConfigureAwait(false);
                return;
            }

            CompatTarget scratch;
            string error;
            using (CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                cts.CancelAfter(TimeSpan.FromSeconds(60));
                (scratch, error) = await t.CreateScratchBucketAsync(cts.Token).ConfigureAwait(false);
            }

            if (scratch == null)
            {
                await SkipGroups(runner, "writes bucket configuration, and a scratch bucket could not be created (" + error + ")", () => Groups(t)).ConfigureAwait(false);
                return;
            }

            try
            {
                await Groups(scratch).ConfigureAwait(false);
            }
            finally
            {
                using (CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(120)))
                {
                    string deleteError = await scratch.DeleteScratchBucketAsync(cts.Token).ConfigureAwait(false);
                    if (deleteError != null)
                        runner.RecordFailure("Scratch bucket " + scratch.Bucket + " for bucket-configuration scenarios is deleted", deleteError + "; delete the bucket by hand");
                }

                scratch.Dispose();
            }
        }

        private static async Task SkipGroups(TestRunner runner, string reason, Func<Task> groups)
        {
            string previous = runner.SkipReason;
            runner.SkipReason = reason;
            try
            {
                await groups().ConfigureAwait(false);
            }
            finally
            {
                runner.SkipReason = previous;
            }
        }

        private static async Task Ranges(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            // Range, expected status, expected Content-Range (null when absent), expected body.
            string[][] cases = new[]
            {
                new[] { "bytes=-3", "206", "bytes 7-9/10", "789" },
                new[] { "bytes=2-4", "206", "bytes 2-4/10", "234" },
                new[] { "bytes=9-", "206", "bytes 9-9/10", "9" },
                new[] { "bytes=-50", "206", "bytes 0-9/10", _Ten },
                new[] { "bytes=0-100", "206", "bytes 0-9/10", _Ten },
                new[] { "bytes=5-2", "200", null, _Ten },
                new[] { "bytes=abc", "200", null, _Ten },
                new[] { "bytes=0-1,4-5", "200", null, _Ten },
                new[] { "items=0-1", "200", null, _Ten },
                new[] { "bytes=-", "200", null, _Ten }
            };

            foreach (string[] c in cases)
            {
                string[] captured = c;
                await runner.RunTestAsync("GET Range " + captured[0] + " returns " + captured[1], async (ct) =>
                {
                    CompatResponse r = await Get(t, t.Key("ten.txt"), ct, "Range", captured[0]).ConfigureAwait(false);
                    AssertHelper.StatusCodeEquals(Int32.Parse(captured[1]), r.StatusCode, "status");
                    AssertHelper.AreEqual(captured[2], r.Header("Content-Range"), "Content-Range");
                    AssertHelper.AreEqual(captured[3], r.Text, "body");
                    AssertHelper.AreEqual(captured[3].Length.ToString(), r.Header("Content-Length"), "Content-Length");
                }, token).ConfigureAwait(false);
            }

            foreach (string range in new[] { "bytes=-0", "bytes=100-200", "bytes=10-" })
            {
                string captured = range;
                await runner.RunTestAsync("GET Range " + captured + " returns 416 InvalidRange with details", async (ct) =>
                {
                    CompatResponse r = await Get(t, t.Key("ten.txt"), ct, "Range", captured).ConfigureAwait(false);
                    ExpectError(r, 416, "InvalidRange");
                    AssertHelper.AreEqual(_MsgInvalidRange, r.Element("Message"), "message");
                    AssertHelper.AreEqual(captured, r.Element("RangeRequested"), "RangeRequested");
                    AssertHelper.AreEqual("10", r.Element("ActualObjectSize"), "ActualObjectSize");
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("GET suffix Range on an empty object returns 200 with an empty body", async (ct) =>
            {
                CompatResponse r = await Get(t, t.Key("empty.txt"), ct, "Range", "bytes=-3").ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "status");
                AssertHelper.IsNull(r.Header("Content-Range"), "Content-Range");
                AssertHelper.AreEqual(0, r.Body.Length, "body length");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("GET Range bytes=0-0 on an empty object returns 416", async (ct) =>
            {
                CompatResponse r = await Get(t, t.Key("empty.txt"), ct, "Range", "bytes=0-0").ConfigureAwait(false);
                ExpectError(r, 416, "InvalidRange");
                AssertHelper.AreEqual(_MsgInvalidRange, r.Element("Message"), "message");
                AssertHelper.AreEqual("0", r.Element("ActualObjectSize"), "ActualObjectSize");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("HEAD Range returns 206 with Content-Range and range length", async (ct) =>
            {
                CompatResponse r = await Send(t, HttpMethod.Head, t.Key("ten.txt"), ct, "Range", "bytes=2-4").ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(206, r.StatusCode, "status");
                AssertHelper.AreEqual("bytes 2-4/10", r.Header("Content-Range"), "Content-Range");
                AssertHelper.AreEqual("3", r.Header("Content-Length"), "Content-Length");

                r = await Send(t, HttpMethod.Head, t.Key("ten.txt"), ct, "Range", "bytes=-3").ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(206, r.StatusCode, "suffix status");
                AssertHelper.AreEqual("bytes 7-9/10", r.Header("Content-Range"), "suffix Content-Range");
                AssertHelper.AreEqual("3", r.Header("Content-Length"), "suffix Content-Length");

                r = await Send(t, HttpMethod.Head, t.Key("ten.txt"), ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "no range status");
                AssertHelper.AreEqual("10", r.Header("Content-Length"), "no range Content-Length");
                AssertHelper.IsNull(r.Header("Content-Range"), "no range Content-Range");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("HEAD unsatisfiable Range returns 416 with no body", async (ct) =>
            {
                CompatResponse r = await Send(t, HttpMethod.Head, t.Key("ten.txt"), ct, "Range", "bytes=50-60").ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(416, r.StatusCode, "status");
                AssertHelper.AreEqual(0, r.Body.Length, "body length");
            }, token).ConfigureAwait(false);
        }

        private static async Task Parameters(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            foreach (string q in new[] { "max-keys=abc", "max-keys=-1", "max-parts=abc", "part-number-marker=x" })
            {
                string captured = q;
                await runner.RunTestAsync("GET object ignores listing parameter " + captured, async (ct) =>
                {
                    string[] pair = captured.Split('=');
                    CompatResponse r = await t.SendAsync(HttpMethod.Get, t.Key("ten.txt"), CompatTarget.Query(pair[0], pair[1]), token: ct).ConfigureAwait(false);
                    AssertHelper.StatusCodeEquals(200, r.StatusCode, "status");
                    AssertHelper.AreEqual(_Ten, r.Text, "body");
                }, token).ConfigureAwait(false);
            }

            foreach (string value in new[] { "x", "0", "10001", "-1" })
            {
                string captured = value;
                await runner.RunTestAsync("GET object partNumber=" + captured + " returns InvalidArgument", async (ct) =>
                {
                    CompatResponse r = await t.SendAsync(HttpMethod.Get, t.Key("ten.txt"), CompatTarget.Query("partNumber", captured), token: ct).ConfigureAwait(false);
                    ExpectError(r, 400, "InvalidArgument", "partNumber", captured);
                    AssertHelper.AreEqual("Part number must be an integer between 1 and 10000, inclusive", r.Element("Message"), "message");
                }, token).ConfigureAwait(false);
            }

            // Query pairs, expected status, expected ArgumentName, expected ArgumentValue.
            string[][] listCases = new[]
            {
                new[] { "max-keys", "-1", "400", "maxKeys", "-1" },
                new[] { "max-keys", "abc", "400", "max-keys", "abc" },
                new[] { "max-keys", "99999999999", "400", "max-keys", "99999999999" },
                new[] { "max-keys", "", "200", null, null },
                new[] { "encoding-type", "xyz", "400", "encoding-type", "xyz" }
            };

            foreach (string[] c in listCases)
            {
                string[] captured = c;
                await runner.RunTestAsync("ListObjects " + captured[0] + "=" + captured[1] + " returns " + captured[2], async (ct) =>
                {
                    CompatResponse r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("prefix", t.Prefix, captured[0], captured[1]), token: ct).ConfigureAwait(false);
                    if (captured[2] == "200") AssertHelper.StatusCodeEquals(200, r.StatusCode, "status");
                    else ExpectError(r, 400, "InvalidArgument", captured[3], captured[4]);
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("ListObjectsV2, ListObjectVersions, and ListMultipartUploads validate their numeric parameters", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("list-type", "2", "prefix", t.Prefix, "max-keys", "abc"), token: ct).ConfigureAwait(false);
                ExpectError(r, 400, "InvalidArgument", "max-keys", "abc");

                r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("versions", null, "prefix", t.Prefix, "max-keys", "abc"), token: ct).ConfigureAwait(false);
                ExpectError(r, 400, "InvalidArgument", "max-keys", "abc");

                r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("uploads", null, "prefix", t.Prefix, "max-uploads", "abc"), token: ct).ConfigureAwait(false);
                ExpectError(r, 400, "InvalidArgument", "max-uploads", "abc");

                r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("versions", null, "prefix", t.Prefix, "max-keys", "-1"), token: ct).ConfigureAwait(false);
                ExpectError(r, 400, "InvalidArgument", "max-keys");
                AssertHelper.AreEqual("max-keys cannot be negative", r.Element("Message"), "versions message");
                AssertHelper.IsNull(r.Element("ArgumentValue"), "versions ArgumentValue");

                r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("uploads", null, "prefix", t.Prefix, "max-uploads", "-1"), token: ct).ConfigureAwait(false);
                ExpectError(r, 400, "InvalidArgument", "max-uploads", "-1");
                AssertHelper.AreEqual("Argument max-uploads must be an integer between 0 and 2147483647", r.Element("Message"), "max-uploads message");

                r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("uploads", null, "prefix", t.Prefix, "max-uploads", "0"), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "max-uploads=0 accepted");
            }, token).ConfigureAwait(false);
        }

        private static async Task Listings(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            await runner.RunTestAsync("ListObjects v1 shape: empty Marker, no KeyCount, Owner, millisecond timestamps", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("prefix", t.Key("list/"), "max-keys", "1"), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "status");
                AssertHelper.AreEqual(_S3Namespace, r.Xml.Root.Name.NamespaceName, "namespace");
                AssertHelper.IsTrue(r.HasRootChild("Marker"), "Marker present");
                AssertHelper.AreEqual("", r.Element("Marker"), "Marker empty");
                AssertHelper.IsFalse(r.HasRootChild("KeyCount"), "no KeyCount");
                AssertHelper.IsFalse(r.HasRootChild("NextMarker"), "no NextMarker without delimiter");
                AssertHelper.AreEqual("true", r.Element("IsTruncated"), "IsTruncated");
                AssertHelper.AreEqual(1, r.Elements("Owner", "Contents").Count, "Owner in Contents");
                AssertHelper.IsTrue(_S3Timestamp.IsMatch(r.Element("LastModified")), "LastModified format " + r.Element("LastModified"));
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("ListObjectsV2 shape: KeyCount, no Marker, no Owner without fetch-owner", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("list-type", "2", "prefix", t.Key("list/"), "max-keys", "1"), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "status");
                AssertHelper.AreEqual("1", r.Element("KeyCount"), "KeyCount");
                AssertHelper.IsFalse(r.HasRootChild("Marker"), "no Marker");
                AssertHelper.IsTrue(r.HasRootChild("NextContinuationToken"), "NextContinuationToken");
                AssertHelper.AreEqual(0, r.Elements("Owner", "Contents").Count, "no Owner");

                r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("list-type", "2", "prefix", t.Key("list/"), "max-keys", "1", "fetch-owner", "true"), token: ct).ConfigureAwait(false);
                AssertHelper.AreEqual(1, r.Elements("Owner", "Contents").Count, "Owner with fetch-owner");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("ListObjectsV2 start-after is echoed and honored", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("list-type", "2", "prefix", t.Key("list/"), "start-after", t.Key("list/a.txt")), token: ct).ConfigureAwait(false);
                AssertHelper.AreEqual(t.Key("list/a.txt"), r.Element("StartAfter"), "StartAfter");
                AssertHelper.AreEqual(t.Key("list/b.txt"), r.Elements("Key", "Contents").First(), "first key");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("ListObjects v1 with delimiter pages with NextMarker across a common prefix", async (ct) =>
            {
                CompatResponse first = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("prefix", t.Key("list/"), "delimiter", "/", "max-keys", "2"), token: ct).ConfigureAwait(false);
                AssertHelper.AreEqual(Join(t.Key("list/a.txt"), t.Key("list/b.txt")), Join(first.Elements("Key", "Contents").ToArray()), "first page keys");
                AssertHelper.AreEqual("true", first.Element("IsTruncated"), "first page truncated");
                AssertHelper.AreEqual(t.Key("list/b.txt"), first.Element("NextMarker"), "NextMarker");

                CompatResponse second = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("prefix", t.Key("list/"), "delimiter", "/", "max-keys", "2", "marker", first.Element("NextMarker")), token: ct).ConfigureAwait(false);
                AssertHelper.AreEqual(t.Key("list/b.txt"), second.Element("Marker"), "Marker echo");
                AssertHelper.AreEqual(t.Key("list/sub/"), Join(second.Elements("Prefix", "CommonPrefixes").ToArray()), "common prefixes");
                AssertHelper.AreEqual(t.Key("list/z.txt"), Join(second.Elements("Key", "Contents").ToArray()), "second page keys");
                AssertHelper.AreEqual("false", second.Element("IsTruncated"), "second page complete");
                AssertHelper.IsFalse(second.HasRootChild("NextMarker"), "no NextMarker on last page");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("ListObjectsV2 continuation tokens walk every key in order", async (ct) =>
            {
                List<string> keys = new List<string>();
                string continuation = null;
                for (int page = 0; page < 10; page++)
                {
                    List<KeyValuePair<string, string>> q = CompatTarget.Query("list-type", "2", "prefix", t.Key("list/"), "max-keys", "2");
                    if (continuation != null) q.Add(new KeyValuePair<string, string>("continuation-token", continuation));
                    CompatResponse r = await t.SendAsync(HttpMethod.Get, null, q, token: ct).ConfigureAwait(false);
                    AssertHelper.StatusCodeEquals(200, r.StatusCode, "page status");
                    if (continuation != null) AssertHelper.AreEqual(continuation, r.Element("ContinuationToken"), "ContinuationToken echo");
                    keys.AddRange(r.Elements("Key", "Contents"));
                    continuation = r.Element("IsTruncated") == "true" ? r.Element("NextContinuationToken") : null;
                    if (continuation == null) break;
                }

                AssertHelper.AreEqual(Join(_ListKeys.Select(k => t.Key(k)).ToArray()), Join(keys.ToArray()), "all keys");
            }, token).ConfigureAwait(false);
        }

        private static async Task Encoding(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            await runner.RunTestAsync("encoding-type=url encodes keys the way Amazon S3 does", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("prefix", t.Key("enc/"), "encoding-type", "url"), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "status");
                AssertHelper.AreEqual("url", r.Element("EncodingType"), "EncodingType");
                string expected = Join(_EncodedKeys.Values.Select(v => t.Prefix + v).OrderBy(v => v, StringComparer.Ordinal).ToArray());
                AssertHelper.AreEqual(expected, Join(r.Elements("Key", "Contents").OrderBy(v => v, StringComparer.Ordinal).ToArray()), "encoded keys");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("encoding-type=url encodes Delimiter, CommonPrefixes, and NextMarker", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("prefix", t.Key("enc/"), "delimiter", " ", "encoding-type", "url"), token: ct).ConfigureAwait(false);
                AssertHelper.AreEqual("+", r.Element("Delimiter"), "Delimiter");
                AssertHelper.IsTrue(r.Elements("Prefix", "CommonPrefixes").Contains(t.Key("enc/a+")), "encoded common prefix");

                r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("prefix", t.Key("enc/"), "delimiter", "/", "max-keys", "1", "encoding-type", "url"), token: ct).ConfigureAwait(false);
                AssertHelper.AreEqual(t.Prefix + _EncodedKeys["enc/a b+c&d=e?f#g%h~é.txt"], r.Element("NextMarker"), "encoded NextMarker");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("ListObjectsV2 encoding-type=url encodes StartAfter", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("list-type", "2", "prefix", t.Key("enc/"), "start-after", t.Key("enc/a b"), "encoding-type", "url"), token: ct).ConfigureAwait(false);
                AssertHelper.AreEqual(t.Key("enc/a+b"), r.Element("StartAfter"), "StartAfter");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Listing without encoding-type returns raw keys", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("prefix", t.Key("enc/")), token: ct).ConfigureAwait(false);
                AssertHelper.IsFalse(r.HasRootChild("EncodingType"), "no EncodingType");
                string expected = Join(_EncodedKeys.Keys.Select(k => t.Key(k)).OrderBy(v => v, StringComparer.Ordinal).ToArray());
                AssertHelper.AreEqual(expected, Join(r.Elements("Key", "Contents").OrderBy(v => v, StringComparer.Ordinal).ToArray()), "raw keys");
            }, token).ConfigureAwait(false);
        }

        private static async Task Conditionals(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            await runner.RunTestAsync("If-None-Match with the current ETag returns 304 without a body", async (ct) =>
            {
                string etag = (await Send(t, HttpMethod.Head, t.Key("ten.txt"), ct).ConfigureAwait(false)).Header("ETag");
                CompatResponse r = await Get(t, t.Key("ten.txt"), ct, "If-None-Match", etag).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(304, r.StatusCode, "GET status");
                AssertHelper.AreEqual(0, r.Body.Length, "body length");
                AssertHelper.AreEqual(etag, r.Header("ETag"), "ETag");
                AssertHelper.IsNotNull(r.Header("Last-Modified"), "Last-Modified");
                AssertHelper.IsNull(r.Header("Content-Type"), "no Content-Type");

                r = await Send(t, HttpMethod.Head, t.Key("ten.txt"), ct, "If-None-Match", etag).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(304, r.StatusCode, "HEAD status");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Failed If-Match returns 412 PreconditionFailed naming the condition", async (ct) =>
            {
                CompatResponse r = await Get(t, t.Key("ten.txt"), ct, "If-Match", "\"nope\"").ConfigureAwait(false);
                ExpectError(r, 412, "PreconditionFailed");
                AssertHelper.AreEqual(_MsgPreconditionFailed, r.Element("Message"), "message");
                AssertHelper.AreEqual("If-Match", r.Element("Condition"), "Condition");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Matching If-Match overrides a failed If-Unmodified-Since", async (ct) =>
            {
                string etag = (await Send(t, HttpMethod.Head, t.Key("ten.txt"), ct).ConfigureAwait(false)).Header("ETag");
                CompatResponse r = await Get(t, t.Key("ten.txt"), ct, "If-Match", etag, "If-Unmodified-Since", "Sun, 06 Nov 1994 08:49:37 GMT").ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "status");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Non-matching If-None-Match overrides If-Modified-Since", async (ct) =>
            {
                CompatResponse r = await Get(t, t.Key("ten.txt"), ct, "If-None-Match", "\"nope\"", "If-Modified-Since", "Sun, 06 Nov 2094 08:49:37 GMT").ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "status");
            }, token).ConfigureAwait(false);
        }

        private static async Task Headers(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            await runner.RunTestAsync("GET response carries S3 headers and no request-only or CORS headers", async (ct) =>
            {
                CompatResponse r = await Get(t, t.Key("ten.txt"), ct, "Origin", "http://example.com").ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "status");
                AssertHelper.IsNotNull(r.Header("x-amz-request-id"), "x-amz-request-id");
                AssertHelper.IsNotNull(r.Header("ETag"), "ETag");
                AssertHelper.IsNotNull(r.Header("Last-Modified"), "Last-Modified");
                AssertHelper.AreEqual("bytes", r.Header("Accept-Ranges"), "Accept-Ranges");
                AssertHelper.AreEqual("10", r.Header("Content-Length"), "Content-Length");

                foreach (string absent in new[] { "Host", "Accept", "Accept-Language", "Accept-Charset", "Cache-Control", "Access-Control-Allow-Origin", "Access-Control-Allow-Methods" })
                    AssertHelper.IsNull(r.Header(absent), "absent " + absent);
            }, token).ConfigureAwait(false);
        }

        private static async Task Copies(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            await runner.RunTestAsync("CopyObject returns a namespaced CopyObjectResult and copies the data", async (ct) =>
            {
                string etag = (await Send(t, HttpMethod.Head, t.Key("ten.txt"), ct).ConfigureAwait(false)).Header("ETag");
                CompatResponse r = await Send(t, HttpMethod.Put, t.Key("copy1.txt"), ct, "x-amz-copy-source", "/" + t.Bucket + "/" + SigV4Signer.UriEncode(t.Key("ten.txt"), true)).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "status");
                AssertHelper.AreEqual("CopyObjectResult", r.Xml.Root.Name.LocalName, "root");
                AssertHelper.AreEqual(_S3Namespace, r.Xml.Root.Name.NamespaceName, "namespace");
                AssertHelper.AreEqual(etag, r.Element("ETag"), "ETag");
                AssertHelper.IsTrue(_S3Timestamp.IsMatch(r.Element("LastModified")), "LastModified format " + r.Element("LastModified"));
                AssertHelper.AreEqual(_Ten, (await Get(t, t.Key("copy1.txt"), ct).ConfigureAwait(false)).Text, "copied data");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("CopyObject accepts a percent-encoded separator slash", async (ct) =>
            {
                CompatResponse r = await Send(t, HttpMethod.Put, t.Key("copy2.txt"), ct, "x-amz-copy-source", t.Bucket + "%2F" + SigV4Signer.UriEncode(t.Key("ten.txt"), true)).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "status");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("CopyObject rejects malformed sources with InvalidArgument", async (ct) =>
            {
                CompatResponse r = await Send(t, HttpMethod.Put, t.Key("copy3.txt"), ct, "x-amz-copy-source", "no-slash").ConfigureAwait(false);
                ExpectError(r, 400, "InvalidArgument", "x-amz-copy-source");

                r = await Send(t, HttpMethod.Put, t.Key("copy3.txt"), ct, "x-amz-copy-source", t.Bucket + "/" + SigV4Signer.UriEncode(t.Key("ten.txt"), true) + "?versionId=").ConfigureAwait(false);
                ExpectError(r, 400, "InvalidArgument", "x-amz-copy-source");
                AssertHelper.AreEqual("Version id cannot be the empty string", r.Element("Message"), "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("CopyObject from a missing source returns NoSuchKey", async (ct) =>
            {
                CompatResponse r = await Send(t, HttpMethod.Put, t.Key("copy4.txt"), ct, "x-amz-copy-source", t.Bucket + "/" + SigV4Signer.UriEncode(t.Key("missing.txt"), true)).ConfigureAwait(false);
                ExpectError(r, 404, "NoSuchKey");
                AssertHelper.AreEqual(_MsgNoSuchKey, r.Element("Message"), "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("CopyObject with a failed x-amz-copy-source-if-match returns 412", async (ct) =>
            {
                CompatResponse r = await Send(t, HttpMethod.Put, t.Key("copy5.txt"), ct,
                    "x-amz-copy-source", t.Bucket + "/" + SigV4Signer.UriEncode(t.Key("ten.txt"), true),
                    "x-amz-copy-source-if-match", "\"nope\"").ConfigureAwait(false);
                ExpectError(r, 412, "PreconditionFailed");
            }, token).ConfigureAwait(false);
        }

        private static async Task Multipart(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            await runner.RunTestAsync("Multipart upload parts, part copy, listing, and abort", async (ct) =>
            {
                string key = t.Key("mp-abort.bin");
                string uploadId = await CreateUpload(t, key, ct).ConfigureAwait(false);

                CompatResponse r = await t.SendAsync(HttpMethod.Put, key, CompatTarget.Query("partNumber", "1", "uploadId", uploadId), body: System.Text.Encoding.ASCII.GetBytes("AAAAAAAAAA"), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "UploadPart status");
                AssertHelper.IsNotNull(r.Header("ETag"), "UploadPart ETag");

                r = await t.SendAsync(HttpMethod.Put, key, CompatTarget.Query("partNumber", "2", "uploadId", uploadId),
                    Headers("x-amz-copy-source", t.Bucket + "/" + SigV4Signer.UriEncode(t.Key("ten.txt"), true), "x-amz-copy-source-range", "bytes=0-4"), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "UploadPartCopy status");
                AssertHelper.AreEqual("CopyPartResult", r.Xml.Root.Name.LocalName, "CopyPartResult root");
                AssertHelper.IsNotNull(r.Element("ETag"), "CopyPartResult ETag");

                r = await t.SendAsync(HttpMethod.Get, key, CompatTarget.Query("uploadId", uploadId), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "ListParts status");
                AssertHelper.AreEqual("0", r.Element("PartNumberMarker"), "PartNumberMarker default");
                AssertHelper.AreEqual("1,2", String.Join(",", r.Elements("PartNumber", "Part")), "part numbers");

                r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("uploads", null, "prefix", t.Key("mp-abort")), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "ListMultipartUploads status");
                AssertHelper.IsTrue(r.Elements("UploadId", "Upload").Contains(uploadId), "upload listed");

                r = await t.SendAsync(HttpMethod.Delete, key, CompatTarget.Query("uploadId", uploadId), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(204, r.StatusCode, "Abort status");

                r = await t.SendAsync(HttpMethod.Get, key, CompatTarget.Query("uploadId", uploadId), token: ct).ConfigureAwait(false);
                ExpectError(r, 404, "NoSuchUpload");
                AssertHelper.AreEqual(_MsgNoSuchUpload, r.Element("Message"), "message");
                AssertHelper.AreEqual(uploadId, r.Element("UploadId"), "UploadId detail");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Multipart parameter validation matches Amazon S3", async (ct) =>
            {
                string key = t.Key("mp-invalid.bin");
                string uploadId = await CreateUpload(t, key, ct).ConfigureAwait(false);

                try
                {
                    foreach (string partNumber in new[] { "0", "10001" })
                    {
                        CompatResponse bad = await t.SendAsync(HttpMethod.Put, key, CompatTarget.Query("partNumber", partNumber, "uploadId", uploadId), body: new byte[] { 1 }, token: ct).ConfigureAwait(false);
                        ExpectError(bad, 400, "InvalidArgument", "partNumber", partNumber);
                    }

                    CompatResponse r = await t.SendAsync(HttpMethod.Put, key, CompatTarget.Query("partNumber", "1", "uploadId", uploadId),
                        Headers("x-amz-copy-source", t.Bucket + "/" + SigV4Signer.UriEncode(t.Key("ten.txt"), true), "x-amz-copy-source-range", "bytes=5-"), token: ct).ConfigureAwait(false);
                    ExpectError(r, 400, "InvalidArgument", "x-amz-copy-source-range", "bytes=5-");

                    r = await t.SendAsync(HttpMethod.Get, key, CompatTarget.Query("uploadId", uploadId, "max-parts", "abc"), token: ct).ConfigureAwait(false);
                    ExpectError(r, 400, "InvalidArgument", "max-parts", "abc");

                    r = await t.SendAsync(HttpMethod.Get, key, CompatTarget.Query("uploadId", uploadId, "part-number-marker", "abc"), token: ct).ConfigureAwait(false);
                    ExpectError(r, 400, "InvalidArgument", "part-number-marker", "abc");

                    r = await t.SendAsync(HttpMethod.Get, key, CompatTarget.Query("uploadId", uploadId, "max-parts", "-5"), token: ct).ConfigureAwait(false);
                    ExpectError(r, 400, "InvalidArgument", "max-parts", "-5");
                    AssertHelper.AreEqual("Argument max-parts must be an integer between 0 and 2147483647", r.Element("Message"), "max-parts message");

                    r = await t.SendAsync(HttpMethod.Get, key, CompatTarget.Query("uploadId", uploadId, "part-number-marker", "-1"), token: ct).ConfigureAwait(false);
                    ExpectError(r, 400, "InvalidArgument", "part-number-marker", "-1");
                }
                finally
                {
                    await t.SendAsync(HttpMethod.Delete, key, CompatTarget.Query("uploadId", uploadId), token: CancellationToken.None).ConfigureAwait(false);
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Multipart upload completes with a single part", async (ct) =>
            {
                string key = t.Key("mp-complete.bin");
                string uploadId = await CreateUpload(t, key, ct).ConfigureAwait(false);
                CompatResponse part = await t.SendAsync(HttpMethod.Put, key, CompatTarget.Query("partNumber", "1", "uploadId", uploadId), body: System.Text.Encoding.ASCII.GetBytes("multipart-data"), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, part.StatusCode, "UploadPart status");

                string complete = "<CompleteMultipartUpload><Part><PartNumber>1</PartNumber><ETag>" + part.Header("ETag") + "</ETag></Part></CompleteMultipartUpload>";
                CompatResponse r = await t.SendAsync(HttpMethod.Post, key, CompatTarget.Query("uploadId", uploadId), Headers("Content-Type", "application/xml"), System.Text.Encoding.UTF8.GetBytes(complete), ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "Complete status");
                AssertHelper.AreEqual("CompleteMultipartUploadResult", r.Xml.Root.Name.LocalName, "Complete root");
                AssertHelper.AreEqual("multipart-data", (await Get(t, key, ct).ConfigureAwait(false)).Text, "assembled data");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("CreateMultipartUpload with CRC64NVME FULL_OBJECT reports the checksum in its headers, ListParts, and ListMultipartUploads", async (ct) =>
            {
                string key = t.Key("mp-crc64.bin");
                CompatResponse r = await t.SendAsync(HttpMethod.Post, key, CompatTarget.Query("uploads", null),
                    Headers("x-amz-checksum-algorithm", "CRC64NVME", "x-amz-checksum-type", "FULL_OBJECT"), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "CreateMultipartUpload status (" + r + ")");
                AssertHelper.AreEqual("CRC64NVME", r.Header("x-amz-checksum-algorithm"), "x-amz-checksum-algorithm");
                AssertHelper.AreEqual("FULL_OBJECT", r.Header("x-amz-checksum-type"), "x-amz-checksum-type");
                string uploadId = r.Element("UploadId");

                try
                {
                    r = await t.SendAsync(HttpMethod.Get, key, CompatTarget.Query("uploadId", uploadId), token: ct).ConfigureAwait(false);
                    AssertHelper.StatusCodeEquals(200, r.StatusCode, "ListParts status");
                    AssertHelper.AreEqual("CRC64NVME", r.Element("ChecksumAlgorithm"), "ListParts ChecksumAlgorithm");
                    AssertHelper.AreEqual("FULL_OBJECT", r.Element("ChecksumType"), "ListParts ChecksumType");

                    r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("uploads", null, "prefix", key), token: ct).ConfigureAwait(false);
                    AssertHelper.StatusCodeEquals(200, r.StatusCode, "ListMultipartUploads status");
                    AssertHelper.AreEqual("CRC64NVME", String.Join(",", r.Elements("ChecksumAlgorithm", "Upload")), "Upload ChecksumAlgorithm");
                    AssertHelper.AreEqual("FULL_OBJECT", String.Join(",", r.Elements("ChecksumType", "Upload")), "Upload ChecksumType");
                }
                finally
                {
                    await t.SendAsync(HttpMethod.Delete, key, CompatTarget.Query("uploadId", uploadId), token: CancellationToken.None).ConfigureAwait(false);
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("ListParts for an unknown upload returns NoSuchUpload with the UploadId", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, t.Key("ten.txt"), CompatTarget.Query("uploadId", "bogus"), token: ct).ConfigureAwait(false);
                ExpectError(r, 404, "NoSuchUpload");
                AssertHelper.AreEqual(_MsgNoSuchUpload, r.Element("Message"), "message");
                AssertHelper.AreEqual("bogus", r.Element("UploadId"), "UploadId detail");
            }, token).ConfigureAwait(false);
        }

        private static async Task Deletes(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            await runner.RunTestAsync("DeleteObjects reports each key with only a Key element", async (ct) =>
            {
                await Put(t, t.Key("del1.txt"), "x", ct).ConfigureAwait(false);
                CompatResponse r = await DeleteObjects(t, false, ct, t.Key("del1.txt"), t.Key("never-existed.txt")).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "status");
                AssertHelper.AreEqual(_S3Namespace, r.Xml.Root.Name.NamespaceName, "namespace");
                AssertHelper.AreEqual(Join(t.Key("del1.txt"), t.Key("never-existed.txt")), Join(r.Elements("Key", "Deleted").OrderBy(k => k, StringComparer.Ordinal).ToArray()), "deleted keys (Amazon S3 does not order them)");
                AssertHelper.AreEqual(0, r.Elements("VersionId").Count + r.Elements("DeleteMarker").Count, "no version elements");
                AssertHelper.StatusCodeEquals(404, (await Send(t, HttpMethod.Head, t.Key("del1.txt"), ct).ConfigureAwait(false)).StatusCode, "object gone");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("DeleteObjects in quiet mode returns an empty DeleteResult", async (ct) =>
            {
                await Put(t, t.Key("del2.txt"), "x", ct).ConfigureAwait(false);
                CompatResponse r = await DeleteObjects(t, true, ct, t.Key("del2.txt")).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "status");
                AssertHelper.AreEqual("DeleteResult", r.Xml.Root.Name.LocalName, "root");
                AssertHelper.AreEqual(0, r.Elements("Deleted").Count, "no Deleted entries");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("DELETE object returns 204 whether or not the object exists", async (ct) =>
            {
                await Put(t, t.Key("del3.txt"), "x", ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(204, (await Send(t, HttpMethod.Delete, t.Key("del3.txt"), ct).ConfigureAwait(false)).StatusCode, "existing");
                AssertHelper.StatusCodeEquals(204, (await Send(t, HttpMethod.Delete, t.Key("del3.txt"), ct).ConfigureAwait(false)).StatusCode, "missing");
            }, token).ConfigureAwait(false);
        }

        private static async Task AclsTagsAndErrors(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            await runner.RunTestAsync("Canned object ACL with no body is accepted", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Put, t.Key("ten.txt"), CompatTarget.Query("acl", null), Headers("x-amz-acl", "private"), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "status");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Malformed ACL body returns MalformedACLError", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Put, t.Key("ten.txt"), CompatTarget.Query("acl", null), body: System.Text.Encoding.UTF8.GetBytes("<not-xml"), token: ct).ConfigureAwait(false);
                ExpectError(r, 400, "MalformedACLError");
                AssertHelper.AreEqual(_MsgMalformedXml, r.Element("Message"), "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("GetObjectAcl and GetObjectTagging return namespaced documents", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, t.Key("ten.txt"), CompatTarget.Query("acl", null), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "acl status");
                AssertHelper.AreEqual("AccessControlPolicy", r.Xml.Root.Name.LocalName, "acl root");
                AssertHelper.AreEqual(_S3Namespace, r.Xml.Root.Name.NamespaceName, "acl namespace");
                AssertHelper.AreEqual("FULL_CONTROL", r.Element("Permission"), "permission");
                System.Xml.Linq.XElement grantee = r.Xml.Descendants(System.Xml.Linq.XName.Get("Grantee", _S3Namespace)).First();
                AssertHelper.AreEqual("CanonicalUser", (string)grantee.Attribute(System.Xml.Linq.XName.Get("type", "http://www.w3.org/2001/XMLSchema-instance")), "Grantee xsi:type");
                AssertHelper.AreEqual("xsi", grantee.GetPrefixOfNamespace("http://www.w3.org/2001/XMLSchema-instance"), "xsi prefix");

                r = await t.SendAsync(HttpMethod.Get, t.Key("ten.txt"), CompatTarget.Query("tagging", null), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "tagging status");
                AssertHelper.AreEqual("Tagging", r.Xml.Root.Name.LocalName, "tagging root");
                AssertHelper.IsTrue(r.HasRootChild("TagSet"), "TagSet");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("NoSuchKey error names the key and carries request identifiers", async (ct) =>
            {
                CompatResponse r = await Get(t, t.Key("missing.txt"), ct).ConfigureAwait(false);
                ExpectError(r, 404, "NoSuchKey");
                AssertHelper.AreEqual(_MsgNoSuchKey, r.Element("Message"), "message");
                AssertHelper.AreEqual("", r.Xml.Root.Name.NamespaceName, "error namespace");
                AssertHelper.AreEqual(t.Key("missing.txt"), r.Element("Key"), "Key");
                AssertHelper.IsNotNull(r.Element("RequestId"), "RequestId");
                AssertHelper.IsNotNull(r.Element("HostId"), "HostId");
                AssertHelper.IsNotNull(r.Header("x-amz-request-id"), "x-amz-request-id");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("HEAD of a missing object returns 404 with no body", async (ct) =>
            {
                CompatResponse r = await Send(t, HttpMethod.Head, t.Key("missing.txt"), ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(404, r.StatusCode, "status");
                AssertHelper.AreEqual(0, r.Body.Length, "body length");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("InvalidArgument errors carry request identifiers", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("prefix", t.Prefix, "max-keys", "-1"), token: ct).ConfigureAwait(false);
                ExpectError(r, 400, "InvalidArgument");
                AssertHelper.IsNotNull(r.Element("RequestId"), "RequestId");
                AssertHelper.IsNotNull(r.Header("x-amz-request-id"), "x-amz-request-id");
            }, token).ConfigureAwait(false);
        }

        private static async Task Versioning(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            // Bucket-level writes: called only from BucketConfiguration, with a scratch bucket the run created.  Both
            // requests are refused, so even the scratch bucket's versioning state never changes.
            await runner.RunTestAsync("PutBucketVersioning with no Status is 400 IllegalVersioningConfigurationException", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Put, null, CompatTarget.Query("versioning", null), Headers("Content-Type", "application/xml"),
                    System.Text.Encoding.UTF8.GetBytes("<VersioningConfiguration xmlns=\"" + _S3Namespace + "\"></VersioningConfiguration>"), ct).ConfigureAwait(false);
                ExpectError(r, 400, "IllegalVersioningConfigurationException");
                AssertHelper.AreEqual("The Versioning element must be specified", r.Element("Message"), "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("PutBucketVersioning with Status Disabled is 400 MalformedXML", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Put, null, CompatTarget.Query("versioning", null), Headers("Content-Type", "application/xml"),
                    System.Text.Encoding.UTF8.GetBytes("<VersioningConfiguration xmlns=\"" + _S3Namespace + "\"><Status>Disabled</Status></VersioningConfiguration>"), ct).ConfigureAwait(false);
                ExpectError(r, 400, "MalformedXML");
                AssertHelper.AreEqual(_MsgMalformedXml, r.Element("Message"), "message");
            }, token).ConfigureAwait(false);
        }

        private static async Task PartReads(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            await runner.RunTestAsync("GET partNumber=1 of a single-part object returns 206 with the whole object and no parts count", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, t.Key("ten.txt"), CompatTarget.Query("partNumber", "1"), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(206, r.StatusCode, "status");
                AssertHelper.AreEqual("bytes 0-9/10", r.Header("Content-Range"), "Content-Range");
                AssertHelper.IsNull(r.Header("x-amz-mp-parts-count"), "parts count");
                AssertHelper.AreEqual(_Ten, r.Text, "body");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("GET partNumber past the last part returns 416 InvalidPartNumber with details", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, t.Key("ten.txt"), CompatTarget.Query("partNumber", "2"), token: ct).ConfigureAwait(false);
                ExpectError(r, 416, "InvalidPartNumber");
                AssertHelper.AreEqual("The requested partnumber is not satisfiable", r.Element("Message"), "message");
                AssertHelper.AreEqual("2", r.Element("PartNumberRequested"), "PartNumberRequested");
                AssertHelper.AreEqual("1", r.Element("ActualPartCount"), "ActualPartCount");

                r = await t.SendAsync(HttpMethod.Head, t.Key("ten.txt"), CompatTarget.Query("partNumber", "2"), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(416, r.StatusCode, "HEAD status");
                AssertHelper.AreEqual(0, r.Body.Length, "HEAD body length");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("GET partNumber=1 of an empty object returns 200 without Content-Range", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, t.Key("empty.txt"), CompatTarget.Query("partNumber", "1"), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "status");
                AssertHelper.IsNull(r.Header("Content-Range"), "Content-Range");
            }, token).ConfigureAwait(false);

            foreach (string[] c in new[] { new[] { "1", "bytes=0-1" }, new[] { "0", "bytes=0-1" }, new[] { "1", "garbage" } })
            {
                string[] captured = c;
                await runner.RunTestAsync("GET partNumber=" + captured[0] + " with Range " + captured[1] + " returns 400 InvalidRequest", async (ct) =>
                {
                    CompatResponse r = await t.SendAsync(HttpMethod.Get, t.Key("ten.txt"), CompatTarget.Query("partNumber", captured[0]), Headers("Range", captured[1]), token: ct).ConfigureAwait(false);
                    ExpectError(r, 400, "InvalidRequest");
                    AssertHelper.AreEqual("Cannot specify both Range header and partNumber query parameter", r.Element("Message"), "message");
                }, token).ConfigureAwait(false);
            }
        }

        private static async Task SubresourceRouting(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            await runner.RunTestAsync("GET bucket?delete returns 405 MethodNotAllowed for MULTI_OBJECT_DELETE", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("delete", null), token: ct).ConfigureAwait(false);
                ExpectError(r, 405, "MethodNotAllowed");
                AssertHelper.AreEqual(_MsgMethodNotAllowed, r.Element("Message"), "message");
                AssertHelper.AreEqual("The specified method is not allowed against this resource.", r.Element("Message"), "message");
                AssertHelper.AreEqual("GET", r.Element("Method"), "Method");
                AssertHelper.AreEqual("MULTI_OBJECT_DELETE", r.Element("ResourceType"), "ResourceType");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("GET object?restore returns 405 MethodNotAllowed for RESTORE", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, t.Key("ten.txt"), CompatTarget.Query("restore", null), token: ct).ConfigureAwait(false);
                ExpectError(r, 405, "MethodNotAllowed");
                AssertHelper.AreEqual(_MsgMethodNotAllowed, r.Element("Message"), "message");
                AssertHelper.AreEqual("RESTORE", r.Element("ResourceType"), "ResourceType");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("HEAD object?tagging returns 405", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Head, t.Key("ten.txt"), CompatTarget.Query("tagging", null), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(405, r.StatusCode, "status");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("GET bucket with an unknown parameter is ListObjects; GET object?versioning is GetBucketVersioning", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("foo", null, "prefix", t.Key("ten")), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "list status");
                AssertHelper.AreEqual("ListBucketResult", r.Xml.Root.Name.LocalName, "list root");

                r = await t.SendAsync(HttpMethod.Get, t.Key("ten.txt"), CompatTarget.Query("versioning", null), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "versioning status");
                AssertHelper.AreEqual("VersioningConfiguration", r.Xml.Root.Name.LocalName, "the bucket's versioning configuration, not the object");
            }, token).ConfigureAwait(false);
        }

        private static async Task BucketListing(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            foreach (string[] c in new[]
            {
                new[] { "0", "Argument max-buckets must be an integer between 1 and 10000" },
                new[] { "10001", "Argument max-buckets must be an integer between 1 and 10000" },
                new[] { "abc", "Provided max-buckets not an integer or within integer range" }
            })
            {
                string[] captured = c;
                await runner.RunTestAsync("ListBuckets max-buckets=" + captured[0] + " returns 400 InvalidArgument", async (ct) =>
                {
                    CompatResponse r = await t.SendServiceAsync(HttpMethod.Get, CompatTarget.Query("max-buckets", captured[0]), ct).ConfigureAwait(false);
                    ExpectError(r, 400, "InvalidArgument", "max-buckets", captured[0]);
                    AssertHelper.AreEqual(captured[1], r.Element("Message"), "message");
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("ListBuckets max-buckets=1 with a prefix returns one bucket with its region, then Prefix and any ContinuationToken", async (ct) =>
            {
                CompatResponse r = await t.SendServiceAsync(HttpMethod.Get, CompatTarget.Query("max-buckets", "1", "prefix", t.Bucket), ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "status");
                List<string> names = r.Elements("Name", "Bucket");
                AssertHelper.AreEqual(1, names.Count, "bucket count");
                AssertHelper.IsTrue(names[0].StartsWith(t.Bucket, StringComparison.Ordinal), "bucket name starts with the prefix");
                AssertHelper.AreEqual(1, r.Elements("BucketRegion", "Bucket").Count, "BucketRegion");
                AssertHelper.AreEqual(t.Bucket, r.Element("Prefix"), "Prefix echoed");

                List<string> rootOrder = r.Xml.Root.Elements().Select(e => e.Name.LocalName).ToList();
                AssertHelper.IsTrue(rootOrder.IndexOf("Buckets") < rootOrder.IndexOf("Prefix"), "Prefix follows Buckets: " + String.Join(",", rootOrder));
                if (rootOrder.Contains("ContinuationToken"))
                    AssertHelper.IsTrue(rootOrder.IndexOf("Prefix") < rootOrder.IndexOf("ContinuationToken"), "ContinuationToken follows Prefix");
            }, token).ConfigureAwait(false);
        }

        private static async Task ChunkedBodies(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            await runner.RunTestAsync("PUT aws-chunked with a trailer inside Transfer-Encoding chunked stores the decoded body", async (ct) =>
            {
                string key = t.Key("te-awschunked.txt");
                byte[] body = System.Text.Encoding.ASCII.GetBytes("3\r\nabc\r\n0\r\nx-amz-checksum-crc32:NSRBwg==\r\n\r\n");
                CompatResponse r = await t.SendChunkedAsync(HttpMethod.Put, key,
                    Headers("Content-Encoding", "aws-chunked", "x-amz-decoded-content-length", "3", "x-amz-trailer", "x-amz-checksum-crc32"),
                    body, "STREAMING-UNSIGNED-PAYLOAD-TRAILER", ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "PUT status (" + r + ")");

                r = await Get(t, key, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "GET status");
                AssertHelper.AreEqual("abc", r.Text, "stored body");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("aws-chunked PUT without the trailer x-amz-trailer names is 400 MalformedTrailerError and stores nothing", async (ct) =>
            {
                string key = t.Key("te-notrailer.txt");
                byte[] body = System.Text.Encoding.ASCII.GetBytes("3\r\nabc\r\n0\r\n\r\n");
                CompatResponse r = await t.SendChunkedAsync(HttpMethod.Put, key,
                    Headers("Content-Encoding", "aws-chunked", "x-amz-decoded-content-length", "3", "x-amz-trailer", "x-amz-checksum-crc32"),
                    body, "STREAMING-UNSIGNED-PAYLOAD-TRAILER", ct).ConfigureAwait(false);
                ExpectError(r, 400, "MalformedTrailerError");

                r = await Get(t, key, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(404, r.StatusCode, "nothing stored");
            }, token).ConfigureAwait(false);

            // Amazon S3 refuses plain Transfer-Encoding: chunked on PutObject with 501 NotImplemented naming the header
            // (S3Server's ReferenceS3Server sets S3ServerSettings.RejectChunkedTransferEncoding to answer the same way).
            await runner.RunTestAsync("PUT with plain Transfer-Encoding chunked (not aws-chunked) is 501 NotImplemented naming Transfer-Encoding", async (ct) =>
            {
                string key = t.Key("te-plain.txt");
                CompatResponse r = await t.SendChunkedAsync(HttpMethod.Put, key, null, System.Text.Encoding.ASCII.GetBytes("plain"), "UNSIGNED-PAYLOAD", ct).ConfigureAwait(false);
                ExpectError(r, 501, "NotImplemented");
                AssertHelper.AreEqual(_MsgNotImplemented, r.Element("Message"), "message");
                AssertHelper.AreEqual("A header you provided implies functionality that is not implemented", r.Element("Message"), "message");
                AssertHelper.AreEqual("Transfer-Encoding", r.Element("Header"), "Header");

                r = await Get(t, key, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(404, r.StatusCode, "nothing stored");
            }, token).ConfigureAwait(false);
        }

        // Answers from Amazon S3 as recorded in LocalStack's AWS-validated snapshots (tests/aws/services/s3) and in the
        // SigV4 query-authentication errors Amazon S3 documents and returns.
        private static async Task Authentication(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            await runner.RunTestAsync("A valid V4 presigned GET returns the object", async (ct) =>
            {
                CompatResponse r = await t.GetPresignedAsync(t.Key("ten.txt"), token: ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "status (" + r + ")");
                AssertHelper.AreEqual("0123456789", r.Text, "body");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A presigned GET with an Authorization header is 400 InvalidArgument: only one auth mechanism", async (ct) =>
            {
                string authorization = "AWS4-HMAC-SHA256 Credential=" + t.AccessKey + "/20260101/" + t.Region + "/s3/aws4_request, SignedHeaders=host, Signature=" + new string('0', 64);
                CompatResponse r = await t.GetPresignedAsync(t.Key("ten.txt"), authorization: authorization, token: ct).ConfigureAwait(false);
                ExpectError(r, 400, "InvalidArgument", "Authorization", authorization);
                AssertHelper.AreEqual(
                    "Only one auth mechanism allowed; only the X-Amz-Algorithm query parameter, Signature query string parameter or the Authorization header should be specified",
                    r.Element("Message"), "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A presigned GET whose credential service is not s3 is 400 AuthorizationQueryParametersError", async (ct) =>
            {
                CompatResponse r = await t.GetPresignedAsync(t.Key("ten.txt"), service: "s4", token: ct).ConfigureAwait(false);
                ExpectError(r, 400, "AuthorizationQueryParametersError");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A presigned GET with X-Amz-Expires=0 is 403 AccessDenied, Request has expired", async (ct) =>
            {
                CompatResponse r = await t.GetPresignedAsync(t.Key("ten.txt"), token: ct, expiresSeconds: 0).ConfigureAwait(false);
                ExpectError(r, 403, "AccessDenied");
                AssertHelper.AreEqual("Request has expired", r.Element("Message"), "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A presigned GET whose credential names ec2 has Amazon S3's incorrect-service message", async (ct) =>
            {
                CompatResponse r = await t.GetPresignedAsync(t.Key("ten.txt"), service: "ec2", token: ct).ConfigureAwait(false);
                ExpectError(r, 400, "AuthorizationQueryParametersError");
                AssertHelper.IsTrue((r.Element("Message") ?? "").StartsWith("Error parsing the X-Amz-Credential parameter; incorrect service \"ec2\". This endpoint belongs to \"s3\".", StringComparison.Ordinal), "message " + r.Element("Message"));
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A presigned GET whose credential does not end in aws4_request is 400 AuthorizationQueryParametersError", async (ct) =>
            {
                CompatResponse r = await t.GetPresignedAsync(t.Key("ten.txt"), terminal: "aws4_reqest", token: ct).ConfigureAwait(false);
                ExpectError(r, 400, "AuthorizationQueryParametersError");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A presigned GET whose credential date is not X-Amz-Date's is 400 AuthorizationQueryParametersError", async (ct) =>
            {
                string yesterday = DateTime.UtcNow.AddDays(-1).ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
                CompatResponse r = await t.GetPresignedAsync(t.Key("ten.txt"), scopeDate: yesterday, token: ct).ConfigureAwait(false);
                ExpectError(r, 400, "AuthorizationQueryParametersError");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("PutObjectAcl with no body and no ACL header is 400 MissingSecurityHeader", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Put, t.Key("ten.txt"), CompatTarget.Query("acl", null), token: ct).ConfigureAwait(false);
                ExpectError(r, 400, "MissingSecurityHeader");
                AssertHelper.AreEqual("x-amz-acl", r.Element("MissingHeaderName"), "MissingHeaderName");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("PutObjectAcl with x-amz-acl and a body is 400 UnexpectedContent", async (ct) =>
            {
                byte[] body = System.Text.Encoding.UTF8.GetBytes("<AccessControlPolicy xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Owner><ID>x</ID></Owner><AccessControlList/></AccessControlPolicy>");
                CompatResponse r = await t.SendAsync(HttpMethod.Put, t.Key("ten.txt"), CompatTarget.Query("acl", null), Headers("x-amz-acl", "private"), body, ct).ConfigureAwait(false);
                ExpectError(r, 400, "UnexpectedContent");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("GET ?lifecycle on a bucket without one is 404 NoSuchLifecycleConfiguration", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Get, null, CompatTarget.Query("lifecycle", null), token: ct).ConfigureAwait(false);
                if (r.StatusCode == 200) return; // The bucket has a lifecycle configuration; scenarios never change bucket settings.
                ExpectError(r, 404, "NoSuchLifecycleConfiguration");
                AssertHelper.AreEqual(t.Bucket, r.Element("BucketName"), "BucketName");
            }, token).ConfigureAwait(false);
        }

        private static async Task PayloadHashesAndMessages(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            await runner.RunTestAsync("PUT whose x-amz-content-sha256 is another body's hash is 400 XAmzContentSHA256Mismatch and stores nothing", async (ct) =>
            {
                string key = t.Key("hash/mismatch.txt");
                string claimed = Sha256Hex("world");
                CompatResponse r = await t.SendWithPayloadHashAsync(HttpMethod.Put, key, System.Text.Encoding.UTF8.GetBytes("hello"), claimed, ct).ConfigureAwait(false);
                ExpectError(r, 400, "XAmzContentSHA256Mismatch");
                AssertHelper.AreEqual(_MsgMismatch, r.Element("Message"), "message");
                AssertHelper.AreEqual(claimed, r.Element("ClientComputedContentSHA256"), "ClientComputedContentSHA256");
                AssertHelper.AreEqual(Sha256Hex("hello"), r.Element("S3ComputedContentSHA256"), "S3ComputedContentSHA256");

                CompatResponse get = await Get(t, key, ct).ConfigureAwait(false);
                ExpectError(get, 404, "NoSuchKey");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("PUT with an empty body and another body's x-amz-content-sha256 is 400 XAmzContentSHA256Mismatch", async (ct) =>
            {
                string claimed = Sha256Hex("x");
                CompatResponse r = await t.SendWithPayloadHashAsync(HttpMethod.Put, t.Key("hash/empty.txt"), Array.Empty<byte>(), claimed, ct).ConfigureAwait(false);
                ExpectError(r, 400, "XAmzContentSHA256Mismatch");
                AssertHelper.AreEqual(claimed, r.Element("ClientComputedContentSHA256"), "ClientComputedContentSHA256");
                AssertHelper.AreEqual(Sha256Hex(""), r.Element("S3ComputedContentSHA256"), "S3ComputedContentSHA256");
            }, token).ConfigureAwait(false);

            foreach (string value in new[] { "abc", new string('z', 64) })
            {
                string captured = value;
                await runner.RunTestAsync("PUT with x-amz-content-sha256 '" + (captured.Length > 8 ? captured.Substring(0, 8) + "..." : captured) + "' is 400 InvalidArgument", async (ct) =>
                {
                    CompatResponse r = await t.SendWithPayloadHashAsync(HttpMethod.Put, t.Key("hash/invalid.txt"), System.Text.Encoding.UTF8.GetBytes("hello"), captured, ct).ConfigureAwait(false);
                    ExpectError(r, 400, "InvalidArgument", "x-amz-content-sha256", captured);
                    AssertHelper.AreEqual(_MsgInvalidPayloadHash, r.Element("Message"), "message");
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("PUT with an uppercase x-amz-content-sha256 is accepted", async (ct) =>
            {
                string key = t.Key("hash/upper.txt");
                CompatResponse r = await t.SendWithPayloadHashAsync(HttpMethod.Put, key, System.Text.Encoding.UTF8.GetBytes("hello"), Sha256Hex("hello").ToUpperInvariant(), ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "status (" + r + ")");
                CompatResponse get = await Get(t, key, ct).ConfigureAwait(false);
                AssertHelper.AreEqual("hello", get.Text, "body");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("PutObjectTagging with XML that is not well-formed is 400 MalformedXML with no trailing period", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Put, t.Key("ten.txt"), CompatTarget.Query("tagging", null), body: System.Text.Encoding.UTF8.GetBytes("<Tagging><TagSet>"), token: ct).ConfigureAwait(false);
                ExpectError(r, 400, "MalformedXML");
                AssertHelper.AreEqual(_MsgMalformedXml, r.Element("Message"), "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("PutObjectTagging with an empty body is 400 MissingRequestBodyError, Request Body is empty", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Put, t.Key("ten.txt"), CompatTarget.Query("tagging", null), body: Array.Empty<byte>(), token: ct).ConfigureAwait(false);
                ExpectError(r, 400, "MissingRequestBodyError");
                AssertHelper.AreEqual("Request Body is empty", r.Element("Message"), "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("An anonymous GET is 403 AccessDenied, Access Denied", async (ct) =>
            {
                CompatResponse r = await t.SendAnonymousAsync(HttpMethod.Get, t.Key("ten.txt"), ct).ConfigureAwait(false);
                ExpectError(r, 403, "AccessDenied");
                AssertHelper.AreEqual("Access Denied", r.Element("Message"), "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("A GET signed with the wrong secret key is 403 SignatureDoesNotMatch with Amazon S3's message", async (ct) =>
            {
                using (CompatTarget wrong = t.WithSecretKey("wrongwrongwrongwrongwrongwrongwrongwrong"))
                {
                    CompatResponse r = await wrong.SendAsync(HttpMethod.Get, t.Key("ten.txt"), token: ct).ConfigureAwait(false);
                    ExpectError(r, 403, "SignatureDoesNotMatch");
                    AssertHelper.AreEqual("The request signature we calculated does not match the signature you provided. Check your key and signing method.", r.Element("Message"), "message");
                }
            }, token).ConfigureAwait(false);
        }

        private static string Sha256Hex(string value)
        {
            return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
        }

        private static async Task PostUploads(TestRunner runner, CompatTarget t, CancellationToken token)
        {
            await runner.RunTestAsync("POST upload with success_action_status 201 returns PostResponse without a namespace", async (ct) =>
            {
                string key = t.Key("post/a b.txt");
                CompatResponse r = await t.PostFormAsync(CompatTarget.Query("key", key, "success_action_status", "201"), "local.txt", System.Text.Encoding.UTF8.GetBytes("posted"), true, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(201, r.StatusCode, "status (" + r + ")");
                AssertHelper.AreEqual("PostResponse", r.Xml.Root.Name.LocalName, "root");
                AssertHelper.AreEqual("", r.Xml.Root.Name.NamespaceName, "no namespace");
                AssertHelper.AreEqual(t.Bucket, r.Element("Bucket"), "Bucket");
                AssertHelper.AreEqual(key, r.Element("Key"), "Key");
                AssertHelper.IsTrue((r.Element("ETag") ?? "").StartsWith("\"", StringComparison.Ordinal), "ETag quoted");
                AssertHelper.IsTrue((r.Element("Location") ?? "").EndsWith("/" + t.Bucket + "/" + FormEncode(key), StringComparison.Ordinal), "Location " + r.Element("Location"));

                r = await Get(t, key, ct).ConfigureAwait(false);
                AssertHelper.AreEqual("posted", r.Text, "stored body");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("POST upload without success_action_status returns 204 with ETag and Location", async (ct) =>
            {
                string key = t.Key("post/plain.txt");
                CompatResponse r = await t.PostFormAsync(CompatTarget.Query("key", key), "f.txt", new byte[] { 65 }, true, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(204, r.StatusCode, "status (" + r + ")");
                AssertHelper.IsNotNull(r.Header("ETag"), "ETag");
                AssertHelper.IsTrue((r.Header("Location") ?? "").EndsWith("/" + t.Bucket + "/" + FormEncode(key), StringComparison.Ordinal), "Location " + r.Header("Location"));
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("POST upload with success_action_redirect returns 303 to the URL with bucket, key, and etag", async (ct) =>
            {
                string key = t.Key("post/redirect.txt");
                CompatResponse r = await t.PostFormAsync(CompatTarget.Query("key", key, "success_action_redirect", "https://example.com/done?x=1"), "f.txt", new byte[] { 65 }, true, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(303, r.StatusCode, "status (" + r + ")");
                string expected = "https://example.com/done?x=1&bucket=" + t.Bucket + "&key=" + FormEncode(key) + "&etag=%22";
                AssertHelper.IsTrue((r.Header("Location") ?? "").StartsWith(expected, StringComparison.Ordinal), "Location " + r.Header("Location"));
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("POST upload without a Content-Type field is stored as binary/octet-stream", async (ct) =>
            {
                string key = t.Key("post/no-type.bin");
                CompatResponse r = await t.PostFormAsync(CompatTarget.Query("key", key), "f.txt", new byte[] { 65 }, true, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(204, r.StatusCode, "status (" + r + ")");
                r = await Send(t, HttpMethod.Head, key, ct).ConfigureAwait(false);
                AssertHelper.AreEqual("binary/octet-stream", r.Header("Content-Type"), "Content-Type");
            }, token).ConfigureAwait(false);

            // AWS documents ${filename} as the base name of the chosen file, recognized in every form field; browsers send
            // a path such as C:\fakepath\name with its backslashes unescaped.
            await runner.RunTestAsync("POST upload key ${filename} is the base name of a browser's C:\\fakepath path", async (ct) =>
            {
                string prefix = t.Key("post/fname/");
                CompatResponse r = await t.PostFormAsync(CompatTarget.Query("key", prefix + "${filename}"), "C:\\fakepath\\base.txt", System.Text.Encoding.UTF8.GetBytes("based"), true, ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(204, r.StatusCode, "status (" + r + ")");
                AssertHelper.IsTrue((r.Header("Location") ?? "").EndsWith("/" + t.Bucket + "/" + FormEncode(prefix + "base.txt"), StringComparison.Ordinal), "Location " + r.Header("Location"));

                r = await Get(t, prefix + "base.txt", ct).ConfigureAwait(false);
                AssertHelper.StatusCodeEquals(200, r.StatusCode, "stored under the base name");
                AssertHelper.AreEqual("based", r.Text, "stored body");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("POST upload without a key field returns 400 InvalidArgument", async (ct) =>
            {
                CompatResponse r = await t.PostFormAsync(CompatTarget.Query("acl", "private"), "f.txt", new byte[] { 65 }, true, ct).ConfigureAwait(false);
                ExpectError(r, 400, "InvalidArgument", "key");
                AssertHelper.AreEqual("Bucket POST must contain a field named 'key'.  If it is specified, please check the order of the fields.", r.Element("Message"), "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("POST upload without a file part returns 400 InvalidArgument (file, 0)", async (ct) =>
            {
                CompatResponse r = await t.PostFormAsync(CompatTarget.Query("key", t.Key("post/nofile.txt")), null, null, true, ct).ConfigureAwait(false);
                ExpectError(r, 400, "InvalidArgument", "file", "0");
                AssertHelper.AreEqual("POST requires exactly one file upload per request.", r.Element("Message"), "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("POST upload whose credential names ec2 is 400 InvalidArgument without the presigned-URL prefix", async (ct) =>
            {
                CompatResponse r = await t.PostFormAsync(CompatTarget.Query("key", t.Key("post/ec2.txt")), "f.txt", new byte[] { 65 }, true, ct, service: "ec2").ConfigureAwait(false);
                ExpectError(r, 400, "InvalidArgument", "x-amz-credential");
                AssertHelper.AreEqual("incorrect service \"ec2\". This endpoint belongs to \"s3\".", r.Element("Message"), "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("POST upload over content-length-range is 400 EntityTooLarge with ProposedSize and MaxSizeAllowed", async (ct) =>
            {
                CompatResponse r = await t.PostFormAsync(CompatTarget.Query("key", t.Key("post/too-large.txt")), "f.txt", new byte[20], true, ct,
                    extraConditions: new[] { "[\"content-length-range\", 1, 10]" }).ConfigureAwait(false);
                ExpectError(r, 400, "EntityTooLarge");
                AssertHelper.AreEqual("Your proposed upload exceeds the maximum allowed size", r.Element("Message"), "message");
                AssertHelper.AreEqual("20", r.Element("ProposedSize"), "ProposedSize");
                AssertHelper.AreEqual("10", r.Element("MaxSizeAllowed"), "MaxSizeAllowed");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("POST upload under content-length-range is 400 EntityTooSmall with ProposedSize and MinSizeAllowed", async (ct) =>
            {
                CompatResponse r = await t.PostFormAsync(CompatTarget.Query("key", t.Key("post/too-small.txt")), "f.txt", new byte[2], true, ct,
                    extraConditions: new[] { "[\"content-length-range\", 5, 10]" }).ConfigureAwait(false);
                ExpectError(r, 400, "EntityTooSmall");
                AssertHelper.AreEqual(_MsgEntityTooSmall, r.Element("Message"), "message");
                AssertHelper.AreEqual("Your proposed upload is smaller than the minimum allowed size", r.Element("Message"), "message");
                AssertHelper.AreEqual("2", r.Element("ProposedSize"), "ProposedSize");
                AssertHelper.AreEqual("5", r.Element("MinSizeAllowed"), "MinSizeAllowed");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("POST upload with an unknown policy operator is 400 InvalidPolicyDocument, Invalid Condition", async (ct) =>
            {
                CompatResponse r = await t.PostFormAsync(CompatTarget.Query("key", t.Key("post/op.txt")), "f.txt", new byte[] { 65 }, true, ct,
                    extraConditions: new[] { "[\"sounds-like\", \"$key\", \"k\"]" }).ConfigureAwait(false);
                ExpectError(r, 400, "InvalidPolicyDocument");
                AssertHelper.AreEqual("Invalid Policy: Invalid Condition: unknown operation 'sounds-like'.", r.Element("Message"), "message");
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("POST to the bucket with a text/plain body returns 412 PreconditionFailed", async (ct) =>
            {
                CompatResponse r = await t.SendAsync(HttpMethod.Post, null, null, Headers("Content-Type", "text/plain"), System.Text.Encoding.UTF8.GetBytes("key=x"), ct).ConfigureAwait(false);
                ExpectError(r, 412, "PreconditionFailed");
                AssertHelper.AreEqual("Bucket POST must be of the enclosure-type multipart/form-data", r.Element("Condition"), "Condition");
            }, token).ConfigureAwait(false);
        }

        #endregion

        #region Helpers

        private static async Task CreateFixtures(CompatTarget t, CancellationToken token)
        {
            await Put(t, t.Key("ten.txt"), _Ten, token).ConfigureAwait(false);
            await Put(t, t.Key("empty.txt"), "", token).ConfigureAwait(false);
            foreach (string k in _ListKeys) await Put(t, t.Key(k), "x", token).ConfigureAwait(false);
            foreach (string k in _EncodedKeys.Keys) await Put(t, t.Key(k), "x", token).ConfigureAwait(false);
        }

        private static async Task Put(CompatTarget t, string key, string data, CancellationToken token)
        {
            CompatResponse r = await t.SendAsync(HttpMethod.Put, key, body: System.Text.Encoding.UTF8.GetBytes(data), token: token).ConfigureAwait(false);
            if (r.StatusCode != 200) throw new InvalidOperationException("Fixture PUT " + key + " failed: " + r);
        }

        private static async Task<string> CreateUpload(CompatTarget t, string key, CancellationToken token)
        {
            CompatResponse r = await t.SendAsync(HttpMethod.Post, key, CompatTarget.Query("uploads", null), token: token).ConfigureAwait(false);
            AssertHelper.StatusCodeEquals(200, r.StatusCode, "CreateMultipartUpload status");
            AssertHelper.AreEqual(_S3Namespace, r.Xml.Root.Name.NamespaceName, "CreateMultipartUpload namespace");
            return r.Element("UploadId");
        }

        private static async Task<CompatResponse> DeleteObjects(CompatTarget t, bool quiet, CancellationToken token, params string[] keys)
        {
            StringBuilder xml = new StringBuilder("<Delete>");
            if (quiet) xml.Append("<Quiet>true</Quiet>");
            foreach (string k in keys) xml.Append("<Object><Key>").Append(System.Security.SecurityElement.Escape(k)).Append("</Key></Object>");
            xml.Append("</Delete>");

            byte[] body = System.Text.Encoding.UTF8.GetBytes(xml.ToString());
            string md5 = Convert.ToBase64String(MD5.HashData(body));
            return await t.SendAsync(HttpMethod.Post, null, CompatTarget.Query("delete", null), Headers("Content-MD5", md5, "Content-Type", "application/xml"), body, token).ConfigureAwait(false);
        }

        private static Task<CompatResponse> Get(CompatTarget t, string key, CancellationToken token, params string[] headerPairs)
        {
            return Send(t, HttpMethod.Get, key, token, headerPairs);
        }

        private static Task<CompatResponse> Send(CompatTarget t, HttpMethod method, string key, CancellationToken token, params string[] headerPairs)
        {
            return t.SendAsync(method, key, null, Headers(headerPairs), null, token);
        }

        private static Dictionary<string, string> Headers(params string[] pairs)
        {
            Dictionary<string, string> ret = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < pairs.Length; i += 2) ret[pairs[i]] = pairs[i + 1];
            return ret;
        }

        private static void ExpectError(CompatResponse r, int status, string code, string argumentName = null, string argumentValue = null)
        {
            AssertHelper.StatusCodeEquals(status, r.StatusCode, "status (" + r + ")");
            AssertHelper.AreEqual(code, r.ErrorCode, "error code");
            if (argumentName != null) AssertHelper.AreEqual(argumentName, r.Element("ArgumentName"), "ArgumentName");
            if (argumentValue != null) AssertHelper.AreEqual(argumentValue, r.Element("ArgumentValue"), "ArgumentValue");
        }

        private static string FormEncode(string value)
        {
            StringBuilder sb = new StringBuilder();
            foreach (byte b in System.Text.Encoding.UTF8.GetBytes(value))
            {
                char c = (char)b;
                if (Char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_' || c == '.' || c == '*') sb.Append(c);
                else if (c == ' ') sb.Append('+');
                else sb.Append('%').Append(b.ToString("X2"));
            }

            return sb.ToString();
        }

        private static string Join(params string[] values)
        {
            return String.Join("|", values);
        }

        #endregion
    }
}
