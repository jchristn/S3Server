namespace S3ServerLibrary
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Specialized;
    using System.IO;
    using System.Linq;
    using System.Text;
    using System.Text.Json;
    using System.Text.Json.Serialization;
    using System.Xml;
    using System.Xml.Serialization;
    using S3ServerLibrary.S3Objects;

    /// <summary>
    /// Serialization helper.
    /// Thread-safe; serializers are cached per type in concurrent dictionaries.
    /// </summary>
    public static class SerializationHelper
    {
        #region Public-Members

        /// <summary>
        /// XML namespace Amazon S3 uses for response bodies: http://s3.amazonaws.com/doc/2006-03-01/.
        /// </summary>
        public const string S3XmlNamespace = "http://s3.amazonaws.com/doc/2006-03-01/";

        /// <summary>
        /// XML namespace Amazon S3 uses for bucket logging bodies (BucketLoggingStatus): http://doc.s3.amazonaws.com/2006-03-01.
        /// </summary>
        public const string S3LoggingXmlNamespace = "http://doc.s3.amazonaws.com/2006-03-01";

        #endregion

        #region Private-Members

        private static ExceptionConverter<Exception> _ExceptionConverter = new ExceptionConverter<Exception>();
        private static NameValueCollectionConverter _NameValueCollectionConverter = new NameValueCollectionConverter();
        private static JsonStringEnumConverter _StringEnumConverter = new JsonStringEnumConverter();
        private static ConcurrentDictionary<Type, XmlSerializer> _DeserializerCache = new ConcurrentDictionary<Type, XmlSerializer>();
        private static ConcurrentDictionary<Type, XmlSerializer> _SerializerCache = new ConcurrentDictionary<Type, XmlSerializer>();
        private static ConcurrentDictionary<Type, XmlSerializer> _NamespacedSerializerCache = new ConcurrentDictionary<Type, XmlSerializer>();
        private static string _ByteOrderMarkUtf8 = Encoding.UTF8.GetString(Encoding.UTF8.GetPreamble());

        #endregion

        #region Public-Methods

        /// <summary>
        /// Copy an object.
        /// </summary>
        /// <typeparam name="T">Type.</typeparam>
        /// <param name="source">Source object.</param>
        /// <returns>Copy.</returns>
        public static T CopyObject<T>(T source)
        {
            if (source == null) return default(T);

            string json = SerializeJson(source, false);
            try
            {
                return DeserializeJson<T>(json);
            }
            catch (Exception)
            {
                return default(T);
            }
        }

        /// <summary>
        /// Serialize JSON.
        /// </summary>
        /// <param name="obj">Object.</param>
        /// <param name="pretty">Pretty print.</param>
        /// <returns>JSON string.</returns>
        public static string SerializeJson(object obj, bool pretty = true)
        {
            if (obj == null) return null;

            JsonSerializerOptions options = new JsonSerializerOptions();
            options.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;

            // see https://github.com/dotnet/runtime/issues/43026
            options.Converters.Add(_ExceptionConverter);
            options.Converters.Add(_NameValueCollectionConverter);
            options.Converters.Add(_StringEnumConverter);

            if (!pretty)
            {
                options.WriteIndented = false;
                return JsonSerializer.Serialize(obj, options);
            }
            else
            {
                options.WriteIndented = true;
                return JsonSerializer.Serialize(obj, options);
            }
        }

        /// <summary>
        /// Deserialize JSON. 
        /// </summary>
        /// <typeparam name="T">Type.</typeparam>
        /// <param name="json">JSON string.</param>
        /// <returns>Instance.</returns>
        public static T DeserializeJson<T>(string json)
        {
            JsonSerializerOptions options = new JsonSerializerOptions();
            options.AllowTrailingCommas = true;
            options.ReadCommentHandling = JsonCommentHandling.Skip;

            options.Converters.Add(_ExceptionConverter);
            options.Converters.Add(_NameValueCollectionConverter);
            options.Converters.Add(_StringEnumConverter);
            return JsonSerializer.Deserialize<T>(json, options);
        }

        /// <summary>
        /// Deserialize XML.
        /// </summary>
        /// <typeparam name="T">Type.</typeparam>
        /// <param name="bytes">XML data.</param>
        /// <returns>Instance.</returns>
        public static T DeserializeXml<T>(byte[] bytes) where T : class
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            return DeserializeXml<T>(Encoding.UTF8.GetString(bytes));
        }

        /// <summary>
        /// Deserialize XML.
        /// </summary>
        /// <typeparam name="T">Type.</typeparam>
        /// <param name="xml">XML string.</param>
        /// <returns>Instance.</returns>
        public static T DeserializeXml<T>(string xml) where T : class
        {
            if (String.IsNullOrEmpty(xml)) throw new ArgumentNullException(nameof(xml));

            using (TelemetryStage stage = RequestTelemetry.StartCurrentStage(S3ServerTelemetryNames.StageDeserialize))
            {
                try
                {
                    return DeserializeXmlCore<T>(xml);
                }
                catch (Exception e) when (TelemetryStage.Fail(stage, e))
                {
                    throw;
                }
            }
        }

        /// <summary>
        /// Serialize XML.
        /// Every element is placed in the Amazon S3 namespace (S3XmlNamespace), as Amazon S3 does for response bodies,
        /// with two exceptions that also match Amazon S3: a root Error is serialized with no namespace, and a root
        /// BucketLoggingStatus uses S3LoggingXmlNamespace.  Nested types (including an Error inside a DeleteResult)
        /// inherit the root namespace.
        /// </summary>
        /// <param name="obj">Object.  Cannot be null.</param>
        /// <param name="pretty">Pretty print.  Default is false.</param>
        /// <returns>XML string.</returns>
        /// <exception cref="ArgumentNullException">Thrown if obj is null.</exception>
        public static string SerializeXml(object obj, bool pretty = false)
        {
            return SerializeXml(obj, pretty, false);
        }

        #endregion

        #region Internal-Methods

        internal static string SerializeXml(object obj, bool pretty, bool urlEncodeListingValues)
        {
            if (obj == null) throw new ArgumentNullException(nameof(obj));

            using (TelemetryStage stage = RequestTelemetry.StartCurrentStage(S3ServerTelemetryNames.StageSerialize))
            {
                try
                {
                    return SerializeXmlCore(obj, pretty, urlEncodeListingValues);
                }
                catch (Exception e) when (TelemetryStage.Fail(stage, e))
                {
                    throw;
                }
            }
        }

        #endregion

        #region Private-Methods

        private static T DeserializeXmlCore<T>(string xml) where T : class
        {
            // remove preamble if exists
            if (xml.StartsWith(_ByteOrderMarkUtf8, StringComparison.Ordinal))
            {
                xml = xml.TrimStart(_ByteOrderMarkUtf8.ToCharArray());
            }

            // Try deserialization with no namespace first, for clients that send bare XML.
            try
            {
                XmlSerializer xmls = _SerializerCache.GetOrAdd(typeof(T), t => new XmlSerializer(t));
                using (MemoryStream ms = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
                {
                    return (T)xmls.Deserialize(ms);
                }
            }
            catch (InvalidOperationException)
            {
                // Fall through to namespace-aware deserialization using the S3 namespace.
            }

            // Try the S3 namespace, which is what SerializeXml emits and what the AWS SDKs send.
            // This path honors xsi:nil, which the namespace-agnostic fallback below cannot.
            try
            {
                XmlSerializer xmls = _NamespacedSerializerCache.GetOrAdd(typeof(T), t => new XmlSerializer(t, GetXmlNamespace(t)));

                // Preserve whitespace-only element content (for example an S3 Select RecordDelimiter of a newline),
                // matching the namespace-agnostic fallback.
                XmlReaderSettings readerSettings = new XmlReaderSettings();
                readerSettings.IgnoreWhitespace = false;
                readerSettings.DtdProcessing = DtdProcessing.Prohibit;

                using (StringReader stringReader = new StringReader(xml))
                using (XmlReader reader = XmlReader.Create(stringReader, readerSettings))
                {
                    return (T)xmls.Deserialize(reader);
                }
            }
            catch (InvalidOperationException)
            {
                // Fall through to namespace-agnostic deserialization for clients
                // that send XML in some other namespace or a mix of namespaces.
            }

            // Fallback: namespace-agnostic deserialization
            T obj = null;

            using (TextReader textReader = new StringReader(xml))
            {
#pragma warning disable CS0618 // XmlTextReader is needed for Namespaces=false (namespace-agnostic deserialization)
                using (XmlTextReader reader = new XmlTextReader(textReader))
                {
                    reader.Namespaces = false;
                    reader.DtdProcessing = DtdProcessing.Prohibit;
                    XmlSerializer serializer = GetNamespaceAgnosticSerializer(typeof(T));
                    obj = (T)serializer.Deserialize(reader);
                }
#pragma warning restore CS0618
            }

            return obj;
        }

        private static string SerializeXmlCore(object obj, bool pretty, bool urlEncodeListingValues)
        {
            string defaultNamespace = GetXmlNamespace(obj.GetType());
            XmlSerializer xmlSerializer = _NamespacedSerializerCache.GetOrAdd(obj.GetType(), t => new XmlSerializer(t, GetXmlNamespace(t)));

            using (MemoryStream stream = new MemoryStream())
            {
                XmlWriterSettings settings = new XmlWriterSettings();
                settings.Encoding = Encoding.UTF8;
                settings.NewLineChars = Environment.NewLine;
                settings.ConformanceLevel = ConformanceLevel.Document;
                if (pretty) settings.Indent = true;

                using (XmlWriter writer = XmlWriter.Create(stream, settings))
                {
                    XmlSerializerNamespaces ns = new XmlSerializerNamespaces();
                    ns.Add("", defaultNamespace);
                    xmlSerializer.Serialize(new XmlWriterExtended(writer, urlEncodeListingValues), obj, ns);
                    byte[] bytes = stream.ToArray();
                    string ret = Encoding.UTF8.GetString(bytes, 0, bytes.Length);

                    // remove preamble if exists
                    if (ret.StartsWith(_ByteOrderMarkUtf8, StringComparison.Ordinal))
                    {
                        ret = ret.TrimStart(_ByteOrderMarkUtf8.ToCharArray());
                    }

                    return ret;
                }
            }
        }

        private class ExceptionConverter<TExceptionType> : JsonConverter<TExceptionType>
        {
            public override bool CanConvert(Type typeToConvert)
            {
                return typeof(Exception).IsAssignableFrom(typeToConvert);
            }

            public override TExceptionType Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                throw new NotSupportedException("Deserializing exceptions is not allowed");
            }

            public override void Write(Utf8JsonWriter writer, TExceptionType value, JsonSerializerOptions options)
            {
                var serializableProperties = value.GetType()
                    .GetProperties()
                    .Select(uu => new { uu.Name, Value = uu.GetValue(value) })
                    .Where(uu => uu.Name != nameof(Exception.TargetSite));

#pragma warning disable SYSLIB0020
                if (options?.IgnoreNullValues == true
                    || options.DefaultIgnoreCondition == JsonIgnoreCondition.WhenWritingNull)
                {
                    serializableProperties = serializableProperties.Where(uu => uu.Value != null);
                }
#pragma warning restore SYSLIB0020

                var propList = serializableProperties.ToList();

                if (propList.Count == 0)
                {
                    // Nothing to write
                    return;
                }

                writer.WriteStartObject();

                foreach (var prop in propList)
                {
                    writer.WritePropertyName(prop.Name);
                    JsonSerializer.Serialize(writer, prop.Value, options);
                }

                writer.WriteEndObject();
            }
        }

        private static string GetXmlNamespace(Type type)
        {
            if (type == typeof(Error)) return "";
            if (type == typeof(PostResponse)) return "";
            if (type == typeof(BucketLoggingStatus)) return S3LoggingXmlNamespace;
            return S3XmlNamespace;
        }

        private static XmlSerializer GetNamespaceAgnosticSerializer(Type type)
        {
            return _DeserializerCache.GetOrAdd(type, t =>
            {
                XmlRootAttribute existingRoot = (XmlRootAttribute)Attribute.GetCustomAttribute(t, typeof(XmlRootAttribute));
                if (existingRoot != null && !String.IsNullOrEmpty(existingRoot.Namespace))
                {
                    XmlRootAttribute overrideRoot = new XmlRootAttribute(existingRoot.ElementName);
                    overrideRoot.IsNullable = existingRoot.IsNullable;
                    return new XmlSerializer(t, overrideRoot);
                }
                return new XmlSerializer(t);
            });
        }

        private class NameValueCollectionConverter : JsonConverter<NameValueCollection>
        {
            public override NameValueCollection Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => throw new NotImplementedException();

            public override void Write(Utf8JsonWriter writer, NameValueCollection value, JsonSerializerOptions options)
            {
                var val = value.Keys.Cast<string>()
                    .ToDictionary(k => k, k => string.Join(", ", value.GetValues(k)));
                System.Text.Json.JsonSerializer.Serialize(writer, val);
            }
        }

        #endregion
    }
}
