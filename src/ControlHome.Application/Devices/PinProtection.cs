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

    /// <summary>
    /// A device seen for the first time is hardware that another integration already has: its controls ask for the PIN like
    /// that one's. When it is not clear which control is the protected one, all of them ask.
    /// </summary>
    /// <returns>Whether a control asks for the PIN now.</returns>
    public static bool TakeOver(Device created, IEnumerable<Device> known)
    {
        ArgumentNullException.ThrowIfNull(created);
        ArgumentNullException.ThrowIfNull(known);
        var keys = KeysOf(created);
        var changed = false;
        foreach (var twin in known.Where(d => d.IntegrationId != created.IntegrationId && KeysOf(d).Overlaps(keys)))
        {
            foreach (var endpoint in twin.Endpoints.Where(e => e.RequiresPin))
            {
                foreach (var target in PairOf(endpoint, twin, created) is { } pair ? [pair] : created.Endpoints)
                {
                    target.RequiresPin = true;
                    changed = true;
                }
            }
        }

        return changed;
    }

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
