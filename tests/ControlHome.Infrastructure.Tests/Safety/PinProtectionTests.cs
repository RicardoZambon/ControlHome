using System.Text.Json;
using ControlHome.Application.Devices;
using ControlHome.Domain.Capabilities;
using ControlHome.Domain.Devices;

namespace ControlHome.Infrastructure.Tests.Safety;

/// <summary>"Ask for the safety PIN" is never lost without a word when a device is replaced or reported again.</summary>
public sealed class PinProtectionTests
{
    private const string Mac = "02:00:00:00:00:01";

    [Fact]
    public void A_protected_control_without_a_pair_would_be_lost()
    {
        var gate = Relay(Mac, "l1", "l2");
        PinProtection.WouldBeLost(gate, Relay(Mac, "relay_1", "relay_2")).ShouldBeFalse("nothing is protected");

        gate.Endpoints[1].RequiresPin = true;
        PinProtection.WouldBeLost(gate, Relay(Mac, "relay_1", "relay_2")).ShouldBeTrue();
        PinProtection.WouldBeLost(gate, Relay(Mac, "l1")).ShouldBeTrue();
        PinProtection.WouldBeLost(gate, Relay(Mac, "l1", "l2")).ShouldBeFalse();
    }

    [Fact]
    public void The_only_control_of_each_is_a_pair_unless_the_new_one_is_not_reported_any_more()
    {
        var gate = Relay(Mac, "main");
        gate.Endpoints[0].RequiresPin = true;
        var next = Relay(Mac, "relay");
        PinProtection.WouldBeLost(gate, next).ShouldBeFalse();

        next.Endpoints[0].Capabilities[0].Retired = true;
        PinProtection.WouldBeLost(gate, next).ShouldBeTrue();
    }

    [Theory]
    [InlineData("main")]
    [InlineData("relay")]
    public void The_same_hardware_reported_again_asks_for_the_pin(string key)
    {
        var known = Relay(Mac, "main");
        known.Endpoints[0].RequiresPin = true;
        var again = Relay("02-00-00-00-00-01", key);

        PinProtection.TakeOver(again, [Relay("02:00:00:00:00:09", "main"), known]).ShouldBeTrue();
        again.Endpoints[0].RequiresPin.ShouldBeTrue();
    }

    [Fact]
    public void Only_the_protected_control_asks_or_all_when_it_is_not_clear_which_one_it_is()
    {
        var known = Relay(Mac, "l1", "l2");
        known.Endpoints[1].RequiresPin = true;

        var same = Relay(Mac, "l1", "l2");
        PinProtection.TakeOver(same, [known]);
        same.Endpoints.Select(e => e.RequiresPin).ShouldBe([false, true]);

        var renamed = Relay(Mac, "relay_1", "relay_2");
        PinProtection.TakeOver(renamed, [known]);
        renamed.Endpoints.ShouldAllBe(e => e.RequiresPin);
    }

    [Fact]
    public void Other_hardware_and_the_same_integration_change_nothing()
    {
        var known = Relay(Mac, "main");
        known.Endpoints[0].RequiresPin = true;
        var neighbour = Relay(Mac, "main");
        neighbour.IntegrationId = known.IntegrationId;

        foreach (var device in new[] { Relay("02:00:00:00:00:09", "main"), Relay(null, "main"), neighbour })
        {
            PinProtection.TakeOver(device, [known]).ShouldBeFalse();
            device.Endpoints[0].RequiresPin.ShouldBeFalse();
        }
    }

    private static Device Relay(string? mac, params string[] keys) => new()
    {
        Id = Guid.CreateVersion7(),
        IntegrationId = Guid.CreateVersion7(),
        DeviceClass = DeviceClasses.Switch,
        ConnectionsJson = mac is null ? "{}" : JsonSerializer.Serialize(new Dictionary<string, string> { ["mac"] = mac }),
        Endpoints =
        [
            .. keys.Select(key => new Endpoint
            {
                Id = Guid.CreateVersion7(),
                Key = key,
                Capabilities = [new EndpointCapability { CapabilityId = CapabilityIds.Switch }],
            }),
        ],
    };
}
