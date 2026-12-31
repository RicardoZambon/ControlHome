using System.Text.Json.Serialization;

namespace ControlHome.Domain.Homes;

/// <summary>What the home is set to. People or automations change it; presence alone never does.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HomeMode>))]
public enum HomeMode
{
    [JsonStringEnumMemberName("home")]
    Home,
    [JsonStringEnumMemberName("away")]
    Away,
    [JsonStringEnumMemberName("night")]
    Night,
    [JsonStringEnumMemberName("vacation")]
    Vacation,
}
