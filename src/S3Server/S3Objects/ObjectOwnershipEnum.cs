namespace S3ServerLibrary.S3Objects
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;
    using System.Xml.Serialization;

    /// <summary>
    /// Object ownership setting of a bucket's ownership controls.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ObjectOwnershipEnum
    {
        /// <summary>
        /// ACLs are disabled; the bucket owner owns every object.  Amazon S3's default for new buckets.
        /// </summary>
        [EnumMember(Value = "BucketOwnerEnforced")]
        [XmlEnum(Name = "BucketOwnerEnforced")]
        BucketOwnerEnforced,
        /// <summary>
        /// The bucket owner owns objects uploaded with the bucket-owner-full-control canned ACL.
        /// </summary>
        [EnumMember(Value = "BucketOwnerPreferred")]
        [XmlEnum(Name = "BucketOwnerPreferred")]
        BucketOwnerPreferred,
        /// <summary>
        /// The account that uploads an object owns it.
        /// </summary>
        [EnumMember(Value = "ObjectWriter")]
        [XmlEnum(Name = "ObjectWriter")]
        ObjectWriter
    }
}
