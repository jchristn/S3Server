namespace S3ServerLibrary.S3Objects
{
    using System.Xml.Serialization;

    /// <summary>
    /// Body of a browser-based POST upload answered with success_action_status 201.  Serialized without a namespace,
    /// as Amazon S3 sends it.
    /// </summary>
    [XmlRoot(ElementName = "PostResponse", IsNullable = true)]
    public class PostResponse
    {
        /// <summary>
        /// URL of the stored object.  Default null.
        /// </summary>
        [XmlElement(ElementName = "Location", Order = 1)]
        public string Location { get; set; } = null;

        /// <summary>
        /// Bucket name.  Default null.
        /// </summary>
        [XmlElement(ElementName = "Bucket", Order = 2)]
        public string Bucket { get; set; } = null;

        /// <summary>
        /// Object key.  Default null.
        /// </summary>
        [XmlElement(ElementName = "Key", Order = 3)]
        public string Key { get; set; } = null;

        /// <summary>
        /// Entity tag, quoted.  Default null.
        /// </summary>
        [XmlElement(ElementName = "ETag", Order = 4)]
        public string ETag { get; set; } = null;
    }
}
