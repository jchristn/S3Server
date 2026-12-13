namespace Test.Shared.Tests
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Threading;
    using System.Threading.Tasks;
    using System.Xml.Linq;
    using Amazon.S3;
    using Amazon.S3.Model;
    using S3ServerLibrary;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Amazon S3 answers added in 8.4.0: PutBucketVersioning validation, ACL grantees written and read with xsi:type,
    /// CRC64NVME and ChecksumType in the multipart models, and ProposedSize and MaxSizeAllowed on EntityTooLarge.
    /// </summary>
    public static class AmazonParityTests
    {
        private const string _Ns = "http://s3.amazonaws.com/doc/2006-03-01/";
        private const string _Xsi = "http://www.w3.org/2001/XMLSchema-instance";

        /// <summary>
        /// Run all tests.
        /// </summary>
        /// <param name="runner">Test runner.</param>
        /// <param name="server">S3 test server (unused; each test starts its own server).</param>
        /// <param name="token">Cancellation token.</param>
        /// <returns>Task.</returns>
        public static async Task RunAllAsync(TestRunner runner, S3TestServer server, CancellationToken token = default)
        {
            await VersioningTests(runner, token).ConfigureAwait(false);
            await AclGranteeTests(runner, token).ConfigureAwait(false);
            await MultipartChecksumTests(runner, token).ConfigureAwait(false);
            await SizeLimitTests(runner, token).ConfigureAwait(false);
        }

        #region Versioning

        private static async Task VersioningTests(TestRunner runner, CancellationToken token)
        {
            // Amazon S3 (LocalStack's AWS-validated snapshot of test_bucket_versioning_crud, 2026-02-21): a configuration with
            // no Status is IllegalVersioningConfigurationException; a Status Amazon S3 does not define is MalformedXML.
            foreach (string[] c in new[]
            {
                new[] { "<VersioningConfiguration xmlns=\"" + _Ns + "\"/>", "no Status" },
                new[] { "<VersioningConfiguration xmlns=\"" + _Ns + "\"></VersioningConfiguration>", "an empty configuration" },
                new[] { "<VersioningConfiguration><MfaDelete>Disabled</MfaDelete></VersioningConfiguration>", "only MfaDelete" }
            })
            {
                string body = c[0];
                await runner.RunTestAsync("PutBucketVersioning with " + c[1] + " is 400 IllegalVersioningConfigurationException before the callback", async (ct) =>
                {
                    using (VersioningServer s = new VersioningServer())
                    {
                        BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s.Server, "PUT", "/test-bucket?versioning", body, ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(400, r.Status, "status: " + r.Body);
                        AssertHelper.StringContains(r.Body, "<Code>IllegalVersioningConfigurationException</Code><Message>The Versioning element must be specified</Message>", "error");
                        AssertHelper.AreEqual(0, s.Calls, "callback not invoked");
                    }
                }, token).ConfigureAwait(false);
            }

            foreach (string[] c in new[]
            {
                new[] { "<VersioningConfiguration xmlns=\"" + _Ns + "\"><Status>Disabled</Status></VersioningConfiguration>", "Status Disabled" },
                new[] { "<VersioningConfiguration xmlns=\"" + _Ns + "\"><Status>enabled</Status></VersioningConfiguration>", "Status enabled (lowercase)" },
                new[] { "<VersioningConfiguration xmlns=\"" + _Ns + "\"><Status>Enabled</Status><MfaDelete>Maybe</MfaDelete></VersioningConfiguration>", "MfaDelete Maybe" },
                new[] { "<VersioningConfiguration><Status>Enabled</Status>", "a body that is not well-formed" },
                new[] { "<Versioning><Status>Enabled</Status></Versioning>", "another root element" }
            })
            {
                string body = c[0];
                await runner.RunTestAsync("PutBucketVersioning with " + c[1] + " is 400 MalformedXML before the callback", async (ct) =>
                {
                    using (VersioningServer s = new VersioningServer())
                    {
                        BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s.Server, "PUT", "/test-bucket?versioning", body, ct).ConfigureAwait(false);
                        AssertHelper.AreEqual(400, r.Status, "status: " + r.Body);
                        AssertHelper.StringContains(r.Body, "<Code>MalformedXML</Code>", "code");
                        AssertHelper.AreEqual(0, s.Calls, "callback not invoked");
                    }
                }, token).ConfigureAwait(false);
            }

            await runner.RunTestAsync("PutBucketVersioning with Status and MfaDelete reaches the callback with both", async (ct) =>
            {
                using (VersioningServer s = new VersioningServer())
                {
                    string body = "<VersioningConfiguration xmlns=\"" + _Ns + "\"><Status>Suspended</Status><MfaDelete>Enabled</MfaDelete></VersioningConfiguration>";
                    BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s.Server, "PUT", "/test-bucket?versioning", body, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, r.Status, "status: " + r.Body);
                    AssertHelper.AreEqual(1, s.Calls, "callback invoked");
                    AssertHelper.AreEqual(VersioningStatusEnum.Suspended, s.Config.Status, "Status");
                    AssertHelper.AreEqual(MfaDeleteStatusEnum.Enabled, s.Config.MfaDelete, "MfaDelete");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("PutBucketVersioning from the AWS SDK reaches the callback", async (ct) =>
            {
                using (VersioningServer s = new VersioningServer())
                {
                    await s.Server.S3Client.PutBucketVersioningAsync(new PutBucketVersioningRequest
                    {
                        BucketName = "test-bucket",
                        VersioningConfig = new S3BucketVersioningConfig { Status = VersionStatus.Enabled }
                    }, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(1, s.Calls, "callback invoked");
                    AssertHelper.AreEqual(VersioningStatusEnum.Enabled, s.Config.Status, "Status");
                }
            }, token).ConfigureAwait(false);
        }

        private sealed class VersioningServer : IDisposable
        {
            public S3TestServer Server { get; }
            public int Calls { get; private set; }
            public VersioningConfiguration Config { get; private set; }

            public VersioningServer()
            {
                Server = new S3TestServer();
                Server.Server.Bucket.WriteVersioning = (ctx, vc) =>
                {
                    Calls++;
                    Config = vc;
                    return Task.CompletedTask;
                };
            }

            public void Dispose()
            {
                Server.Dispose();
            }
        }

        #endregion

        #region ACL-Grantees

        private static AccessControlPolicy SamplePolicy()
        {
            return new AccessControlPolicy
            {
                Owner = new S3ServerLibrary.S3Objects.Owner("owner-id", "Owner"),
                Acl = new AccessControlList(new List<Grant>
                {
                    new Grant(new Grantee("owner-id", "Owner", null, "CanonicalUser", null), PermissionEnum.FullControl),
                    new Grant(new CanonicalUser { ID = "other-id" }, PermissionEnum.Read),
                    new Grant(new Group { URI = "http://acs.amazonaws.com/groups/global/AllUsers" }, PermissionEnum.Read),
                    new Grant(new AmazonCustomerByEmail { EmailAddress = "user@example.com" }, PermissionEnum.Write)
                })
            };
        }

        private static async Task AclGranteeTests(TestRunner runner, CancellationToken token)
        {
            await runner.RunTestAsync("Grantees serialize as Amazon S3 writes them: xmlns:xsi and xsi:type on each Grantee", async (ct) =>
            {
                string xml = SerializationHelper.SerializeXml(SamplePolicy());
                AssertHelper.StringContains(xml, "<Grantee xmlns:xsi=\"" + _Xsi + "\" xsi:type=\"CanonicalUser\"><ID>owner-id</ID><DisplayName>Owner</DisplayName></Grantee>", "plain Grantee");
                AssertHelper.StringContains(xml, "<Grantee xmlns:xsi=\"" + _Xsi + "\" xsi:type=\"CanonicalUser\"><ID>other-id</ID></Grantee>", "CanonicalUser");
                AssertHelper.StringContains(xml, "<Grantee xmlns:xsi=\"" + _Xsi + "\" xsi:type=\"Group\"><URI>http://acs.amazonaws.com/groups/global/AllUsers</URI></Grantee>", "Group");
                AssertHelper.StringContains(xml, "<Grantee xmlns:xsi=\"" + _Xsi + "\" xsi:type=\"AmazonCustomerByEmail\"><EmailAddress>user@example.com</EmailAddress></Grantee>", "AmazonCustomerByEmail");
                AssertHelper.IsFalse(System.Text.RegularExpressions.Regex.IsMatch(xml, "p\\d+:type"), "no generated prefix");
                await Task.CompletedTask.ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("Grantees round-trip through SerializeXml and DeserializeXml with their types", async (ct) =>
            {
                AccessControlPolicy back = SerializationHelper.DeserializeXml<AccessControlPolicy>(SerializationHelper.SerializeXml(SamplePolicy()));
                AssertHelper.AreEqual("CanonicalUser,CanonicalUser,Group,AmazonCustomerByEmail", String.Join(",", back.Acl.Grants.Select(g => g.Grantee.GranteeType)), "types");
                AssertHelper.AreEqual("owner-id", back.Acl.Grants[0].Grantee.ID, "ID");
                AssertHelper.AreEqual("Owner", back.Acl.Grants[0].Grantee.DisplayName, "DisplayName");
                AssertHelper.AreEqual("http://acs.amazonaws.com/groups/global/AllUsers", back.Acl.Grants[2].Grantee.URI, "URI");
                AssertHelper.AreEqual("user@example.com", back.Acl.Grants[3].Grantee.EmailAddress, "EmailAddress");
                await Task.CompletedTask.ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            foreach (string[] c in new[]
            {
                new[] { "xsi", "<Grantee xmlns:xsi=\"" + _Xsi + "\" xsi:type=\"Group\"><URI>u</URI></Grantee>", "Group" },
                new[] { "p4 (8.3.3 and earlier)", "<Grantee xmlns:p4=\"" + _Xsi + "\" p4:type=\"AmazonCustomerByEmail\"><EmailAddress>e</EmailAddress></Grantee>", "AmazonCustomerByEmail" },
                new[] { "no type and only a URI", "<Grantee><URI>u</URI></Grantee>", "Group" },
                new[] { "no type and an ID", "<Grantee><ID>i</ID></Grantee>", "CanonicalUser" }
            })
            {
                string grantee = c[1];
                string expected = c[2];
                foreach (string ns in new[] { "", " xmlns=\"" + _Ns + "\"" })
                {
                    string label = ns.Length == 0 ? "bare" : "namespaced";
                    await runner.RunTestAsync("PutObjectAcl parses a " + label + " Grantee with " + c[0] + " as " + expected, async (ct) =>
                    {
                        using (AclServer s = new AclServer())
                        {
                            string body = "<AccessControlPolicy" + ns + "><Owner><ID>o</ID></Owner><AccessControlList><Grant>" + grantee + "<Permission>READ</Permission></Grant></AccessControlList></AccessControlPolicy>";
                            BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s.Server, "PUT", "/test-bucket/key.txt?acl", body, ct).ConfigureAwait(false);
                            AssertHelper.AreEqual(200, r.Status, "status: " + r.Body);
                            AssertHelper.IsNotNull(s.Written, "policy");
                            AssertHelper.AreEqual(expected, s.Written.Acl.Grants[0].Grantee.GranteeType, "type");
                        }
                    }, token).ConfigureAwait(false);
                }
            }

            await runner.RunTestAsync("PutObjectAcl with an unknown xsi:type is 400 MalformedACLError", async (ct) =>
            {
                using (AclServer s = new AclServer())
                {
                    string body = "<AccessControlPolicy><Owner><ID>o</ID></Owner><AccessControlList><Grant><Grantee xmlns:xsi=\"" + _Xsi + "\" xsi:type=\"Robot\"><ID>i</ID></Grantee><Permission>READ</Permission></Grant></AccessControlList></AccessControlPolicy>";
                    BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s.Server, "PUT", "/test-bucket/key.txt?acl", body, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(400, r.Status, "status: " + r.Body);
                    AssertHelper.StringContains(r.Body, "<Code>MalformedACLError</Code>", "code");
                    AssertHelper.IsNull(s.Written, "callback not invoked");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("GetObjectAcl writes xsi:type grantees the AWS SDK reads with their types", async (ct) =>
            {
                using (AclServer s = new AclServer())
                {
                    BucketLifecycleTests.Result raw = await BucketLifecycleTests.SendAsync(s.Server, "GET", "/test-bucket/key.txt?acl", null, ct).ConfigureAwait(false);
                    XElement grantee = XDocument.Parse(raw.Body).Descendants(XName.Get("Grantee", _Ns)).First();
                    AssertHelper.AreEqual("CanonicalUser", (string)grantee.Attribute(XName.Get("type", _Xsi)), "xsi:type");

                    GetACLResponse r = await s.Server.S3Client.GetACLAsync(new GetACLRequest { BucketName = "test-bucket", Key = "key.txt" }, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(4, r.AccessControlList.Grants.Count, "grants");
                    AssertHelper.AreEqual(GranteeType.CanonicalUser, r.AccessControlList.Grants[0].Grantee.Type, "CanonicalUser");
                    AssertHelper.AreEqual(GranteeType.Group, r.AccessControlList.Grants[2].Grantee.Type, "Group");
                    AssertHelper.AreEqual(GranteeType.Email, r.AccessControlList.Grants[3].Grantee.Type, "AmazonCustomerByEmail");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("PutObjectAcl from the AWS SDK parses each grantee's type", async (ct) =>
            {
                using (AclServer s = new AclServer())
                {
                    S3AccessControlList acl = new S3AccessControlList { Owner = new Amazon.S3.Model.Owner { Id = "o" } };
                    acl.AddGrant(new S3Grantee { CanonicalUser = "c" }, S3Permission.READ);
                    acl.AddGrant(new S3Grantee { URI = "http://acs.amazonaws.com/groups/global/AuthenticatedUsers" }, S3Permission.WRITE);
                    acl.AddGrant(new S3Grantee { EmailAddress = "e@example.com" }, S3Permission.READ_ACP);
                    await s.Server.S3Client.PutACLAsync(new PutACLRequest { BucketName = "test-bucket", Key = "key.txt", AccessControlList = acl }, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual("CanonicalUser,Group,AmazonCustomerByEmail", String.Join(",", s.Written.Acl.Grants.Select(g => g.Grantee.GranteeType)), "types: " + s.Body);
                }
            }, token).ConfigureAwait(false);
        }

        private sealed class AclServer : IDisposable
        {
            public S3TestServer Server { get; }
            public AccessControlPolicy Written { get; private set; }
            public string Body { get; private set; }

            public AclServer()
            {
                Server = new S3TestServer();
                Server.Server.Object.WriteAcl = (ctx, acp) =>
                {
                    Written = acp;
                    Body = ctx.Request.DataAsString;
                    return Task.CompletedTask;
                };
                Server.Server.Object.ReadAcl = (ctx) => Task.FromResult(SamplePolicy());
            }

            public void Dispose()
            {
                Server.Dispose();
            }
        }

        #endregion

        #region Multipart-Checksums

        private static async Task MultipartChecksumTests(TestRunner runner, CancellationToken token)
        {
            await runner.RunTestAsync("CreateMultipartUpload: x-amz-checksum-algorithm and x-amz-checksum-type reach the callback and come back as headers", async (ct) =>
            {
                using (MultipartServer s = new MultipartServer())
                {
                    InitiateMultipartUploadResponse r = await s.Server.S3Client.InitiateMultipartUploadAsync(new InitiateMultipartUploadRequest
                    {
                        BucketName = "test-bucket",
                        Key = "mp.bin",
                        ChecksumAlgorithm = ChecksumAlgorithm.CRC64NVME,
                        ChecksumType = ChecksumType.FULL_OBJECT
                    }, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual("CRC64NVME", s.RequestAlgorithm, "request x-amz-checksum-algorithm");
                    AssertHelper.AreEqual("FULL_OBJECT", s.RequestType, "request x-amz-checksum-type");
                    AssertHelper.AreEqual("upload-1", r.UploadId, "UploadId");
                    AssertHelper.AreEqual(ChecksumAlgorithm.CRC64NVME, r.ChecksumAlgorithm, "response x-amz-checksum-algorithm");
                    AssertHelper.AreEqual(ChecksumType.FULL_OBJECT, r.ChecksumType, "response x-amz-checksum-type");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("CreateMultipartUpload without checksum settings sends no checksum headers", async (ct) =>
            {
                using (MultipartServer s = new MultipartServer())
                {
                    s.InitiateAlgorithm = null;
                    s.InitiateType = null;
                    BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s.Server, "POST", "/test-bucket/mp.bin?uploads", "", ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(200, r.Status, "status: " + r.Body);
                    AssertHelper.IsNull(r.Header("x-amz-checksum-algorithm"), "no algorithm header");
                    AssertHelper.IsNull(r.Header("x-amz-checksum-type"), "no type header");
                    AssertHelper.IsNull(s.RequestAlgorithm, "no request algorithm");
                    AssertHelper.IsNull(s.RequestType, "no request type");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("CompleteMultipartUpload: Part ChecksumCRC64NVME is parsed, and the result's ChecksumCRC64NVME and ChecksumType reach the AWS SDK", async (ct) =>
            {
                using (MultipartServer s = new MultipartServer())
                {
                    CompleteMultipartUploadResponse r = await s.Server.S3Client.CompleteMultipartUploadAsync(new CompleteMultipartUploadRequest
                    {
                        BucketName = "test-bucket",
                        Key = "mp.bin",
                        UploadId = "upload-1",
                        ChecksumType = ChecksumType.FULL_OBJECT,
                        PartETags = new List<PartETag> { new PartETag { PartNumber = 1, ETag = "\"e1\"", ChecksumCRC64NVME = "AAAAAAAAAAE=" } }
                    }, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual("AAAAAAAAAAE=", s.CompletedParts[0].ChecksumCRC64NVME, "request Part ChecksumCRC64NVME");
                    AssertHelper.AreEqual("FULL_OBJECT", s.RequestType, "request x-amz-checksum-type");
                    AssertHelper.AreEqual("Ffmx7kz9nB0=", r.ChecksumCRC64NVME, "result ChecksumCRC64NVME");
                    AssertHelper.AreEqual(ChecksumType.FULL_OBJECT, r.ChecksumType, "result ChecksumType");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("CompleteMultipartUploadResult elements follow Amazon S3's order and omit unset checksums", async (ct) =>
            {
                CompleteMultipartUploadResult full = new CompleteMultipartUploadResult { Location = "l", Bucket = "b", Key = "k", ETag = "e", ChecksumCRC64NVME = "c", ChecksumType = "FULL_OBJECT" };
                AssertHelper.AreEqual("Location,Bucket,Key,ETag,ChecksumCRC64NVME,ChecksumType", ElementNames(full), "with checksum");
                CompleteMultipartUploadResult plain = new CompleteMultipartUploadResult { Location = "l", Bucket = "b", Key = "k", ETag = "e" };
                AssertHelper.AreEqual("Location,Bucket,Key,ETag", ElementNames(plain), "without checksum");
                await Task.CompletedTask.ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("ListParts: ChecksumAlgorithm, ChecksumType, and Part ChecksumCRC64NVME reach the AWS SDK", async (ct) =>
            {
                using (MultipartServer s = new MultipartServer())
                {
                    ListPartsResponse r = await s.Server.S3Client.ListPartsAsync(new ListPartsRequest { BucketName = "test-bucket", Key = "mp.bin", UploadId = "upload-1" }, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(ChecksumAlgorithm.CRC64NVME, r.ChecksumAlgorithm, "ChecksumAlgorithm");
                    AssertHelper.AreEqual(ChecksumType.FULL_OBJECT, r.ChecksumType, "ChecksumType");
                    AssertHelper.AreEqual(1, r.Parts.Count, "parts");
                    AssertHelper.AreEqual("AAAAAAAAAAE=", r.Parts[0].ChecksumCRC64NVME, "Part ChecksumCRC64NVME");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("ListMultipartUploads: each Upload's ChecksumAlgorithm and ChecksumType reach the AWS SDK", async (ct) =>
            {
                using (MultipartServer s = new MultipartServer())
                {
                    ListMultipartUploadsResponse r = await s.Server.S3Client.ListMultipartUploadsAsync(new ListMultipartUploadsRequest { BucketName = "test-bucket" }, ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(1, r.MultipartUploads.Count, "uploads");
                    AssertHelper.AreEqual(ChecksumAlgorithm.CRC64NVME, r.MultipartUploads[0].ChecksumAlgorithm, "ChecksumAlgorithm");
                    AssertHelper.AreEqual(ChecksumType.FULL_OBJECT, r.MultipartUploads[0].ChecksumType, "ChecksumType");
                }
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("ListPartsResult and Upload omit ChecksumType when it is not set", async (ct) =>
            {
                ListPartsResult parts = new ListPartsResult { Bucket = "b", Key = "k", UploadId = "u" };
                AssertHelper.IsFalse(ElementNames(parts).Contains("ChecksumType"), "ListPartsResult");
                AssertHelper.IsFalse(ElementNames(new Part { PartNumber = 1, ETag = "e" }).Contains("ChecksumCRC64NVME"), "Part");
                ListMultipartUploadsResult uploads = new ListMultipartUploadsResult { Bucket = "b", Uploads = new List<Upload> { new Upload { Key = "k", UploadId = "u" } } };
                AssertHelper.IsFalse(SerializationHelper.SerializeXml(uploads).Contains("ChecksumType"), "Upload");
                await Task.CompletedTask.ConfigureAwait(false);
            }, token).ConfigureAwait(false);
        }

        private static string ElementNames(object obj)
        {
            return String.Join(",", XDocument.Parse(SerializationHelper.SerializeXml(obj)).Root.Elements().Select(e => e.Name.LocalName));
        }

        private sealed class MultipartServer : IDisposable
        {
            public S3TestServer Server { get; }
            public string RequestAlgorithm { get; private set; }
            public string RequestType { get; private set; }
            public List<Part> CompletedParts { get; private set; }
            public string InitiateAlgorithm { get; set; } = "CRC64NVME";
            public string InitiateType { get; set; } = "FULL_OBJECT";

            public MultipartServer()
            {
                Server = new S3TestServer();
                Server.Server.Object.CreateMultipartUpload = (ctx) =>
                {
                    RequestAlgorithm = ctx.Request.ChecksumAlgorithm;
                    RequestType = ctx.Request.ChecksumType;
                    return Task.FromResult(new InitiateMultipartUploadResult(ctx.Request.Bucket, ctx.Request.Key, "upload-1")
                    {
                        ChecksumAlgorithm = InitiateAlgorithm,
                        ChecksumType = InitiateType
                    });
                };
                Server.Server.Object.CompleteMultipartUpload = (ctx, complete) =>
                {
                    RequestType = ctx.Request.ChecksumType;
                    CompletedParts = complete.Parts;
                    return Task.FromResult(new CompleteMultipartUploadResult
                    {
                        Location = "http://localhost/test-bucket/mp.bin",
                        Bucket = ctx.Request.Bucket,
                        Key = ctx.Request.Key,
                        ETag = "\"etag-1\"",
                        ChecksumCRC64NVME = "Ffmx7kz9nB0=",
                        ChecksumType = "FULL_OBJECT"
                    });
                };
                Server.Server.Object.ReadParts = (ctx) => Task.FromResult(new ListPartsResult
                {
                    Bucket = ctx.Request.Bucket,
                    Key = ctx.Request.Key,
                    UploadId = ctx.Request.UploadId,
                    ChecksumAlgorithm = ChecksumAlgorithmEnum.CRC64NVME,
                    IncludeChecksumAlgorithm = true,
                    ChecksumType = "FULL_OBJECT",
                    Parts = new List<Part> { new Part { PartNumber = 1, ETag = "e1", Size = 5, ChecksumCRC64NVME = "AAAAAAAAAAE=" } }
                });
                Server.Server.Bucket.ReadMultipartUploads = (ctx) => Task.FromResult(new ListMultipartUploadsResult
                {
                    Bucket = ctx.Request.Bucket,
                    Uploads = new List<Upload>
                    {
                        new Upload { Key = "mp.bin", UploadId = "upload-1", ChecksumAlgorithm = ChecksumAlgorithmEnum.CRC64NVME, IncludeChecksumAlgorithm = true, ChecksumType = "FULL_OBJECT" }
                    }
                });
            }

            public void Dispose()
            {
                Server.Dispose();
            }
        }

        #endregion

        #region Size-Limits

        private static async Task SizeLimitTests(TestRunner runner, CancellationToken token)
        {
            await runner.RunTestAsync("EntityTooSmall and EntityTooLarge carry Amazon S3's messages", async (ct) =>
            {
                AssertHelper.AreEqual("Your proposed upload is smaller than the minimum allowed size", new Error(ErrorCode.EntityTooSmall).Message, "EntityTooSmall");
                AssertHelper.AreEqual("Your proposed upload exceeds the maximum allowed size", new Error(ErrorCode.EntityTooLarge).Message, "EntityTooLarge");
                await Task.CompletedTask.ConfigureAwait(false);
            }, token).ConfigureAwait(false);

            await runner.RunTestAsync("PutObject over MaxPutObjectSize is EntityTooLarge with ProposedSize and MaxSizeAllowed", async (ct) =>
            {
                using (S3TestServer s = new S3TestServer())
                {
                    BucketLifecycleTests.Result r = await BucketLifecycleTests.SendAsync(s, "PUT", "/test-bucket/big.bin", new string('a', 2048), ct).ConfigureAwait(false);
                    AssertHelper.AreEqual(400, r.Status, "status: " + r.Body);
                    AssertHelper.StringContains(r.Body, "<Code>EntityTooLarge</Code><Message>Your proposed upload exceeds the maximum allowed size</Message><ProposedSize>2048</ProposedSize><MaxSizeAllowed>1024</MaxSizeAllowed>", "error");
                }
            }, token).ConfigureAwait(false);
        }

        #endregion
    }
}
