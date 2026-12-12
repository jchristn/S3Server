namespace S3ServerLibrary
{
    using System;
    using System.Globalization;

    /// <summary>
    /// One condition of a browser-based POST upload policy.
    /// </summary>
    public class PostPolicyCondition
    {
        #region Public-Members

        /// <summary>
        /// Operator: "eq" (also used for the object form {"field": "value"}), "starts-with", or "content-length-range".
        /// Other operators are kept as sent.  Never null.
        /// </summary>
        public string Operator { get; set; } = "eq";

        /// <summary>
        /// Form field the condition applies to, without the leading '$' (for example "key" or "bucket").
        /// Null for content-length-range.
        /// </summary>
        public string Field { get; set; } = null;

        /// <summary>
        /// Value for eq and starts-with.  Null for content-length-range.
        /// </summary>
        public string Value { get; set; } = null;

        /// <summary>
        /// Minimum file size for content-length-range, otherwise null.
        /// </summary>
        public long? Minimum { get; set; } = null;

        /// <summary>
        /// Maximum file size for content-length-range, otherwise null.
        /// </summary>
        public long? Maximum { get; set; } = null;

        #endregion

        #region Public-Methods

        /// <summary>
        /// The condition as Amazon S3 quotes it in a failure message, for example ["starts-with", "$key", "prefix/"].
        /// </summary>
        /// <returns>String.</returns>
        public override string ToString()
        {
            if (Operator.Equals("content-length-range", StringComparison.OrdinalIgnoreCase))
                return "[\"content-length-range\", "
                    + (Minimum ?? 0).ToString(CultureInfo.InvariantCulture) + ", "
                    + (Maximum ?? 0).ToString(CultureInfo.InvariantCulture) + "]";

            return "[\"" + Operator + "\", \"$" + Field + "\", \"" + Value + "\"]";
        }

        #endregion
    }
}
