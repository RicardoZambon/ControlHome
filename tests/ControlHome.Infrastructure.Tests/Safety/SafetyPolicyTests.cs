using ControlHome.Application.Security;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;
using ControlHome.Domain.Devices;
using ControlHome.Domain.Security;

namespace ControlHome.Infrastructure.Tests.Safety;

public sealed class SafetyPolicyTests
{
    private static readonly CommandPrincipal _admin = CommandPrincipal.User(Guid.CreateVersion7(), "admin", [Roles.Admin]);
    private static readonly CommandPrincipal _member = CommandPrincipal.User(Guid.CreateVersion7(), "member", [Roles.Member]);
    private static readonly CommandPrincipal _viewer = CommandPrincipal.User(Guid.CreateVersion7(), "viewer", [Roles.Viewer]);

    public static TheoryData<string, string, string?, bool> Commands => new()
    {
        // capability, command, device class, gated (safety-critical and not fail-safe)
        { CapabilityIds.Switch, "turnOn", DeviceClasses.Light, false },
        { CapabilityIds.Lock, "unlock", DeviceClasses.Lock, true },
        { CapabilityIds.Lock, "lock", DeviceClasses.Lock, false },
        { CapabilityIds.DoorOpener, "open", null, true },
        { CapabilityIds.AlarmPanel, "disarm", null, true },
        { CapabilityIds.AlarmPanel, "arm", null, false },
        { CapabilityIds.Cover, "open", DeviceClasses.Gate, true },
        { CapabilityIds.Cover, "open", DeviceClasses.Garage, true },
        { CapabilityIds.Cover, "setPosition", DeviceClasses.Gate, true },
        { CapabilityIds.Cover, "open", DeviceClasses.Door, true },
        { CapabilityIds.Cover, "setPosition", DeviceClasses.Door, true },
        { CapabilityIds.Cover, "open", "blind", false },
        { CapabilityIds.Cover, "close", DeviceClasses.Gate, false },
    };

    [Theory]
    [MemberData(nameof(Commands))]
    public void Members_and_admins_need_a_step_up_exactly_for_gated_commands(string capability, string command, string? deviceClass, bool gated)
    {
        var definition = CapabilityCatalog.Find(capability)!.FindCommand(command)!;
        var expected = gated ? SafetyDecision.StepUpRequired : SafetyDecision.Allowed;

        SafetyPolicy.IsGated(definition, deviceClass, requiresPin: false).ShouldBe(gated);
        SafetyPolicy.Evaluate(_member, definition, deviceClass, requiresPin: false).ShouldBe(expected);
        SafetyPolicy.Evaluate(_admin, definition, deviceClass, requiresPin: false).ShouldBe(expected);
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public void Viewers_never_send_commands(string capability, string command, string? deviceClass, bool gated)
    {
        _ = gated;
        var definition = CapabilityCatalog.Find(capability)!.FindCommand(command)!;

        SafetyPolicy.Evaluate(_viewer, definition, deviceClass, requiresPin: false).ShouldBe(SafetyDecision.Forbidden);
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public void System_principals_need_an_approval_of_exactly_this_gated_command(string capability, string command, string? deviceClass, bool gated)
    {
        var definition = CapabilityCatalog.Find(capability)!.FindCommand(command)!;

        SafetyPolicy.Evaluate(CommandPrincipal.System("automation:1"), definition, deviceClass, requiresPin: false)
            .ShouldBe(gated ? SafetyDecision.Forbidden : SafetyDecision.Allowed);

        var asked = new ApprovedCommand(Guid.CreateVersion7(), capability, command, null, deviceClass);
        var approved = CommandPrincipal.System("automation:1", [asked]);
        SafetyPolicy.Evaluate(approved, definition, deviceClass, requiresPin: false, asked).ShouldBe(SafetyDecision.Allowed);
        SafetyPolicy.Evaluate(approved, definition, deviceClass, requiresPin: false, asked with { EndpointId = Guid.CreateVersion7() })
            .ShouldBe(gated ? SafetyDecision.Forbidden : SafetyDecision.Allowed);
        SafetyPolicy.Evaluate(approved, definition, deviceClass, requiresPin: false).ShouldBe(gated ? SafetyDecision.Forbidden : SafetyDecision.Allowed);
    }

    [Theory]
    [InlineData(CapabilityIds.Switch, "turnOn", DeviceClasses.Switch, true)]
    [InlineData(CapabilityIds.Switch, "turnOff", DeviceClasses.Switch, true)] // which way opens a gate is not known
    [InlineData(CapabilityIds.Switch, "toggle", null, true)]
    [InlineData(CapabilityIds.Cover, "open", DeviceClasses.Blind, true)]
    [InlineData(CapabilityIds.Cover, "setPosition", DeviceClasses.Blind, true)]
    [InlineData(CapabilityIds.Cover, "open", DeviceClasses.Gate, true)]
    [InlineData(CapabilityIds.Cover, "close", DeviceClasses.Blind, false)]
    [InlineData(CapabilityIds.Cover, "stop", DeviceClasses.Blind, false)]
    [InlineData(CapabilityIds.Lock, "lock", DeviceClasses.Lock, false)]
    public void A_control_that_asks_for_the_pin_gates_all_but_the_safe_directions(string capability, string command, string? deviceClass, bool gated)
    {
        var definition = CapabilityCatalog.Find(capability)!.FindCommand(command)!;

        SafetyPolicy.Evaluate(_member, definition, deviceClass, requiresPin: true)
            .ShouldBe(gated ? SafetyDecision.StepUpRequired : SafetyDecision.Allowed);
        SafetyPolicy.Evaluate(_viewer, definition, deviceClass, requiresPin: true).ShouldBe(SafetyDecision.Forbidden);
        SafetyPolicy.Evaluate(CommandPrincipal.System("automation:1"), definition, deviceClass, requiresPin: true)
            .ShouldBe(gated ? SafetyDecision.Forbidden : SafetyDecision.Allowed);

        // An automation needs the approval of exactly this command, like for any critical one.
        var asked = new ApprovedCommand(Guid.CreateVersion7(), capability, command, null, deviceClass);
        var approved = CommandPrincipal.System("automation:1", [asked]);
        SafetyPolicy.Evaluate(approved, definition, deviceClass, requiresPin: true, asked).ShouldBe(SafetyDecision.Allowed);
        SafetyPolicy.Evaluate(approved, definition, deviceClass, requiresPin: true, asked with { EndpointId = Guid.CreateVersion7() })
            .ShouldBe(gated ? SafetyDecision.Forbidden : SafetyDecision.Allowed);
    }
}
