using System.Text.Json;
using ControlHome.Domain.Devices;

namespace ControlHome.Application.Devices;

/// <summary>
/// Keeps "Ask for the safety PIN" (<see cref="Endpoint.RequiresPin"/>) on the control it was meant for when a device is
/// replaced, or when the same hardware is reported as a new device.
/// </summary>
public static class PinProtection
{
    /// <summary>The control of <paramref name="other"/> that takes the place of <paramref name="endpoint"/>: the same key, or the only one of each.</summary>
    public static Endpoint? PairOf(Endpoint endpoint, Device device, Device other)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(other);
        return other.Endpoints.SingleOrDefault(e => e.Key == endpoint.Key)
            ?? (device.Endpoints.Count == 1 && other.Endpoints.Count == 1 ? other.Endpoints[0] : null);
    }

    /// <summary>A control asks for the PIN and nothing that <paramref name="newDevice"/> still reports takes its place.</summary>
    public static bool WouldBeLost(Device oldDevice, Device newDevice)
    {
        ArgumentNullException.ThrowIfNull(oldDevice);
        return oldDevice.Endpoints.Any(e => e.RequiresPin && (PairOf(e, oldDevice, newDevice) is not { } pair || !IsReported(pair)));
    }

    /// <summary>The keys of the endpoints that can be commanded, also when they are not reported at the moment.</summary>
    public static IReadOnlySet<string> ControlsOf(Device device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return device.Endpoints.Where(IsControl).Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>
    /// Controls that a device did not have before ask for the PIN when they may be a protected one under another name: this
    /// device has a control that asks for it, or the same hardware in another integration has. With a clear counterpart there
    /// only that control asks; otherwise all the new ones do. Controls the device already had keep what the Admin chose.
    /// </summary>
    /// <param name="before">The device's <see cref="ControlsOf"/> before it was reported.</param>
    /// <param name="known">Devices with a control that asks for the PIN.</param>
    /// <returns>The controls that ask for the PIN from now on.</returns>
    public static IReadOnlyList<Endpoint> TakeOver(Device device, IReadOnlySet<string> before, IEnumerable<Device> known)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(known);
        var added = device.Endpoints.Where(e => IsControl(e) && !before.Contains(e.Key)).ToList();
        var asking = new HashSet<Endpoint>();
        if (device.Endpoints.Any(e => e.RequiresPin))
        {
            asking.UnionWith(added);
        }

        var keys = KeysOf(device);
        foreach (var twin in known.Where(d => d.IntegrationId != device.IntegrationId && KeysOf(d).Overlaps(keys)))
        {
            foreach (var endpoint in twin.Endpoints.Where(e => e.RequiresPin))
            {
                if (PairOf(endpoint, twin, device) is { } pair && IsControl(pair) && IsReported(pair))
                {
                    asking.UnionWith(added.Where(e => e == pair));
                }
                else
                {
                    asking.UnionWith(added);
                }
            }
        }

        var changed = asking.Where(e => !e.RequiresPin).ToList();
        changed.ForEach(e => e.RequiresPin = true);
        return changed;
    }

    /// <summary>It has a command that the option would add the PIN to.</summary>
    private static bool IsControl(Endpoint endpoint) =>
        endpoint.Capabilities.Any(c => EndpointCapability.ResolveDefinition(c.CapabilityId, c.GenericDefinitionJson)?.Commands.Any(x => !x.FailSafe) == true);

    private static bool IsReported(Endpoint endpoint) => endpoint.Capabilities.Any(c => !c.Retired);

    private static HashSet<string> KeysOf(Device device)
    {
        try
        {
            return [.. DeviceIdentity.HardwareKeys(JsonSerializer.Deserialize<Dictionary<string, string>>(device.ConnectionsJson) ?? [])];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
