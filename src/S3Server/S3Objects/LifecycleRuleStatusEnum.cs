namespace S3ServerLibrary.S3Objects
{
    using System.Runtime.Serialization;
    using System.Text.Json.Serialization;
    using System.Xml.Serialization;

    /// <summary>
    /// Status of a bucket lifecycle rule.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum LifecycleRuleStatusEnum
    {
        /// <summary>
        /// The rule is applied.
        /// </summary>
        [EnumMember(Value = "Enabled")]
        [XmlEnum(Name = "Enabled")]
        Enabled,
        /// <summary>
        /// The rule is kept but not applied.
        /// </summary>
        [EnumMember(Value = "Disabled")]
        [XmlEnum(Name = "Disabled")]
        Disabled
    }
}
