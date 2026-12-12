namespace S3ServerLibrary
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// The subresources (querystring parameters that name an operation) Amazon S3 defines for buckets and objects,
    /// with the HTTP methods Amazon S3 accepts on each, so a request naming one S3Server does not route is never handled
    /// as the plain bucket or object operation (for example DELETE /bucket?cors as DeleteBucket).
    /// Thread-safe: the tables are read-only after initialization.
    /// </summary>
    internal static class S3Subresources
    {
        #region Internal-Members

        /// <summary>
        /// Bucket subresources and the methods Amazon S3 accepts on each.
        /// </summary>
        internal static readonly Dictionary<string, string[]> Bucket = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            { "accelerate", new[] { "GET", "PUT" } },
            { "acl", new[] { "GET", "PUT" } },
            { "analytics", new[] { "GET", "PUT", "DELETE" } },
            { "cors", new[] { "GET", "PUT", "DELETE" } },
            { "delete", new[] { "POST" } },
            { "encryption", new[] { "GET", "PUT", "DELETE" } },
            { "intelligent-tiering", new[] { "GET", "PUT", "DELETE" } },
            { "inventory", new[] { "GET", "PUT", "DELETE" } },
            { "lifecycle", new[] { "GET", "PUT", "DELETE" } },
            { "location", new[] { "GET" } },
            { "logging", new[] { "GET", "PUT" } },
            { "metadataConfiguration", new[] { "GET", "POST", "DELETE" } },
            { "metadataTable", new[] { "GET", "POST", "DELETE" } },
            { "metrics", new[] { "GET", "PUT", "DELETE" } },
            { "notification", new[] { "GET", "PUT" } },
            { "object-lock", new[] { "GET", "PUT" } },
            { "ownershipControls", new[] { "GET", "PUT", "DELETE" } },
            { "policy", new[] { "GET", "PUT", "DELETE" } },
            { "policyStatus", new[] { "GET" } },
            { "publicAccessBlock", new[] { "GET", "PUT", "DELETE" } },
            { "replication", new[] { "GET", "PUT", "DELETE" } },
            { "requestPayment", new[] { "GET", "PUT" } },
            { "session", new[] { "GET" } },
            { "tagging", new[] { "GET", "PUT", "DELETE" } },
            { "torrent", new string[0] },
            { "uploads", new[] { "GET" } },
            { "versioning", new[] { "GET", "PUT" } },
            { "versions", new[] { "GET" } },
            { "website", new[] { "GET", "PUT", "DELETE" } }
        };

        /// <summary>
        /// Object subresources and the methods Amazon S3 accepts on each.
        /// </summary>
        internal static readonly Dictionary<string, string[]> Object = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            { "acl", new[] { "GET", "PUT" } },
            { "attributes", new[] { "GET" } },
            { "legal-hold", new[] { "GET", "PUT" } },
            { "renameObject", new[] { "PUT" } },
            { "restore", new[] { "POST" } },
            { "retention", new[] { "GET", "PUT" } },
            { "select", new[] { "POST" } },
            { "tagging", new[] { "GET", "PUT", "DELETE" } },
            { "torrent", new[] { "GET" } },
            { "uploads", new[] { "POST" } }
        };

        /// <summary>
        /// The ResourceType Amazon S3 names in a 405 MethodNotAllowed error, where recorded.
        /// </summary>
        internal static readonly Dictionary<string, string> ResourceTypes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "cors", "CORS" },
            { "delete", "MULTI_OBJECT_DELETE" },
            { "legal-hold", "OBJECT_LOCK_LEGALHOLD" },
            { "location", "LOCATION" },
            { "logging", "LOGGING_STATUS" },
            { "restore", "RESTORE" },
            { "retention", "OBJECT_LOCK_RETENTION" },
            { "torrent", "TORRENT" },
            { "uploads", "UPLOADS" },
            { "versioning", "VERSIONING" },
            { "versions", "BUCKETVERSIONS" }
        };

        #endregion

        #region Internal-Methods

        /// <summary>
        /// Find the first subresource of the table named in the querystring.
        /// </summary>
        /// <param name="table">Bucket or Object.</param>
        /// <param name="exists">Returns true when the querystring contains the parameter.</param>
        /// <returns>Subresource name, or null.</returns>
        internal static string Find(Dictionary<string, string[]> table, Func<string, bool> exists)
        {
            if (table == null || exists == null) return null;

            foreach (string name in table.Keys)
            {
                if (exists(name)) return name;
            }

            return null;
        }

        /// <summary>
        /// Determine whether Amazon S3 accepts the method on the subresource.
        /// </summary>
        /// <param name="table">Bucket or Object.</param>
        /// <param name="subresource">Subresource name.</param>
        /// <param name="method">HTTP method.</param>
        /// <returns>True if accepted.</returns>
        internal static bool Accepts(Dictionary<string, string[]> table, string subresource, string method)
        {
            if (table == null || subresource == null || method == null) return false;
            if (!table.TryGetValue(subresource, out string[] methods)) return false;
            return Array.IndexOf(methods, method.ToUpperInvariant()) >= 0;
        }

        #endregion
    }
}
