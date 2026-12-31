using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ControlHome.Application.Automations;
using ControlHome.Application.Devices;
using ControlHome.Automation;
using ControlHome.Connectors.Abstractions;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;
using ControlHome.Domain.Devices;
using ControlHome.Infrastructure.Automations;
using ControlHome.Infrastructure.Devices;
using ControlHome.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ControlHome.Api.IntegrationTests.Devices;

/// <summary>Scenes and automations through the API, the engine, the command path and the database.</summary>
[Collection(DevicesCollection.Name)]
public sealed class AutomationTests(DevicesApiFactory factory) : DevicesTestBase(factory)
{
    [Fact]
    public async Task A_state_change_runs_the_actions_and_leaves_a_trace()
    {
        var (admin, _, viewer) = await SignInAllAsync();
        var (washer, blind) = await GadgetsAsync(admin);
        var automation = await CreateAsync(admin, "Washer done", new(
            [new StateTrigger(MainEndpoint(washer).Id, CapabilityIds.ApplianceCycle, "machineState", To: StateValue.String("finished"))],
            new StateCondition(MainEndpoint(blind).Id, CapabilityIds.Cover, "coverState", StateValue.String("closed")),
            [Open(blind), new NotifyAction("The washer is done")]));

        await InjectAsync(admin, AttributeId(washer, CapabilityIds.ApplianceCycle, "machineState"), StateValue.String("finished"));

        var run = await WaitForRunAsync(viewer, automation.Id);
        run.Status.ShouldBe(AutomationRunStatuses.Completed, JsonSerializer.Serialize(run));
        run.Trace.Trigger.Type.ShouldBe(StateTrigger.Type);
        run.Trace.Condition!.Result.ShouldBe(true);
        run.Trace.Steps.Select(s => s.Status).ShouldBe([StepStatuses.Done, StepStatuses.Done]);
        await WaitForStateAsync(viewer, AttributeId(blind, CapabilityIds.Cover, "coverState"), StateValue.String("open"));
        var notification = Factory.Realtime.Messages.Select(m => m.Payload).OfType<AutomationNotificationDto>().ShouldHaveSingleItem();
        (notification.AutomationName, notification.Message, notification.Code).ShouldBe(("Washer done", "The washer is done", null));

        // The command is in the audit log under the automation's name.
        await RecordingRealtimePublisher.WaitUntilAsync(async () => (await AuditEntriesAsync("commands.executed")).Count == 1, "audited");
        var audit = (await AuditEntriesAsync("commands.executed")).Single();
        (audit.ActorName, audit.ActorType).ShouldBe(("Washer done", ControlHome.Domain.Auditing.AuditActorType.System));
        audit.DetailsJson!.ShouldContain(automation.Id.ToString());
        (await viewer.GetFromJsonAsync<AutomationDto>($"/api/automations/{automation.Id}", Ct))!.LastRun!.Id.ShouldBe(run.Id);
    }

    [Fact]
    public async Task A_time_trigger_runs_when_the_clock_gets_there_and_only_once()
    {
        var (admin, _, viewer) = await SignInAllAsync();
        var (_, blind) = await GadgetsAsync(admin);
        var now = await ClockAsync(admin);
        var home = (await admin.GetFromJsonAsync<JsonElement>("/api/home", Ct)).GetProperty("timeZoneId").GetString()!;
        var at = TimeZoneInfo.ConvertTime(now.AddHours(2), TimeZoneInfo.FindSystemTimeZoneById(home));
        var automation = await CreateAsync(admin, "Morning", new(
            [new TimeTrigger(at.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture))],
            null,
            [Open(blind)]));
        var due = automation.NextRunAtUtc.ShouldNotBeNull();
        due.ShouldBeInRange(now.AddMinutes(110), now.AddMinutes(130));

        await AdvanceAsync(admin, (due - now).TotalSeconds + 5);

        (await WaitForRunAsync(viewer, automation.Id)).Status.ShouldBe(AutomationRunStatuses.Completed);

        // Neither a restart nor another save runs the same time again.
        var runtime = Factory.Services.GetRequiredService<AutomationRuntime>();
        await runtime.StopAsync();
        await runtime.StartAsync(Ct);
        await runtime.ReloadAsync();
        await AdvanceAsync(admin, 60);
        await Task.Delay(500, Ct);
        (await RunsAsync(viewer, automation.Id)).Count.ShouldBe(1);
        (await viewer.GetFromJsonAsync<AutomationDto>($"/api/automations/{automation.Id}", Ct))!.NextRunAtUtc!.Value
            .ShouldBeGreaterThan(due.AddHours(20));
    }

    [Fact]
    public async Task A_run_that_was_active_when_the_app_stopped_is_marked_interrupted()
    {
        var (admin, member, viewer) = await SignInAllAsync();
        await GadgetsAsync(admin);
        var automation = await CreateAsync(admin, "Slow", new([new TimeTrigger("04:00")], null, [new DelayAction(3000)]));
        var runId = await RunAsync(member, automation.Id);
        await RecordingRealtimePublisher.WaitUntilAsync(async () => (await RunsAsync(viewer, automation.Id)).Count == 1, "the run is saved");
        using (var again = await member.PostAsync($"/api/automations/{automation.Id}/run", null, Ct))
        {
            await again.ShouldBeProblemAsync(HttpStatusCode.Conflict, "automations.already_running");
        }

        var runtime = Factory.Services.GetRequiredService<AutomationRuntime>();
        await runtime.StopAsync();
        var stopped = (await RunsAsync(viewer, automation.Id)).ShouldHaveSingleItem();
        (stopped.Id, stopped.Status).ShouldBe((runId, AutomationRunStatuses.Interrupted));

        // A crash leaves "running" behind: the next start cleans it up.
        await QueryDbAsync(db => db.AutomationRuns.ExecuteUpdateAsync(
            s => s.SetProperty(r => r.Status, AutomationRunStatuses.Running).SetProperty(r => r.FinishedAtUtc, (DateTimeOffset?)null),
            Ct));
        await runtime.StartAsync(Ct);
        var cleaned = (await RunsAsync(viewer, automation.Id)).ShouldHaveSingleItem();
        cleaned.Status.ShouldBe(AutomationRunStatuses.Interrupted);
        cleaned.FinishedAtUtc.ShouldNotBeNull();
        (await AuditEntriesAsync("automations.started")).ShouldHaveSingleItem().ActorName.ShouldBe("member");
    }

    [Fact]
    public async Task Two_automations_that_trigger_each_other_are_stopped()
    {
        var (admin, _, viewer) = await SignInAllAsync();
        var (_, blind) = await GadgetsAsync(admin);
        var position = AttributeId(blind, CapabilityIds.Cover, "position");
        AutomationDefinition Bounce(int from, int to) => new(
            [new StateTrigger(MainEndpoint(blind).Id, CapabilityIds.Cover, "position", To: StateValue.Number(from))],
            null,
            [new CommandAction(MainEndpoint(blind).Id, CapabilityIds.Cover, "setPosition", Json.Of($$"""{"position":{{to}}}"""))]);
        var up = await CreateAsync(admin, "Up", Bounce(10, 20));
        var down = await CreateAsync(admin, "Down", Bounce(20, 10));

        await InjectAsync(admin, position, StateValue.Number(10));

        var refused = new List<AutomationRunDto>();
        await RecordingRealtimePublisher.WaitUntilAsync(
            async () =>
            {
                refused = [.. (await RunsAsync(viewer, up.Id)).Concat(await RunsAsync(viewer, down.Id)).Where(r => r.Status == AutomationRunStatuses.Refused)];
                return refused.Count > 0;
            },
            "a run is refused");
        refused.ShouldHaveSingleItem().Code.ShouldBe("automations.loop_detected");
        (await viewer.GetFromJsonAsync<AutomationDto[]>("/api/automations", Ct))!.ShouldAllBe(a => a.Enabled, "the loop is broken; both still work");
    }

    [Fact]
    public async Task An_automation_that_runs_too_often_is_switched_off_and_says_why()
    {
        var (admin, _, viewer) = await SignInAllAsync();
        var (_, blind) = await GadgetsAsync(admin);
        var position = AttributeId(blind, CapabilityIds.Cover, "position");
        var automation = await CreateAsync(admin, "Chatty", new(
            [new StateTrigger(MainEndpoint(blind).Id, CapabilityIds.Cover, "position")],
            null,
            [new NotifyAction("It moved")]));

        for (var i = 1; i <= AutomationEngine.MaxStartsPerWindow + 10; i++)
        {
            await InjectAsync(admin, position, StateValue.Number(i));
        }

        AutomationDto? off = null;
        await RecordingRealtimePublisher.WaitUntilAsync(
            async () => !(off = (await viewer.GetFromJsonAsync<AutomationDto>($"/api/automations/{automation.Id}", Ct))!).Enabled,
            "it is off");
        off!.DisabledReason.ShouldBe("automations.too_many_runs");
        (await AuditEntriesAsync("automations.disabled")).ShouldHaveSingleItem().DetailsJson!.ShouldContain("automations.too_many_runs");
        Factory.Realtime.Messages.Select(m => m.Payload).OfType<AutomationNotificationDto>()
            .Count(n => n.Code == "automations.too_many_runs").ShouldBe(1);

        // An Admin switches it on again.
        using var on = await admin.PutAsJsonAsync($"/api/automations/{automation.Id}/enabled", new SetAutomationEnabledRequest(true), Ct);
        await on.ShouldHaveStatusAsync(HttpStatusCode.OK);
        var again = (await on.Content.ReadFromJsonAsync<AutomationDto>(Ct))!;
        (again.Enabled, again.DisabledReason).ShouldBe((true, null));
    }

    [Fact]
    public async Task Safety_critical_actions_need_the_admins_pin_on_every_save_and_the_persons_pin_to_run()
    {
        var (admin, member, viewer) = await SignInAllAsync();
        await CreateIntegrationAsync(admin);
        var devices = await WaitForDevicesAsync(viewer, 5);
        var door = DeviceOfClass(devices, DeviceClasses.Lock);
        var definition = new AutomationDefinition(
            [new TimeTrigger("04:00")],
            null,
            [new CommandAction(MainEndpoint(door).Id, CapabilityIds.Lock, "unlock")]);

        using (var notAllowed = await SaveAsync(admin, "Unlock", definition))
        {
            await notAllowed.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation.failed");
            (await notAllowed.BodyAsync()).ToString().ShouldContain("automations.safety_permission_required");
        }

        using (var noPin = await SaveAsync(admin, "Unlock", definition, allowSafetyCritical: true))
        {
            await noPin.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "safety.step_up_required");
        }

        await SetPinAndStepUpAsync(admin, AuthTestExtensions.AdminPassword);
        using var created = await SaveAsync(admin, "Unlock", definition, allowSafetyCritical: true);
        await created.ShouldHaveStatusAsync(HttpStatusCode.Created);
        var automation = (await created.Content.ReadFromJsonAsync<AutomationDto>(Ct))!;
        (automation.AllowSafetyCritical, automation.SafetyCritical).ShouldBe((true, true));

        // The grant was used: another save needs the PIN again.
        using (var again = await admin.PutAsJsonAsync(
            $"/api/automations/{automation.Id}",
            new SaveAutomationRequest("Unlock 2", true, definition, true, automation.Version),
            Ct))
        {
            await again.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "safety.step_up_required");
        }

        // The Admin's permission does not let a Member open the door without their own PIN.
        using (var byMember = await member.PostAsync($"/api/automations/{automation.Id}/run", null, Ct))
        {
            await byMember.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "safety.step_up_required");
        }

        await SetPinAndStepUpAsync(member);
        await RunAsync(member, automation.Id);
        (await WaitForRunAsync(viewer, automation.Id)).Status.ShouldBe(AutomationRunStatuses.Completed);
        await WaitForStateAsync(viewer, AttributeId(door, CapabilityIds.Lock, "lockState"), StateValue.String("unlocked"));
        (await AuditEntriesAsync("commands.executed")).ShouldAllBe(e => !e.DetailsJson!.Contains("\"arguments\":{", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_scene_that_becomes_safety_critical_does_not_open_the_door_through_an_automation()
    {
        var (admin, member, viewer) = await SignInAllAsync();
        await CreateIntegrationAsync(admin);
        var devices = await WaitForDevicesAsync(viewer, 5);
        var door = MainEndpoint(DeviceOfClass(devices, DeviceClasses.Lock)).Id;
        var light = MainEndpoint(DeviceOfClass(devices, DeviceClasses.Light)).Id;
        var scene = await CreateSceneAsync(admin, "Arrive", new SceneCommand(light, CapabilityIds.Switch, "turnOn"));
        var automation = await CreateAsync(admin, "Arrive", new([new TimeTrigger("04:00")], null, [new SceneAction(scene.Id)]));

        await SetPinAndStepUpAsync(admin, AuthTestExtensions.AdminPassword);
        using (var unlockToo = await admin.PutAsJsonAsync(
            $"/api/scenes/{scene.Id}",
            new SaveSceneRequest("Arrive", [new(light, CapabilityIds.Switch, "turnOn"), new(door, CapabilityIds.Lock, "unlock")], true, scene.Version),
            Ct))
        {
            await unlockToo.ShouldHaveStatusAsync(HttpStatusCode.OK);
        }

        // Nobody allowed the automation to unlock: the page says so and the run fails at that step.
        var now = (await viewer.GetFromJsonAsync<AutomationDto>($"/api/automations/{automation.Id}", Ct))!;
        now.Problems.ShouldHaveSingleItem().Code.ShouldBe("automations.safety_permission_required");
        await RunAsync(admin, automation.Id);
        var run = await WaitForRunAsync(viewer, automation.Id);
        run.Status.ShouldNotBe(AutomationRunStatuses.Completed, JsonSerializer.Serialize(run));
        (await AuditEntriesAsync("commands.executed")).ShouldAllBe(e => !e.DetailsJson!.Contains("unlock", StringComparison.Ordinal));

        // Activating the scene by hand needs one PIN for all of it.
        using (var noPin = await member.PostAsync($"/api/scenes/{scene.Id}/activate", null, Ct))
        {
            await noPin.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "safety.step_up_required");
        }

        await SetPinAndStepUpAsync(member);
        using var activated = await member.PostAsync($"/api/scenes/{scene.Id}/activate", null, Ct);
        await activated.ShouldHaveStatusAsync(HttpStatusCode.OK);
        (await activated.Content.ReadFromJsonAsync<SceneActivationDto>(Ct))!.Results.Select(r => r.Succeeded).ShouldBe([true, true]);
        (await AuditEntriesAsync("scenes.activated")).ShouldHaveSingleItem().ActorName.ShouldBe("member");
    }

    [Fact]
    public async Task An_approval_does_not_cover_a_device_that_becomes_safety_critical_later()
    {
        var (admin, _, viewer) = await SignInAllAsync();
        var (_, blind) = await GadgetsAsync(admin);
        await CreateIntegrationAsync(admin);
        var door = MainEndpoint(DeviceOfClass(await WaitForDevicesAsync(viewer, 8), DeviceClasses.Lock)).Id;
        var unlock = new CommandAction(door, CapabilityIds.Lock, "unlock");
        var openBlind = new SceneCommand(MainEndpoint(blind).Id, CapabilityIds.Cover, "open");
        var scene = await CreateSceneAsync(admin, "Evening", openBlind);

        await SetPinAndStepUpAsync(admin, AuthTestExtensions.AdminPassword);
        var usesScene = await ApproveAsync(admin, "Scene", new([new TimeTrigger("04:00")], null, [unlock, new SceneAction(scene.Id)]));
        await StepUpAsync(admin, Pin, HttpStatusCode.NoContent);
        var usesBlind = await ApproveAsync(admin, "Blind", new([new TimeTrigger("04:00")], null, [unlock, Open(blind)]));

        // The connector now says that the blind is a garage door.
        await ReportClassAsync(DeviceClasses.Garage);
        (await GetAsync(viewer, usesBlind.Id)).AllowSafetyCritical.ShouldBeFalse();
        (await GetAsync(viewer, usesScene.Id)).Problems.Select(p => p.Code).ShouldContain("automations.safety_permission_required");

        // Approving the scene approves nothing for the automation that uses it.
        await StepUpAsync(admin, Pin, HttpStatusCode.NoContent);
        (await SaveSceneAsync(admin, scene, openBlind)).AllowSafetyCritical.ShouldBeTrue();
        (await GetAsync(viewer, usesScene.Id)).AllowSafetyCritical.ShouldBeFalse();
        await StepUpAsync(admin, Pin, HttpStatusCode.NoContent);
        await RunAsync(admin, usesScene.Id);
        var run = await WaitForRunAsync(viewer, usesScene.Id);
        run.Trace.Steps.Select(s => (s.Status, s.Code)).ShouldBe([(StepStatuses.Done, null), (StepStatuses.Failed, "safety.not_allowed")]);
        (await StateOfAsync(viewer, AttributeId(blind, CapabilityIds.Cover, "coverState"))).ShouldBe(StateValue.String("closed"));

        // A class that was wrong for a moment takes nothing away.
        await ReportClassAsync(DeviceClasses.Blind);
        (await GetAsync(viewer, usesBlind.Id)).AllowSafetyCritical.ShouldBeTrue();

        async Task ReportClassAsync(string deviceClass)
        {
            var (integrationId, externalId, key) = await QueryDbAsync(async db =>
            {
                var device = await db.Devices.AsNoTracking().Include(d => d.Endpoints).SingleAsync(d => d.Id == blind.Id, Ct);
                return (device.IntegrationId, device.ExternalId, device.Endpoints.Single().Key);
            });
            await Factory.Services.GetRequiredService<IDeviceInventory>().UpsertAsync(
                integrationId,
                new DiscoveredDevice(
                    externalId,
                    blind.Name,
                    deviceClass,
                    null,
                    null,
                    null,
                    null,
                    new Dictionary<string, string>(),
                    null,
                    [new DiscoveredEndpoint(key, null, [CapabilityBinding.Of(CapabilityIds.Cover)])]),
                Ct);
        }
    }

    [Fact]
    public async Task Asking_for_the_pin_on_a_control_takes_it_away_from_automations_until_an_admin_approves_them()
    {
        var (admin, member, viewer) = await SignInAllAsync();
        await CreateIntegrationAsync(admin);
        var devices = await WaitForDevicesAsync(viewer, 5);
        var relay = DeviceOfClass(devices, DeviceClasses.Outlet);
        var door = MainEndpoint(DeviceOfClass(devices, DeviceClasses.Lock)).Id;
        var on = AttributeId(relay, CapabilityIds.Switch, "on");
        await RecordingRealtimePublisher.WaitUntilAsync(async () => await StateOfAsync(viewer, on) is not null, "the relay reported its state");
        var before = (await StateOfAsync(viewer, on))!;
        var toggle = new SceneCommand(MainEndpoint(relay).Id, CapabilityIds.Switch, before.B == true ? "turnOff" : "turnOn");
        var toggleAction = new CommandAction(toggle.EndpointId, toggle.CapabilityId, toggle.Command);
        var scene = await CreateSceneAsync(admin, "Relay", toggle);
        var plain = await CreateAsync(admin, "Plain", new([new TimeTrigger("04:00")], null, [toggleAction]));
        var usesScene = await CreateAsync(admin, "Scene", new([new TimeTrigger("04:00")], null, [new SceneAction(scene.Id)]));
        // Approved for something else: that approval does not grow.
        var definition = new AutomationDefinition([new TimeTrigger("04:00")], null, [toggleAction, new CommandAction(door, CapabilityIds.Lock, "unlock")]);
        await SetPinAndStepUpAsync(admin, AuthTestExtensions.AdminPassword);
        var approved = await ApproveAsync(admin, "Approved", definition);

        using (var pin = await admin.PutAsJsonAsync($"/api/endpoints/{toggle.EndpointId}/pin", new SetEndpointPinRequest(true), Ct))
        {
            await pin.ShouldHaveStatusAsync(HttpStatusCode.OK);
        }

        foreach (var id in new[] { plain.Id, usesScene.Id, approved.Id })
        {
            var now = await GetAsync(viewer, id);
            now.AllowSafetyCritical.ShouldBeFalse();
            now.Problems.Select(p => p.Code).ShouldContain("automations.safety_permission_required");
            await StepUpAsync(admin, Pin, HttpStatusCode.NoContent);
            await RunAsync(admin, id);
            (await WaitForRunAsync(viewer, id)).Trace.Steps[0].Code.ShouldBe("safety.not_allowed");
        }

        using (var byMember = await member.PostAsync($"/api/scenes/{scene.Id}/activate", null, Ct))
        {
            // A PIN does not help either: the scene itself is not approved for this control.
            var result = (await byMember.Content.ReadFromJsonAsync<SceneActivationDto>(Ct))!.Results.ShouldHaveSingleItem();
            (result.Succeeded, result.Code).ShouldBe((false, "safety.not_allowed"));
        }

        (await StateOfAsync(viewer, on)).ShouldBe(before);

        using (var noApproval = await SaveAsync(admin, "New", new([new TimeTrigger("04:00")], null, [toggleAction])))
        {
            (await noApproval.BodyAsync()).ToString().ShouldContain("automations.safety_permission_required");
        }

        // Approved again: it runs.
        await StepUpAsync(admin, Pin, HttpStatusCode.NoContent);
        var again = await ApproveAsync(admin, "New", new([new TimeTrigger("04:00")], null, [toggleAction]));
        await StepUpAsync(admin, Pin, HttpStatusCode.NoContent);
        await RunAsync(admin, again.Id);
        (await WaitForRunAsync(viewer, again.Id)).Status.ShouldBe(AutomationRunStatuses.Completed);
        await WaitForStateAsync(viewer, on, StateValue.Bool(before.B != true));
    }

    [Fact]
    public async Task When_a_control_that_asks_for_the_pin_is_gone_the_others_need_an_approval_too()
    {
        var (admin, _, viewer) = await SignInAllAsync();
        var integration = await CreateIntegrationAsync(admin);
        await ReportAsync("l1", "l2");
        var relay = (await viewer.GetFromJsonAsync<DeviceSummaryDto[]>("/api/devices", Ct))!.Single(d => d.Name == "Gate relay");
        var (light, gate) = (relay.Endpoints.Single(e => e.Key == "l1").Id, relay.Endpoints.Single(e => e.Key == "l2").Id);
        using (var pin = await admin.PutAsJsonAsync($"/api/endpoints/{gate}/pin", new SetEndpointPinRequest(true), Ct))
        {
            await pin.ShouldHaveStatusAsync(HttpStatusCode.OK);
        }

        var definition = new AutomationDefinition([new TimeTrigger("04:00")], null, [new CommandAction(light, CapabilityIds.Switch, "turnOn")]);
        var automation = await CreateAsync(admin, "Light", definition);
        automation.Problems.ShouldBeEmpty();

        await ReportAsync("l1");
        (await GetAsync(viewer, automation.Id)).Problems.Select(p => p.Code).ShouldContain("automations.safety_permission_required");
        using (var noApproval = await SaveAsync(admin, "New", definition))
        {
            (await noApproval.BodyAsync()).ToString().ShouldContain("automations.safety_permission_required");
        }

        await ReportAsync("l1", "l2");
        (await GetAsync(viewer, automation.Id)).Problems.ShouldBeEmpty();

        Task ReportAsync(params string[] keys) => Factory.Services.GetRequiredService<IDeviceInventory>().UpsertAsync(
            integration.Id,
            new DiscoveredDevice(
                "gate-1",
                "Gate relay",
                DeviceClasses.Switch,
                null,
                null,
                null,
                null,
                new Dictionary<string, string>(),
                null,
                [.. keys.Select(k => new DiscoveredEndpoint(k, null, [CapabilityBinding.Of(CapabilityIds.Switch)]))]),
            Ct);
    }

    [Fact]
    public async Task An_approval_does_not_follow_to_another_door()
    {
        var (admin, _, viewer) = await SignInAllAsync();
        var first = await CreateIntegrationAsync(admin, config: """{"preset":"basic","seed":7}""");
        var old = DeviceOfClass(await WaitForDevicesAsync(viewer, 5), DeviceClasses.Lock);
        await CreateIntegrationAsync(admin, config: """{"preset":"basic","seed":9}""");
        var next = (await WaitForDevicesAsync(viewer, 10)).Single(d => d.IntegrationId != first.Id && d.DeviceClass == DeviceClasses.Lock);
        var oldDoor = new SceneCommand(MainEndpoint(old).Id, CapabilityIds.Lock, "unlock");
        var newDoor = oldDoor with { EndpointId = MainEndpoint(next).Id };
        var light = new SceneCommand(MainEndpoint(DeviceOfClass([.. (await WaitForDevicesAsync(viewer, 10)).Where(d => d.IntegrationId == first.Id)], DeviceClasses.Light)).Id, CapabilityIds.Switch, "turnOn");
        var scene = await CreateSceneAsync(admin, "Arrive", light);

        // Approved for one door; then the scene gets the other one too.
        await SetPinAndStepUpAsync(admin, AuthTestExtensions.AdminPassword);
        scene = await SaveSceneAsync(admin, scene, oldDoor);
        await StepUpAsync(admin, Pin, HttpStatusCode.NoContent);
        var automation = await ApproveAsync(admin, "Arrive", new([new TimeTrigger("04:00")], null, [new SceneAction(scene.Id)]));
        await StepUpAsync(admin, Pin, HttpStatusCode.NoContent);
        scene = await SaveSceneAsync(admin, scene, oldDoor, newDoor);
        (await GetAsync(viewer, automation.Id)).AllowSafetyCritical.ShouldBeFalse();
        await StepUpAsync(admin, Pin, HttpStatusCode.NoContent);
        scene = await SaveSceneAsync(admin, scene, oldDoor);
        (await GetAsync(viewer, automation.Id)).AllowSafetyCritical.ShouldBeTrue();

        // The lock is replaced: the scene names the new one, and approving the scene again does not approve the automation.
        using (var replaced = await admin.PostAsJsonAsync($"/api/devices/{old.Id}/replace", new ReplaceDeviceRequest(next.Id), Ct))
        {
            await replaced.ShouldHaveStatusAsync(HttpStatusCode.OK);
        }

        scene = (await viewer.GetFromJsonAsync<SceneDto>($"/api/scenes/{scene.Id}", Ct))!;
        (scene.Commands.Single().EndpointId, scene.AllowSafetyCritical).ShouldBe((newDoor.EndpointId, false));
        await StepUpAsync(admin, Pin, HttpStatusCode.NoContent);
        await SaveSceneAsync(admin, scene, newDoor);
        (await GetAsync(viewer, automation.Id)).AllowSafetyCritical.ShouldBeFalse();

        // By itself, at its time: the door stays locked.
        var due = (await GetAsync(viewer, automation.Id)).NextRunAtUtc!.Value;
        await AdvanceAsync(admin, (due - await ClockAsync(admin)).TotalSeconds + 5);
        (await WaitForRunAsync(viewer, automation.Id)).Trace.Steps.Single().Code.ShouldBe("safety.not_allowed");
        (await StateOfAsync(viewer, AttributeId(next, CapabilityIds.Lock, "lockState"))).ShouldNotBe(StateValue.String("unlocked"));
    }

    [Fact]
    public async Task Roles_versions_and_references_are_checked()
    {
        var (admin, member, viewer) = await SignInAllAsync();
        var (_, blind) = await GadgetsAsync(admin);
        var definition = new AutomationDefinition([new TimeTrigger("04:00")], null, [Open(blind)]);
        foreach (var client in new[] { member, viewer })
        {
            using var refused = await SaveAsync(client, "Mine", definition);
            await refused.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "auth.forbidden");
        }

        var scene = await CreateSceneAsync(admin, "Open up", new SceneCommand(MainEndpoint(blind).Id, CapabilityIds.Cover, "open"));
        var automation = await CreateAsync(admin, "Uses it", definition with { Actions = [new SceneAction(scene.Id)] });
        foreach (var path in new[] { $"/api/automations/{automation.Id}/run", $"/api/scenes/{scene.Id}/activate" })
        {
            using var byViewer = await viewer.PostAsync(path, null, Ct);
            await byViewer.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "auth.forbidden");
        }

        using (var inUse = await admin.DeleteAsync($"/api/scenes/{scene.Id}", Ct))
        {
            await inUse.ShouldBeProblemAsync(HttpStatusCode.Conflict, "scenes.in_use");
        }

        var save = new SaveAutomationRequest("Renamed", false, definition, false, automation.Version);
        using (var first = await admin.PutAsJsonAsync($"/api/automations/{automation.Id}", save, Ct))
        {
            await first.ShouldHaveStatusAsync(HttpStatusCode.OK);
            (await first.Content.ReadFromJsonAsync<AutomationDto>(Ct))!.NextRunAtUtc.ShouldBeNull("it is off");
        }

        using (var second = await admin.PutAsJsonAsync($"/api/automations/{automation.Id}", save, Ct))
        {
            await second.ShouldBeProblemAsync(HttpStatusCode.Conflict, "automations.concurrency");
        }

        using (var deleted = await admin.DeleteAsync($"/api/scenes/{scene.Id}", Ct))
        {
            await deleted.ShouldHaveStatusAsync(HttpStatusCode.NoContent);
        }

        using (var missing = await SaveAsync(admin, "Broken", definition with { Actions = [new SceneAction(scene.Id)] }))
        {
            await missing.ShouldBeProblemAsync(HttpStatusCode.BadRequest, "validation.failed");
            (await missing.BodyAsync()).GetProperty("errors").GetProperty("definition.actions[0]").ToString()
                .ShouldContain("automations.reference_missing");
        }

        using (var unknown = await viewer.GetAsync($"/api/automations/{Guid.NewGuid()}/runs", Ct))
        {
            await unknown.ShouldBeProblemAsync(HttpStatusCode.NotFound, "automations.not_found");
        }
    }

    [Fact]
    public async Task Malformed_definitions_are_refused_not_a_server_error()
    {
        var (admin, _, _) = await SignInAllAsync();
        foreach (var definition in new[]
        {
            "null",
            "{}",
            """{"triggers":null,"actions":null}""",
            """{"triggers":[null],"actions":[null]}""",
            """{"triggers":[{"type":"time","at":null}],"actions":[{"type":"notify","message":null}]}""",
            """{"triggers":[{"type":"nope"}],"actions":[]}""",
            """{"triggers":[{"type":"time","at":"25:00"}],"condition":{"type":"all","conditions":null},"actions":[{"type":"delay","seconds":-1}]}""",
            """{"triggers":[{"type":"time","at":"07:00"}],"condition":{"type":"not"},"actions":[{"type":"command"}]}""",
        })
        {
            using var response = await admin.PostAsync(
                "/api/automations",
                new StringContent($$"""{"name":"x","enabled":true,"allowSafetyCritical":false,"definition":{{definition}}}""", System.Text.Encoding.UTF8, "application/json"),
                Ct);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, definition);
        }

        using var scene = await admin.PostAsync(
            "/api/scenes",
            new StringContent("""{"name":"x","allowSafetyCritical":false,"commands":[null]}""", System.Text.Encoding.UTF8, "application/json"),
            Ct);
        await scene.ShouldHaveStatusAsync(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Replacing_a_device_moves_its_automations_and_a_removed_device_is_a_problem()
    {
        var (admin, _, viewer) = await SignInAllAsync();
        var first = await CreateIntegrationAsync(admin, config: """{"preset":"basic","seed":7}""");
        var old = DeviceOfClass(await WaitForDevicesAsync(viewer, 5), DeviceClasses.Light);
        var second = await CreateIntegrationAsync(admin, config: """{"preset":"basic","seed":9}""");
        var next = (await WaitForDevicesAsync(viewer, 10)).Single(d => d.IntegrationId != first.Id && d.DeviceClass == DeviceClasses.Light);
        var command = new SceneCommand(MainEndpoint(old).Id, CapabilityIds.Switch, "turnOn");
        var scene = await CreateSceneAsync(admin, "Light", command);
        var automation = await CreateAsync(admin, "Light", new(
            [new StateTrigger(MainEndpoint(old).Id, CapabilityIds.Switch, "on", To: StateValue.False)],
            null,
            [new CommandAction(MainEndpoint(old).Id, CapabilityIds.Switch, "turnOn")]));

        using (var replaced = await admin.PostAsJsonAsync($"/api/devices/{old.Id}/replace", new ReplaceDeviceRequest(next.Id), Ct))
        {
            await replaced.ShouldHaveStatusAsync(HttpStatusCode.OK);
        }

        var moved = (await viewer.GetFromJsonAsync<AutomationDto>($"/api/automations/{automation.Id}", Ct))!;
        moved.Problems.ShouldBeEmpty();
        moved.Definition.Triggers.ShouldHaveSingleItem().ShouldBeOfType<StateTrigger>().EndpointId.ShouldBe(MainEndpoint(next).Id);
        (await viewer.GetFromJsonAsync<SceneDto>($"/api/scenes/{scene.Id}", Ct))!.Commands.ShouldHaveSingleItem().EndpointId.ShouldBe(MainEndpoint(next).Id);

        // The engine listens to the new device.
        var on = AttributeId(next, CapabilityIds.Switch, "on");
        await InjectAsync(admin, on, StateValue.True);
        await InjectAsync(admin, on, StateValue.False);
        (await WaitForRunAsync(viewer, automation.Id)).Status.ShouldBe(AutomationRunStatuses.Completed);

        using (var removed = await admin.DeleteAsync($"/api/integrations/{second.Id}", Ct))
        {
            removed.IsSuccessStatusCode.ShouldBeTrue();
        }

        (await viewer.GetFromJsonAsync<AutomationDto>($"/api/automations/{automation.Id}", Ct))!.Problems
            .ShouldContain(p => p.Code == "automations.reference_missing");
    }

    private static CommandAction Open(DeviceSummaryDto cover) => new(MainEndpoint(cover).Id, CapabilityIds.Cover, "open");

    private static async Task<(DeviceSummaryDto Washer, DeviceSummaryDto Blind)> GadgetsAsync(HttpClient admin)
    {
        await CreateIntegrationAsync(admin, GadgetsConnectorFactory.Key, "{}");
        var devices = await WaitForDevicesAsync(admin, 3);
        return (DeviceOfClass(devices, DeviceClasses.Washer), DeviceOfClass(devices, DeviceClasses.Blind));
    }

    private static Task<HttpResponseMessage> SaveAsync(HttpClient client, string name, AutomationDefinition definition, bool allowSafetyCritical = false) =>
        client.PostAsJsonAsync("/api/automations", new SaveAutomationRequest(name, true, definition, allowSafetyCritical, null), Ct);

    private static async Task<AutomationDto> CreateAsync(HttpClient admin, string name, AutomationDefinition definition)
    {
        using var response = await SaveAsync(admin, name, definition);
        await response.ShouldHaveStatusAsync(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<AutomationDto>(Ct))!;
    }

    private static async Task<AutomationDto> ApproveAsync(HttpClient admin, string name, AutomationDefinition definition)
    {
        using var response = await SaveAsync(admin, name, definition, allowSafetyCritical: true);
        await response.ShouldHaveStatusAsync(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<AutomationDto>(Ct))!;
    }

    private static async Task<AutomationDto> GetAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<AutomationDto>($"/api/automations/{id}", Ct))!;

    /// <summary>Saves other commands into the scene, with the safety permission.</summary>
    private static async Task<SceneDto> SaveSceneAsync(HttpClient admin, SceneDto old, params SceneCommand[] commands)
    {
        using var response = await admin.PutAsJsonAsync($"/api/scenes/{old.Id}", new SaveSceneRequest(old.Name, commands, true, old.Version), Ct);
        await response.ShouldHaveStatusAsync(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<SceneDto>(Ct))!;
    }

    private static async Task<SceneDto> CreateSceneAsync(HttpClient admin, string name, params SceneCommand[] commands)
    {
        using var response = await admin.PostAsJsonAsync("/api/scenes", new SaveSceneRequest(name, commands, false, null), Ct);
        await response.ShouldHaveStatusAsync(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<SceneDto>(Ct))!;
    }

    private static async Task<Guid> RunAsync(HttpClient client, Guid id)
    {
        using var response = await client.PostAsync($"/api/automations/{id}/run", null, Ct);
        await response.ShouldHaveStatusAsync(HttpStatusCode.Accepted);
        return (await response.Content.ReadFromJsonAsync<AutomationRunAcceptedDto>(Ct))!.RunId;
    }

    private static async Task<IReadOnlyList<AutomationRunDto>> RunsAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<AutomationRunDto[]>($"/api/automations/{id}/runs", Ct))!;

    private static async Task<AutomationRunDto> WaitForRunAsync(HttpClient client, Guid id)
    {
        AutomationRunDto? run = null;
        await RecordingRealtimePublisher.WaitUntilAsync(
            async () => (run = (await RunsAsync(client, id)).FirstOrDefault(r => r.Status != AutomationRunStatuses.Running)) is not null,
            "a run has ended");
        return run!;
    }

    private static async Task InjectAsync(HttpClient client, int attributeId, StateValue value)
    {
        using var response = await client.PostAsJsonAsync($"/api/_test/devices/{attributeId}/state", new { value }, Ct);
        await response.ShouldHaveStatusAsync(HttpStatusCode.NoContent);
    }

    private static Task<DateTimeOffset> ClockAsync(HttpClient client) => AdvanceAsync(client, 0);

    private static async Task<DateTimeOffset> AdvanceAsync(HttpClient client, double seconds)
    {
        using var response = await client.PostAsJsonAsync("/api/_test/clock", new { advanceSeconds = seconds }, Ct);
        await response.ShouldHaveStatusAsync(HttpStatusCode.OK);
        return (await response.BodyAsync()).GetProperty("nowUtc").GetDateTimeOffset();
    }
}
