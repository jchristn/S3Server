namespace S3ServerLibrary
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using System.Globalization;
    using System.Text;
    using System.Text.Json;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// The decoded policy document of a browser-based POST upload (S3Request.PostPolicy).  S3Server decodes it and
    /// verifies the signature over it; whether the form satisfies it is the application's decision, which Evaluate helps
    /// with.  Not thread-safe for modification; safe to read from several threads.
    /// </summary>
    public class PostPolicy
    {
        #region Public-Members

        /// <summary>
        /// Expiration, UTC.  Never default: a policy without one is refused when decoded, as on Amazon S3.
        /// </summary>
        public DateTime Expiration { get; set; } = DateTime.MinValue;

        /// <summary>
        /// Conditions, in the order the policy lists them.  Never null.
        /// </summary>
        public List<PostPolicyCondition> Conditions
        {
            get
            {
                return _Conditions;
            }
            set
            {
                if (value == null) _Conditions = new List<PostPolicyCondition>();
                else _Conditions = value;
            }
        }

        /// <summary>
        /// The policy document as decoded JSON text.  Default null.
        /// </summary>
        public string Json { get; set; } = null;

        #endregion

        #region Private-Members

        private List<PostPolicyCondition> _Conditions = new List<PostPolicyCondition>();

        private static readonly string[] _ExemptFields = new[] { "policy", "x-amz-signature", "signature", "awsaccesskeyid", "file" };

        #endregion

        #region Constructors-and-Factories

        /// <summary>
        /// Instantiate.
        /// </summary>
        public PostPolicy()
        {

        }

        /// <summary>
        /// Decode a base64 policy document, as the policy form field carries it.
        /// </summary>
        /// <param name="base64">Base64 policy.</param>
        /// <returns>Policy.</returns>
        /// <exception cref="S3Exception">InvalidPolicyDocument, with Amazon S3's message, when the policy cannot be decoded,
        /// a condition uses an operator other than eq, starts-with, or content-length-range, or an object condition does not
        /// have exactly one property.</exception>
        public static PostPolicy Parse(string base64)
        {
            string json;
            try
            {
                json = Encoding.UTF8.GetString(Convert.FromBase64String(base64 ?? ""));
            }
            catch (FormatException)
            {
                throw Invalid("Invalid Policy: invalid Base64 encoding.");
            }

            PostPolicy policy = new PostPolicy();
            policy.Json = json;

            try
            {
                using (JsonDocument doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object) throw Invalid("Invalid Policy: Invalid JSON.");

                    if (!doc.RootElement.TryGetProperty("expiration", out JsonElement expiration)
                        || expiration.ValueKind != JsonValueKind.String)
                    {
                        throw Invalid("Invalid Policy: Policy missing expiration.");
                    }

                    if (!DateTime.TryParse(expiration.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime expires))
                    {
                        throw Invalid("Invalid Policy: Invalid 'expiration' value: '" + expiration.GetString() + "'");
                    }

                    policy.Expiration = DateTime.SpecifyKind(expires, DateTimeKind.Utc);

                    if (doc.RootElement.TryGetProperty("conditions", out JsonElement conditions)
                        && conditions.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement c in conditions.EnumerateArray())
                            policy.Conditions.AddRange(ParseCondition(c));
                    }
                }
            }
            catch (JsonException)
            {
                throw Invalid("Invalid Policy: Invalid JSON.");
            }

            return policy;
        }

        #endregion

        #region Public-Methods

        /// <summary>
        /// Check a POST upload against this policy the way Amazon S3 does: the expiration, every condition, and that every
        /// form field other than policy, x-amz-signature, signature, AWSAccessKeyId, file, and x-ignore-* is named by a
        /// condition.  Field names are compared without regard to case.
        /// </summary>
        /// <param name="fields">Form fields with ${filename} substituted (S3Request.PostFieldsResolved): Amazon S3 checks the
        /// conditions after substitution.</param>
        /// <param name="bucket">Bucket the form was posted to, for conditions on $bucket.</param>
        /// <param name="fileLength">Size of the file, for content-length-range; null skips that check (for example
        /// before the file has been read).</param>
        /// <param name="now">The time to check the expiration against; null for the current UTC time.</param>
        /// <returns>Null when the form satisfies the policy; otherwise the error Amazon S3 answers with
        /// (AccessDenied "Invalid according to Policy: ...", or EntityTooSmall or EntityTooLarge), ready to throw in an
        /// S3Exception.</returns>
        public Error Evaluate(NameValueCollection fields, string bucket, long? fileLength = null, DateTime? now = null)
        {
            if (fields == null) fields = new NameValueCollection(StringComparer.OrdinalIgnoreCase);
            DateTime current = now?.ToUniversalTime() ?? DateTime.UtcNow;

            if (current > Expiration) return Denied("Invalid according to Policy: Policy expired.");

            HashSet<string> named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (PostPolicyCondition c in Conditions)
            {
                if (c.Operator.Equals("content-length-range", StringComparison.OrdinalIgnoreCase))
                {
                    if (fileLength != null && c.Minimum != null && fileLength.Value < c.Minimum.Value) return TooSmall(fileLength.Value, c.Minimum.Value);
                    if (fileLength != null && c.Maximum != null && fileLength.Value > c.Maximum.Value) return TooLarge(fileLength.Value, c.Maximum.Value);
                    continue;
                }

                if (c.Field == null) return Denied("Invalid according to Policy: Policy Condition failed: " + c.ToString());
                named.Add(c.Field);

                string actual = c.Field.Equals("bucket", StringComparison.OrdinalIgnoreCase) ? bucket : FieldValue(fields, c.Field);
                bool ok;

                if (c.Operator.Equals("eq", StringComparison.OrdinalIgnoreCase))
                {
                    ok = String.Equals(actual ?? "", c.Value ?? "", StringComparison.Ordinal);
                }
                else if (c.Operator.Equals("starts-with", StringComparison.OrdinalIgnoreCase))
                {
                    ok = StartsWith(c.Field, actual, c.Value ?? "");
                }
                else
                {
                    ok = false;
                }

                if (!ok) return Denied("Invalid according to Policy: Policy Condition failed: " + c.ToString());
            }

            List<string> extra = new List<string>();
            foreach (string name in fields.AllKeys)
            {
                if (name == null) continue;
                if (Array.IndexOf(_ExemptFields, name.ToLowerInvariant()) >= 0) continue;
                if (name.StartsWith("x-ignore-", StringComparison.OrdinalIgnoreCase)) continue;
                if (!named.Contains(name)) extra.Add(name);
            }

            if (extra.Count > 0) return Denied("Invalid according to Policy: Extra input fields: " + String.Join(", ", extra));
            return null;
        }

        /// <summary>
        /// The tightest content-length-range of the policy: the largest minimum and the smallest maximum, each null when no
        /// condition sets it.  S3Server enforces it while the file part streams.
        /// </summary>
        /// <param name="minimum">Smallest file size allowed, or null.</param>
        /// <param name="maximum">Largest file size allowed, or null.</param>
        public void GetContentLengthRange(out long? minimum, out long? maximum)
        {
            minimum = null;
            maximum = null;
            foreach (PostPolicyCondition c in Conditions)
            {
                if (!c.Operator.Equals("content-length-range", StringComparison.OrdinalIgnoreCase)) continue;
                if (c.Minimum != null && (minimum == null || c.Minimum.Value > minimum.Value)) minimum = c.Minimum;
                if (c.Maximum != null && (maximum == null || c.Maximum.Value < maximum.Value)) maximum = c.Maximum;
            }
        }

        #endregion

        #region Internal-Methods

        /// <summary>
        /// EntityTooSmall as Amazon S3 answers a file below content-length-range.
        /// </summary>
        internal static Error TooSmall(long size, long minimum)
        {
            Error error = new Error(ErrorCode.EntityTooSmall);
            error.ProposedSize = size;
            error.MinSizeAllowed = minimum;
            return error;
        }

        /// <summary>
        /// EntityTooLarge as Amazon S3 answers a file above content-length-range; size is null when it is not known yet.
        /// </summary>
        internal static Error TooLarge(long? size, long maximum)
        {
            Error error = new Error(ErrorCode.EntityTooLarge);
            error.ProposedSize = size;
            error.MaxSizeAllowed = maximum;
            return error;
        }

        #endregion

        #region Private-Methods

        private static S3Exception Invalid(string message)
        {
            Error error = new Error(ErrorCode.InvalidPolicyDocument);
            error.Message = message;
            return new S3Exception(error);
        }

        private static Error Denied(string message)
        {
            Error error = new Error(ErrorCode.AccessDenied);
            error.Message = message;
            return error;
        }

        private static string FieldValue(NameValueCollection fields, string name)
        {
            foreach (string key in fields.AllKeys)
            {
                if (key != null && key.Equals(name, StringComparison.OrdinalIgnoreCase)) return fields[key];
            }

            return null;
        }

        private static bool StartsWith(string field, string actual, string prefix)
        {
            if (actual == null) return prefix.Length == 0;

            // Amazon S3 checks each value of a comma-separated Content-Type separately.
            if (field.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string part in actual.Split(','))
                {
                    if (!part.Trim().StartsWith(prefix, StringComparison.Ordinal)) return false;
                }

                return true;
            }

            return actual.StartsWith(prefix, StringComparison.Ordinal);
        }

        private static List<PostPolicyCondition> ParseCondition(JsonElement c)
        {
            List<PostPolicyCondition> ret = new List<PostPolicyCondition>();

            if (c.ValueKind == JsonValueKind.Object)
            {
                // A simple condition {"field": "value"} names exactly one field; Amazon S3 refuses an object with more or
                // fewer properties when it decodes the policy.
                foreach (JsonProperty p in c.EnumerateObject())
                {
                    PostPolicyCondition eq = new PostPolicyCondition();
                    eq.Operator = "eq";
                    eq.Field = p.Name.TrimStart('$');
                    eq.Value = ScalarText(p.Value);
                    ret.Add(eq);
                }

                if (ret.Count != 1) throw Invalid("Invalid Policy: Invalid Simple-Condition: Simple-Conditions must have exactly one property specified.");
                return ret;
            }

            PostPolicyCondition condition = new PostPolicyCondition();
            ret.Add(condition);

            if (c.ValueKind != JsonValueKind.Array) throw Invalid("Invalid Policy: Invalid JSON.");

            List<JsonElement> items = new List<JsonElement>(c.EnumerateArray());
            if (items.Count != 3) throw Invalid("Invalid Policy: Invalid JSON.");

            condition.Operator = ScalarText(items[0]) ?? "";
            if (!condition.Operator.Equals("eq", StringComparison.OrdinalIgnoreCase)
                && !condition.Operator.Equals("starts-with", StringComparison.OrdinalIgnoreCase)
                && !condition.Operator.Equals("content-length-range", StringComparison.OrdinalIgnoreCase))
            {
                throw Invalid("Invalid Policy: Invalid Simple-Condition: unknown operation '" + condition.Operator + "'.");
            }

            if (condition.Operator.Equals("content-length-range", StringComparison.OrdinalIgnoreCase))
            {
                condition.Field = null;
                condition.Minimum = ScalarLong(items[1]);
                condition.Maximum = ScalarLong(items[2]);
            }
            else
            {
                string field = ScalarText(items[1]) ?? "";
                condition.Field = field.TrimStart('$');
                condition.Value = ScalarText(items[2]);
            }

            return ret;
        }

        private static string ScalarText(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.String) return e.GetString();
            if (e.ValueKind == JsonValueKind.Null) return null;
            return e.GetRawText();
        }

        private static long? ScalarLong(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out long n)) return n;
            if (e.ValueKind == JsonValueKind.String && Int64.TryParse(e.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out long s)) return s;
            throw Invalid("Invalid Policy: Invalid JSON.");
        }

        #endregion
    }
}
