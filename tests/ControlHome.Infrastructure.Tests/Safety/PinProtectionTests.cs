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

        TakeOver(again, [], Relay("02:00:00:00:00:09", "main"), known).ShouldBe([key]);
        again.Endpoints[0].RequiresPin.ShouldBeTrue();
    }

    [Fact]
    public void Only_the_protected_control_asks_or_all_when_it_is_not_clear_which_one_it_is()
    {
        var known = Relay(Mac, "l1", "l2");
        known.Endpoints[1].RequiresPin = true;

        var same = Relay(Mac, "l1", "l2");
        TakeOver(same, [], known).ShouldBe(["l2"]);

        var renamed = Relay(Mac, "relay_1", "relay_2");
        TakeOver(renamed, [], known).ShouldBe(["relay_1", "relay_2"]);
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
            TakeOver(device, [], known).ShouldBeEmpty();
            device.Endpoints[0].RequiresPin.ShouldBeFalse();
        }
    }

    [Fact]
    public void A_control_that_comes_later_asks_and_what_the_admin_turned_off_stays_off()
    {
        var known = Relay(Mac, "l1", "l2");
        known.Endpoints[1].RequiresPin = true;
        var device = Relay(Mac, "l1", "l2");

        TakeOver(device, ["l1"], known).ShouldBe(["l2"]);
        device.Endpoints[1].RequiresPin = false;
        TakeOver(device, ["l1", "l2"], known).ShouldBeEmpty();
    }

    [Fact]
    public void A_new_control_of_a_device_with_a_protected_one_asks_but_a_new_sensor_does_not()
    {
        var device = Relay(null, "l1", "relay_1", "power");
        device.Endpoints[0].RequiresPin = true;
        device.Endpoints[2].Capabilities[0].CapabilityId = CapabilityIds.Presence;

        TakeOver(device, ["l1"]).ShouldBe(["relay_1"]);
        device.Endpoints[2].RequiresPin.ShouldBeFalse();
    }

    private static IEnumerable<string> TakeOver(Device device, string[] before, params Device[] known) =>
        PinProtection.TakeOver(device, before.ToHashSet(), known).Select(e => e.Key);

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
