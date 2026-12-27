using System.Text.Json;

namespace ControlHome.Domain.Automations;

/// <summary>
/// A safety-critical command exactly as an Admin approved it with their PIN. A scene or an automation may send only what is
/// in its list, so nothing that changes later (another device, another class, another scene) is covered by an old approval.
/// </summary>
/// <param name="Arguments">Missing and empty are the same.</param>
/// <param name="DeviceClass">The device's class at that time.</param>
public sealed record ApprovedCommand(Guid EndpointId, string CapabilityId, string Command, JsonElement? Arguments, string? DeviceClass)
{
    /// <summary>Whether <paramref name="other"/> is the same command (record equality would compare JSON by reference).</summary>
    public bool Covers(ApprovedCommand other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return EndpointId == other.EndpointId
            && string.Equals(CapabilityId, other.CapabilityId, StringComparison.Ordinal)
            && string.Equals(Command, other.Command, StringComparison.Ordinal)
            && string.Equals(DeviceClass, other.DeviceClass, StringComparison.Ordinal)
            && SameArguments(Arguments, other.Arguments);
    }

    private static bool SameArguments(JsonElement? a, JsonElement? b)
    {
        var (emptyA, emptyB) = (IsEmpty(a), IsEmpty(b));
        return emptyA || emptyB ? emptyA == emptyB : JsonElement.DeepEquals(a!.Value, b!.Value);
    }

    private static bool IsEmpty(JsonElement? arguments) =>
        arguments is not { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } given
        || (given.ValueKind == JsonValueKind.Object && !given.EnumerateObject().Any());
}
