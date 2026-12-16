namespace S3ServerLibrary
{
    using System;
    using System.Collections.Generic;
    using System.Collections.Specialized;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Request headers carried in the query string of a Signature Version 4 presigned URL.  Presigners such as the AWS SDK
    /// for JavaScript v3 move the x-amz-* headers of the request they sign (x-amz-meta-*, x-amz-checksum-*, x-amz-acl,
    /// x-amz-tagging, x-amz-storage-class, x-amz-copy-source, ...) into the query, where Amazon S3 reads them as the headers
    /// they stand for.
    /// </summary>
    internal static class PresignedQueryHeaders
    {
        private const string _Prefix = "x-amz-";

        // Parameters that authenticate the request or describe how its body is framed and signed.  They are read from where
        // Signature Version 4 puts them and never act as request headers.
        private static readonly HashSet<string> _NotHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "x-amz-algorithm",
            "x-amz-credential",
            "x-amz-date",
            "x-amz-expires",
            "x-amz-signedheaders",
            "x-amz-signature",
            "x-amz-security-token",
            "x-amz-content-sha256",
            "x-amz-decoded-content-length",
            "x-amz-trailer"
        };

        /// <summary>
        /// Copy the x-amz-* query parameters of a presigned URL into the request's headers.  The query is covered by the
        /// signature, so its value replaces a header of the same name the client added without signing it.  A header named in
        /// X-Amz-SignedHeaders is covered too and is left as sent.  Nothing happens for a request that is not presigned with
        /// Signature Version 4, or that has an Authorization header.
        /// </summary>
        /// <param name="rawQuery">Query string as received, with or without the leading question mark.</param>
        /// <param name="headers">Request headers, changed in place.</param>
        /// <exception cref="S3Exception">400 InvalidArgument when a value has a control character, which no header can carry.</exception>
        internal static void Apply(string rawQuery, NameValueCollection headers)
        {
            if (String.IsNullOrEmpty(rawQuery) || headers == null) return;
            if (rawQuery.IndexOf(_Prefix, StringComparison.OrdinalIgnoreCase) < 0) return;
            if (!String.IsNullOrEmpty(headers["authorization"])) return;

            bool algorithm = false;
            bool signature = false;
            HashSet<string> signed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (string part in rawQuery.TrimStart('?').Split('&'))
            {
                int equals = part.IndexOf('=');
                string name = Decode(equals < 0 ? part : part.Substring(0, equals));
                if (!name.StartsWith(_Prefix, StringComparison.OrdinalIgnoreCase)) continue;
                string value = equals < 0 ? "" : Decode(part.Substring(equals + 1));

                if (name.Equals("x-amz-algorithm", StringComparison.OrdinalIgnoreCase)) algorithm = true;
                else if (name.Equals("x-amz-signature", StringComparison.OrdinalIgnoreCase)) signature = true;
                else if (name.Equals("x-amz-signedheaders", StringComparison.OrdinalIgnoreCase)) signed.UnionWith(value.Split(';'));

                if (_NotHeaders.Contains(name)) continue;
                found[name] = found.TryGetValue(name, out string earlier) ? earlier + "," + value : value;
            }

            if (!algorithm || !signature) return;

            foreach (KeyValuePair<string, string> header in found)
            {
                if (signed.Contains(header.Key)) continue;
                if (HasControlCharacter(header.Key) || HasControlCharacter(header.Value))
                {
                    Error error = new Error(ErrorCode.InvalidArgument);
                    error.Message = "A query parameter of a presigned URL has a value that is not a valid header value.";
                    throw new S3Exception(error);
                }

                headers.Set(header.Key, header.Value);
            }
        }

        private static string Decode(string value)
        {
            try
            {
                return Uri.UnescapeDataString(value);
            }
            catch (UriFormatException)
            {
                return value;
            }
        }

        private static bool HasControlCharacter(string value)
        {
            foreach (char c in value)
            {
                if (Char.IsControl(c) && c != '\t') return true;
            }

            return false;
        }
    }
}
