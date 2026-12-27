using System.Net;
using System.Net.Http.Json;
using ControlHome.Application.Automations;
using ControlHome.Application.Common;
using ControlHome.Application.Devices;
using ControlHome.Application.Homes;
using ControlHome.Application.Notifications;
using ControlHome.Application.People;
using ControlHome.Application.Realtime;
using ControlHome.Automation;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;
using ControlHome.Domain.Devices;
using ControlHome.Domain.Homes;
using ControlHome.Infrastructure.Devices;
using ControlHome.Infrastructure.Homes;
using ControlHome.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ControlHome.Api.IntegrationTests.Devices;

/// <summary>Who is at home, who may know it, and what may start because of it. "member" is the person with the phone.</summary>
[Collection(DevicesCollection.Name)]
public sealed class PeopleTests(DevicesApiFactory factory) : AutomationsTestBase(factory)
{
    private const string PhonesConfig = """{"preset":"phones"}""";

    [Fact]
    public async Task Only_the_person_switches_tracking_and_sharing_on()
    {
        var (admin, member, viewer) = await SignInAllAsync();
        var person = await AddAsync(admin, "Ana", await UserIdAsync(admin, "member"));
        (person.Tracked, person.Shared, person.State, person.CanDecide).ShouldBe((false, false, null, false));

        foreach (var (tracked, shared) in new[] { (true, false), (false, true) })
        {
            using var refused = await ShareAsync(admin, person, tracked, shared);
            await refused.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "people.only_the_person");
        }

        using (var state = await admin.PutAsJsonAsync($"/api/people/{person.Id}/state", new SetPersonStateRequest(PresenceState.Home), Ct))
        {
            await state.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "people.only_the_person");
        }

        // Private: the person sees it, the Admin only that there is somebody, the others nothing at all.
        await SetStateAsync(member, person, PresenceState.Home);
        (await FindAsync(member, person)).ShouldNotBeNull().State.ShouldBe(PresenceState.Home);
        (await FindAsync(admin, person)).ShouldNotBeNull().State.ShouldBeNull();
        (await FindAsync(viewer, person)).ShouldBeNull();
        using (var hidden = await ShareAsync(viewer, person, false, false))
        {
            await hidden.ShouldBeProblemAsync(HttpStatusCode.NotFound, "people.not_found");
        }

        await OkAsync(await ShareAsync(member, person, true, true));
        (await FindAsync(admin, person)).ShouldNotBeNull().State.ShouldBe(PresenceState.Home);
        (await FindAsync(viewer, person)).ShouldBeNull();

        // An Admin may switch it off.
        await OkAsync(await ShareAsync(admin, person, false, false));
        (await FindAsync(admin, person)).ShouldNotBeNull().State.ShouldBeNull();

        // The audit log and the logs never say where somebody was.
        var audit = await AuditEntriesAsync("people.updated");
        audit.Count.ShouldBe(2);
        audit.ShouldAllBe(a => !a.DetailsJson!.Contains("home", StringComparison.OrdinalIgnoreCase));
        Factory.Logs.Events.ShouldAllBe(e => !e.Contains("Ana", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_person_without_an_account_is_managed_by_the_admins()
    {
        var (admin, member, _) = await SignInAllAsync();
        var child = await AddAsync(admin, "Bia", null);
        await SetStateAsync(admin, child, PresenceState.Away);
        (await FindAsync(member, child)).ShouldBeNull();
        await OkAsync(await ShareAsync(admin, child, false, true));
        var seen = (await FindAsync(member, child)).ShouldNotBeNull();
        (seen.State, seen.CanDecide, seen.EndpointIds).ShouldBe((PresenceState.Away, false, null));
        using var refused = await ShareAsync(member, child, false, false);
        await refused.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "people.only_the_person");
    }

    [Fact]
    public async Task The_phone_of_a_person_shows_nothing_to_anybody()
    {
        var (admin, member, viewer) = await SignInAllAsync();
        var phone = await PhoneAsync(admin);
        var present = AttributeId(phone, CapabilityIds.Presence, "present");
        var here = new StateCondition(MainEndpoint(phone).Id, CapabilityIds.Presence, "present", StateValue.True);
        var byTrigger = await CreateAsync(admin, "Phone", new([new StateTrigger(MainEndpoint(phone).Id, CapabilityIds.Presence, "present")], null, [new NotifyAction("x")]));
        var byCondition = await CreateAsync(admin, "Night", new([new ModeTrigger(HomeMode.Night)], new NotCondition(here), [new NotifyAction("x")]));

        // Runs from before the phone belongs to somebody show when it was here.
        await InjectAsync(admin, present, StateValue.False);
        await WaitForRunAsync(admin, byTrigger.Id);
        await InjectAsync(admin, present, StateValue.True);
        await RecordingRealtimePublisher.WaitUntilAsync(async () => (await RunsAsync(admin, byTrigger.Id)).Count == 2, "both ran");
        await OkAsync(await admin.PutAsJsonAsync("/api/home/mode", new SetHomeModeRequest(HomeMode.Night), Ct));
        (await WaitForRunAsync(viewer, byCondition.Id)).Status.ShouldBe(AutomationRunStatuses.ConditionsNotMet);
        var person = await AddAsync(admin, "Ana", await UserIdAsync(admin, "member"), phone);
        Factory.Realtime.Clear();

        await InjectAsync(admin, present, StateValue.False);
        await ReportAsync(admin, phone, "Offline");
        await ReportAsync(admin, phone, "Online");
        await Task.Delay(300, Ct);

        foreach (var client in new[] { admin, member, viewer })
        {
            var listed = (await client.GetFromJsonAsync<DeviceSummaryDto[]>("/api/devices", Ct))!.Single(d => d.Id == phone.Id);
            (listed.Availability, listed.LastSeenAtUtc, listed.BelongsToPerson).ShouldBe(("Unknown", null, true));
            MainEndpoint(listed).Capabilities.SelectMany(c => c.Attributes).ShouldAllBe(a => a.Value.Kind == StateValueKind.Null);
            var detail = (await client.GetFromJsonAsync<DeviceDetailDto>($"/api/devices/{phone.Id}", Ct))!;
            (detail.Availability, detail.LastSeenAtUtc).ShouldBe(("Unknown", null));
            detail.Endpoints.SelectMany(e => e.Capabilities).SelectMany(c => c.Attributes).ShouldAllBe(a => a.Value.Kind == StateValueKind.Null);
            (await StateOfAsync(client, present)).ShouldBeNull();
            using var history = await client.GetAsync($"/api/attributes/{present}/history", Ct);
            history.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        Factory.Realtime.Deltas.ShouldNotContain(d => d.Delta.AttributeId == present);
        Factory.Realtime.Messages.ShouldNotContain(m => m.Name == HomeHubMessages.AvailabilityChanged);

        // Automations use the person, not the phone.
        using (var refused = await SaveAsync(admin, "Phone 2", new([new StateTrigger(MainEndpoint(phone).Id, CapabilityIds.Presence, "present")], null, [new NotifyAction("x")])))
        {
            (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("automations.person_device");
        }

        foreach (var client in new[] { admin, member, viewer })
        {
            var rules = (await client.GetFromJsonAsync<AutomationDto[]>("/api/automations", Ct))!;
            rules.Length.ShouldBe(2);
            rules.ShouldAllBe(r => r.LastRun == null && r.Problems.Any(p => p.Code == "automations.person_device"));
            (await RunsAsync(client, byTrigger.Id)).ShouldBeEmpty();
            (await RunsAsync(client, byCondition.Id)).ShouldBeEmpty();
        }

        // An Admin cannot take the phone back to look at it, also not by way of another device.
        using (var kept = await admin.DeleteAsync($"/api/people/{person.Id}", Ct))
        {
            await kept.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "people.only_the_person");
        }

        using (var kept = await admin.PutAsJsonAsync($"/api/people/{person.Id}", new UpdatePersonRequest("Ana", [], 10), Ct))
        {
            await kept.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "people.only_the_person");
        }

        using (var kept = await admin.DeleteAsync($"/api/people/{person.Id}/devices", Ct))
        {
            await kept.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "people.only_the_person");
        }

        var other = (await admin.GetFromJsonAsync<DeviceSummaryDto[]>("/api/devices", Ct))!.Single(d => d.Name == "Phone 2");
        using (var kept = await admin.PostAsJsonAsync($"/api/devices/{phone.Id}/replace", new ReplaceDeviceRequest(other.Id), Ct))
        {
            await kept.ShouldBeProblemAsync(HttpStatusCode.Conflict, "people.device_not_replaceable");
        }

        // Once the person gives it free it is a device like any other, and the time in between is not in its history.
        (await ReleaseAsync(member, person)).EndpointIds.ShouldBeEmpty();
        using (var deleted = await admin.DeleteAsync($"/api/people/{person.Id}", Ct))
        {
            await deleted.ShouldHaveStatusAsync(HttpStatusCode.NoContent);
        }

        await WaitForStateAsync(viewer, present, StateValue.False);
    }

    [Fact]
    public async Task Arriving_counts_at_once_and_leaving_after_the_waiting_time()
    {
        var (admin, member, viewer) = await SignInAllAsync();
        var (person, present) = await AnaAsync(admin, member);
        var arrives = await CreateAsync(admin, "Welcome", new([new PresenceTrigger(PresenceEvent.Arrives, person.Id)], null, [new NotifyAction("Ana is here")]));
        var leaves = await CreateAsync(admin, "Bye", new([new PresenceTrigger(PresenceEvent.Leaves)], null, [new ModeAction(HomeMode.Away)]));

        // A short loss of the connection is not a departure.
        await InjectAsync(admin, present, StateValue.False);
        await AdvanceAsync(admin, 300);
        await InjectAsync(admin, present, StateValue.True);
        await AdvanceAsync(admin, 360);
        (await FindAsync(member, person))!.State.ShouldBe(PresenceState.Home);

        await LeaveAsync(admin, member, person, present);
        (await WaitForRunAsync(member, leaves.Id)).Status.ShouldBe(AutomationRunStatuses.Completed);
        (await viewer.GetFromJsonAsync<HomeDto>("/api/home", Ct))!.Mode.ShouldBe(HomeMode.Away);
        (await RunsAsync(member, arrives.Id)).ShouldBeEmpty();

        await InjectAsync(admin, present, StateValue.True);
        var run = await WaitForRunAsync(member, arrives.Id);
        (run.Trace.Trigger.Event, run.Trace.Trigger.PersonId, run.Trace.Trigger.ByHand).ShouldBe((PresenceEvent.Arrives, person.Id, false));

        // Viewers learn nothing: no run, no last run, no notification.
        (await RunsAsync(viewer, arrives.Id)).ShouldBeEmpty();
        (await GetAsync(viewer, arrives.Id)).LastRun.ShouldBeNull();
        (await NotificationsAsync(viewer)).ShouldBeEmpty();
        (await NotificationsAsync(admin)).ShouldHaveSingleItem().Message.ShouldBe("Ana is here");
        (await GetAsync(admin, arrives.Id)).LastRun.ShouldNotBeNull();

        // Once the person stops sharing, the past is hidden too.
        await OkAsync(await ShareAsync(member, person, true, false));
        (await RunsAsync(admin, arrives.Id)).ShouldBeEmpty();
        (await GetAsync(admin, arrives.Id)).LastRun.ShouldBeNull();
        (await GetAsync(admin, arrives.Id)).Problems.ShouldContain(p => p.Code == "automations.person_not_shared");
    }

    [Fact]
    public async Task A_silent_phone_never_makes_somebody_away()
    {
        var (admin, member, _) = await SignInAllAsync();
        var (person, present) = await AnaAsync(admin, member);
        await InjectAsync(admin, present, StateValue.False);
        await ReportAsync(admin, (await admin.GetFromJsonAsync<DeviceSummaryDto[]>("/api/devices", Ct))![0], "Offline");
        await AdvanceAsync(admin, 3600);
        await RecordingRealtimePublisher.WaitUntilAsync(async () => (await FindAsync(member, person))!.Unconfirmed, "it is not confirmed");
        await AdvanceAsync(admin, 3600);
        (await FindAsync(member, person))!.State.ShouldBe(PresenceState.Home);
    }

    [Fact]
    public async Task What_a_phone_said_before_it_was_silent_is_no_arrival_and_no_departure()
    {
        var (admin, member, _) = await SignInAllAsync();
        var (person, present) = await AnaAsync(admin, member);
        var phone = (await admin.GetFromJsonAsync<DeviceSummaryDto[]>("/api/devices", Ct))!.Single(d => d.Name == "Phone 1");
        var arrives = await CreateAsync(admin, "Welcome", new([new PresenceTrigger(PresenceEvent.Arrives, person.Id)], null, [new NotifyAction("Ana is here")]));

        // "Not present", then silence, then only "I can be reached again": nobody knows, however long it takes.
        await InjectAsync(admin, present, StateValue.False);
        await ReportAsync(admin, phone, "Offline");
        await ReportAsync(admin, phone, "Online");
        await RecordingRealtimePublisher.WaitUntilAsync(async () => (await FindAsync(member, person))!.Unconfirmed, "it is not confirmed");
        await AdvanceAsync(admin, 3600);
        (await FindAsync(member, person))!.State.ShouldBe(PresenceState.Home);

        // Away, and home again while nobody could hear the phone: true, but no arrival that starts something.
        await LeaveAsync(admin, member, person, present);
        await ReportAsync(admin, phone, "Offline");
        await ReportAsync(admin, phone, "Online");
        await RecordingRealtimePublisher.WaitUntilAsync(async () => (await FindAsync(member, person))!.Unconfirmed, "it is not confirmed");
        await InjectAsync(admin, present, StateValue.True);
        await WaitForPersonAsync(member, person, PresenceState.Home);
        await Task.Delay(300, Ct);
        (await RunsAsync(member, arrives.Id)).ShouldBeEmpty();
    }

    [Fact]
    public async Task What_a_phone_said_without_tracking_counts_for_nothing_later()
    {
        var (admin, member, _) = await SignInAllAsync();
        var phone = await PhoneAsync(admin);
        var present = AttributeId(phone, CapabilityIds.Presence, "present");
        var person = await AddAsync(admin, "Ana", await UserIdAsync(admin, "member"), phone);
        await InjectAsync(admin, present, StateValue.True);
        await InjectAsync(admin, present, StateValue.False);
        await Task.Delay(200, Ct);

        await OkAsync(await ShareAsync(member, person, true, true));
        await Task.Delay(300, Ct);
        (await FindAsync(member, person))!.State.ShouldBe(PresenceState.Unknown);
    }

    [Fact]
    public async Task The_movement_of_a_private_person_reaches_only_their_own_pages()
    {
        var (admin, member, _) = await SignInAllAsync();
        var (person, present) = await AnaAsync(admin, member, shared: false);
        var household = await CreateAsync(admin, "Bye", new([new PresenceTrigger(PresenceEvent.Leaves)], null, [new NotifyAction("Nobody is home")]));
        Factory.Realtime.Clear();
        await LeaveAsync(admin, member, person, present);
        await SetStateAsync(member, person, PresenceState.Home);

        var memberId = await UserIdAsync(admin, "member");
        var told = Factory.Realtime.Messages.Where(m => m.Name == HomeHubMessages.PeopleChanged).Select(m => (IReadOnlyList<Guid>)m.Payload!).ToList();
        told.Count.ShouldBe(2);
        told.ShouldAllBe(ids => ids.Count == 1 && ids[0] == memberId);
        Factory.Realtime.Messages.ShouldNotContain(m => m.Name == HomeHubMessages.DevicesChanged);
        (await RunsAsync(member, household.Id)).ShouldBeEmpty();

        // With sharing, a run about a movement is announced to Admins and Members only: a Viewer could time it.
        await OkAsync(await ShareAsync(member, person, true, true));
        Factory.Realtime.Clear();
        await SetStateAsync(member, person, PresenceState.Away);
        await WaitForRunAsync(member, household.Id);
        await Task.Delay(500, Ct);
        var viewerId = await UserIdAsync(admin, "viewer");
        var announced = Factory.Realtime.Messages.Where(m => m.Name == HomeHubMessages.AutomationsChanged).ToList();
        announced.ShouldNotBeEmpty();
        announced.ShouldAllBe(m => m.Payload is IReadOnlyList<Guid> && !((IReadOnlyList<Guid>)m.Payload!).Contains(viewerId));
    }

    [Fact]
    public async Task An_approved_arrival_unlocks_only_when_a_device_reports_it()
    {
        var (admin, member, _) = await SignInAllAsync();
        await CreateIntegrationAsync(admin);
        var door = DeviceOfClass(await WaitForDevicesAsync(admin, 5), DeviceClasses.Lock);
        var (person, present) = await AnaAsync(admin, member, devices: 7);
        var lockState = AttributeId(door, CapabilityIds.Lock, "lockState");
        AutomationAction unlock = new CommandAction(MainEndpoint(door).Id, CapabilityIds.Lock, "unlock");
        await SetPinAndStepUpAsync(admin, AuthTestExtensions.AdminPassword);

        // A mode opens nothing, whatever the Admin approves.
        using (var refused = await SaveAsync(admin, "Mode", new([new ModeTrigger(HomeMode.Home)], null, [unlock]), allowSafetyCritical: true))
        {
            (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("automations.mode_not_safety_critical");
        }

        // Neither as a condition, and the household is refused too: it grows when somebody starts to share.
        foreach (var (code, trigger, condition) in new (string, AutomationTrigger, AutomationCondition?)[]
        {
            ("automations.mode_not_safety_critical", new TimeTrigger("03:00"), new NotCondition(new ModeCondition(HomeMode.Away))),
            ("automations.person_required", new PresenceTrigger(PresenceEvent.Arrives), null),
            ("automations.person_required", new TimeTrigger("03:00"), new PresenceCondition(PresenceState.Home)),
        })
        {
            using var refused = await SaveAsync(admin, "Household", new([trigger], condition, [unlock]), allowSafetyCritical: true);
            (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain(code);
        }

        var automation = await ApproveAsync(admin, "Open for Ana", new([new PresenceTrigger(PresenceEvent.Arrives, person.Id)], null, [unlock]));
        await LeaveAsync(admin, member, person, present);
        await SetStateAsync(member, person, PresenceState.Home);
        var byHand = await WaitForRunAsync(member, automation.Id);
        (byHand.Status, byHand.Trace.Trigger.ByHand, byHand.Code).ShouldBe((AutomationRunStatuses.Failed, true, "automations.not_proven"));
        (await StateOfAsync(admin, lockState)).ShouldBe(StateValue.String("locked"));

        // The phone still says "away"; coming home is something new.
        await SetStateAsync(member, person, PresenceState.Away);
        await InjectAsync(admin, present, StateValue.True);
        await WaitForStateAsync(admin, lockState, StateValue.String("unlocked"));

        // Another phone could open the door: the Admin confirms it with the PIN.
        var phones = (await admin.GetFromJsonAsync<DeviceSummaryDto[]>("/api/devices", Ct))!
            .Where(d => d.Name.StartsWith("Phone ", StringComparison.Ordinal))
            .Select(d => MainEndpoint(d).Id)
            .ToList();
        using (var noPin = await admin.PutAsJsonAsync($"/api/people/{person.Id}", new UpdatePersonRequest("Ana", phones, 10), Ct))
        {
            await noPin.ShouldBeProblemAsync(HttpStatusCode.Forbidden, "safety.step_up_required");
        }

        await StepUpAsync(admin, Pin, HttpStatusCode.NoContent);
        await OkAsync(await admin.PutAsJsonAsync($"/api/people/{person.Id}", new UpdatePersonRequest("Ana", phones, 10), Ct));
        (await NotificationsAsync(member)).ShouldContain(n => n.Code == NotificationCodes.PersonDevicesChanged);
        (await FindAsync(admin, person))!.EndpointIds!.Count.ShouldBe(2);

        // Less devices open less: the person needs nobody's PIN to take them back.
        var released = await ReleaseAsync(member, person);
        (released.State, released.Tracked).ShouldBe((PresenceState.Unknown, true));
    }

    [Fact]
    public async Task A_control_that_asks_for_the_pin_follows_the_rules_of_a_door()
    {
        var (admin, member, _) = await SignInAllAsync();
        await CreateIntegrationAsync(admin);
        var relay = DeviceOfClass(await WaitForDevicesAsync(admin, 5), DeviceClasses.Outlet);
        var (person, present) = await AnaAsync(admin, member, devices: 7);
        var on = AttributeId(relay, CapabilityIds.Switch, "on");
        await SendAcceptedAsync(admin, MainEndpoint(relay).Id, CapabilityIds.Switch, "turnOff"); // The plug itself, not only what the app knows.
        await WaitForStateAsync(admin, on, StateValue.False);
        AutomationAction turnOn = new CommandAction(MainEndpoint(relay).Id, CapabilityIds.Switch, "turnOn");
        var byMode = await CreateAsync(admin, "Mode", new([new ModeTrigger(HomeMode.Night)], null, [turnOn]));

        await OkAsync(await admin.PutAsJsonAsync($"/api/endpoints/{MainEndpoint(relay).Id}/pin", new SetEndpointPinRequest(true), Ct));
        await OkAsync(await member.PutAsJsonAsync("/api/home/mode", new SetHomeModeRequest(HomeMode.Night), Ct));
        (await WaitForRunAsync(member, byMode.Id)).Code.ShouldBe("safety.not_allowed");
        await SetPinAndStepUpAsync(admin, AuthTestExtensions.AdminPassword);
        using (var refused = await SaveAsync(admin, "Mode 2", new([new ModeTrigger(HomeMode.Home)], null, [turnOn]), allowSafetyCritical: true))
        {
            (await refused.Content.ReadAsStringAsync(Ct)).ShouldContain("automations.mode_not_safety_critical");
        }

        // Approved: a phone opens it, "I am home" by hand does not.
        var arrives = await ApproveAsync(admin, "Ana", new([new PresenceTrigger(PresenceEvent.Arrives, person.Id)], null, [turnOn]));
        await LeaveAsync(admin, member, person, present);
        await SetStateAsync(member, person, PresenceState.Home);
        (await WaitForRunAsync(member, arrives.Id)).Code.ShouldBe("automations.not_proven");
        (await StateOfAsync(admin, on)).ShouldBe(StateValue.False);
        await SetStateAsync(member, person, PresenceState.Away);
        await InjectAsync(admin, present, StateValue.True);
        await WaitForStateAsync(admin, on, StateValue.True);
    }

    [Fact]
    public async Task A_silent_phone_does_not_unlock_through_a_condition()
    {
        var (admin, member, _) = await SignInAllAsync();
        await CreateIntegrationAsync(admin);
        var devices = await WaitForDevicesAsync(admin, 5);
        var (door, light) = (DeviceOfClass(devices, DeviceClasses.Lock), DeviceOfClass(devices, DeviceClasses.Light));
        var (person, present) = await AnaAsync(admin, member, devices: 7);
        var phone = (await admin.GetFromJsonAsync<DeviceSummaryDto[]>("/api/devices", Ct))!.Single(d => d.Name == "Phone 1");
        await SetPinAndStepUpAsync(admin, AuthTestExtensions.AdminPassword);
        var on = AttributeId(light, CapabilityIds.Switch, "on");
        await InjectAsync(admin, on, StateValue.False);
        var automation = await ApproveAsync(admin, "Open", new(
            [new StateTrigger(MainEndpoint(light).Id, CapabilityIds.Switch, "on", To: StateValue.True)],
            new PresenceCondition(PresenceState.Home, person.Id),
            [new CommandAction(MainEndpoint(door).Id, CapabilityIds.Lock, "unlock")]));

        await ReportAsync(admin, phone, "Offline");
        await RecordingRealtimePublisher.WaitUntilAsync(async () => (await FindAsync(member, person))!.Unconfirmed, "it is not confirmed");
        await InjectAsync(admin, on, StateValue.True);
        var refused = await WaitForRunAsync(member, automation.Id);
        (refused.Status, refused.Trace.Condition!.Presence).ShouldBe((AutomationRunStatuses.ConditionsNotMet, PresenceState.Unknown));

        await ReportAsync(admin, phone, "Online");
        await InjectAsync(admin, present, StateValue.True);
        await RecordingRealtimePublisher.WaitUntilAsync(async () => !(await FindAsync(member, person))!.Unconfirmed, "it is confirmed");
        await InjectAsync(admin, on, StateValue.False);
        await InjectAsync(admin, on, StateValue.True);
        await WaitForStateAsync(admin, AttributeId(door, CapabilityIds.Lock, "lockState"), StateValue.String("unlocked"));
    }

    [Fact]
    public async Task A_mode_that_was_saved_starts_its_automations_when_the_database_answers_again()
    {
        var (admin, _, _) = await SignInAllAsync();
        var automation = await CreateAsync(admin, "Away", new([new ModeTrigger(HomeMode.Away)], null, [new NotifyAction("x")]));
        var services = Factory.Services;
        var scopes = new FailingScopes(services.GetRequiredService<IServiceScopeFactory>());
        var home = new HomeRuntime(
            scopes,
            services.GetRequiredService<DeviceRegistry>(),
            services.GetRequiredService<StateCache>(),
            services.GetRequiredService<IRealtimePublisher>(),
            services.GetRequiredService<NotificationSender>(),
            services.GetRequiredService<RuntimeClock>(),
            new Lazy<AutomationEngine>(services.GetRequiredService<AutomationEngine>),
            NullLogger<HomeRuntime>.Instance);
        await home.StartAsync(Ct);
        try
        {
            var saved = await home.ChangeAsync(
                async _ =>
                {
                    await QueryDbAsync(db => db.Homes.ExecuteUpdateAsync(s => s.SetProperty(h => h.Mode, HomeMode.Away), Ct));
                    scopes.FailOnce = true;
                    return Result.Success();
                },
                Ct);
            saved.IsSuccess.ShouldBeTrue();
            (await WaitForRunAsync(admin, automation.Id)).Trace.Trigger.Mode.ShouldBe(HomeMode.Away);
            scopes.FailOnce.ShouldBeFalse();
        }
        finally
        {
            await home.StopAsync();
        }
    }

    /// <summary>The database does not answer once.</summary>
    private sealed class FailingScopes(IServiceScopeFactory inner) : IServiceScopeFactory
    {
        public bool FailOnce { get; set; }

        public IServiceScope CreateScope()
        {
            if (!FailOnce)
            {
                return inner.CreateScope();
            }

            FailOnce = false;
            throw new InvalidOperationException("The database does not answer.");
        }
    }

    [Fact]
    public async Task Members_set_the_mode_and_automations_react_to_it()
    {
        var (admin, member, viewer) = await SignInAllAsync();
        var automation = await CreateAsync(admin, "Night", new(
            [new ModeTrigger(HomeMode.Night)],
            new ModeCondition(HomeMode.Night),
            [new NotifyAction("Good night")]));
        using (var refused = await viewer.PutAsJsonAsync("/api/home/mode", new SetHomeModeRequest(HomeMode.Night), Ct))
        {
            refused.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        }

        using (var unknown = await member.PutAsJsonAsync("/api/home/mode", new { mode = 7 }, Ct))
        {
            unknown.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }

        await OkAsync(await member.PutAsJsonAsync("/api/home/mode", new SetHomeModeRequest(HomeMode.Night), Ct));
        (await WaitForRunAsync(viewer, automation.Id)).Status.ShouldBe(AutomationRunStatuses.Completed);

        // The same mode again is not a change.
        await OkAsync(await member.PutAsJsonAsync("/api/home/mode", new SetHomeModeRequest(HomeMode.Night), Ct));
        (await AuditEntriesAsync("home.mode_changed")).ShouldHaveSingleItem().ActorName.ShouldBe("member");
        (await RunsAsync(viewer, automation.Id)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task A_deleted_account_or_device_takes_the_link_with_it()
    {
        var (admin, member, _) = await SignInAllAsync();
        var (person, _) = await AnaAsync(admin, member);
        var integration = (await admin.GetFromJsonAsync<DeviceSummaryDto[]>("/api/devices", Ct))![0].IntegrationId;
        using (var removed = await admin.DeleteAsync($"/api/integrations/{integration}", Ct))
        {
            await removed.ShouldHaveStatusAsync(HttpStatusCode.NoContent);
        }

        (await FindAsync(member, person))!.State.ShouldBe(PresenceState.Unknown);
        (await NotificationsAsync(member)).ShouldContain(n => n.Code == NotificationCodes.PersonDevicesChanged);

        using (var removed = await admin.DeleteAsync($"/api/users/{await UserIdAsync(admin, "member")}", Ct))
        {
            await removed.ShouldHaveStatusAsync(HttpStatusCode.NoContent);
        }

        (await admin.GetFromJsonAsync<PersonDto[]>("/api/people", Ct))!.ShouldBeEmpty();
    }

    [Fact]
    public async Task Notifications_wait_for_who_was_not_online_and_repeats_are_counted()
    {
        var (admin, member, viewer) = await SignInAllAsync();
        var automation = await CreateAsync(admin, "Tell", new([new ModeTrigger()], null, [new NotifyAction("Something")]));
        for (var i = 1; i <= 3; i++)
        {
            await RunAsync(admin, automation.Id);
            var expected = i;
            await RecordingRealtimePublisher.WaitUntilAsync(async () => (await NotificationsAsync(viewer)).SingleOrDefault()?.Count == expected, "it is counted");
        }

        var received = Factory.Realtime.Messages.Select(m => m.Payload).OfType<NotificationReceivedDto>().ToList();
        received.Count.ShouldBe(9);
        received.Count(r => !r.Quiet).ShouldBe(3); // once for each account

        // Everybody has their own: reading or deleting it changes nothing for the others.
        var mine = (await NotificationsAsync(member)).ShouldHaveSingleItem();
        (await NotificationsAsync(admin)).ShouldHaveSingleItem().Id.ShouldNotBe(mine.Id);
        using (var foreign = await viewer.DeleteAsync($"/api/notifications/{mine.Id}", Ct))
        {
            await foreign.ShouldBeProblemAsync(HttpStatusCode.NotFound, "notifications.not_found");
        }

        using (var foreign = await viewer.PostAsJsonAsync("/api/notifications/read", new ReadNotificationsRequest([mine.Id]), Ct))
        {
            await foreign.ShouldHaveStatusAsync(HttpStatusCode.NoContent);
        }

        (await NotificationsAsync(member)).ShouldHaveSingleItem().ReadAtUtc.ShouldBeNull();
        using (var read = await member.PostAsJsonAsync("/api/notifications/read", new ReadNotificationsRequest([mine.Id]), Ct))
        {
            await read.ShouldHaveStatusAsync(HttpStatusCode.NoContent);
        }

        (await NotificationsAsync(member)).ShouldHaveSingleItem().ReadAtUtc.ShouldNotBeNull();

        // After reading it, the next one is a new entry.
        await RunAsync(admin, automation.Id);
        await RecordingRealtimePublisher.WaitUntilAsync(async () => (await NotificationsAsync(member)).Count == 2, "a new entry");

        // Only the ones the page names, and of those only the read ones.
        var unread = (await NotificationsAsync(member)).Single(n => n.ReadAtUtc is null);
        await ClearAsync(unread.Id);
        (await NotificationsAsync(member)).Count.ShouldBe(2);
        await ClearAsync(unread.Id, mine.Id);
        (await NotificationsAsync(member)).ShouldHaveSingleItem().Id.ShouldBe(unread.Id);
        (await NotificationsAsync(admin)).ShouldHaveSingleItem().Count.ShouldBe(4);

        async Task ClearAsync(params Guid[] ids)
        {
            using var cleared = await member.PostAsJsonAsync("/api/notifications/delete", new DeleteNotificationsRequest(ids), Ct);
            await cleared.ShouldHaveStatusAsync(HttpStatusCode.NoContent);
        }
    }

    [Fact]
    public async Task Wrong_devices_and_accounts_are_refused()
    {
        var (admin, member, _) = await SignInAllAsync();
        var (_, _) = await AnaAsync(admin, member);
        var phone = (await admin.GetFromJsonAsync<DeviceSummaryDto[]>("/api/devices", Ct))!.First(d => d.Name == "Phone 1");
        await RefusedAsync(new CreatePersonRequest("Bia", null, [MainEndpoint(phone).Id], 10), "people.device_in_use");
        await RefusedAsync(new CreatePersonRequest("Bia", null, [Guid.NewGuid()], 10), "people.device_not_usable");
        await RefusedAsync(new CreatePersonRequest("Bia", await UserIdAsync(admin, "member"), [], 10), "people.account_in_use");
        await RefusedAsync(new CreatePersonRequest("Bia", Guid.NewGuid(), [], 10), "users.not_found");

        async Task RefusedAsync(CreatePersonRequest request, string code)
        {
            using var response = await admin.PostAsJsonAsync("/api/people", request, Ct);
            await response.ShouldHaveStatusAsync(HttpStatusCode.BadRequest);
            (await response.Content.ReadAsStringAsync(Ct)).ShouldContain(code);
        }
    }

    private static async Task<DeviceSummaryDto> PhoneAsync(HttpClient admin, int devices = 2)
    {
        await CreateIntegrationAsync(admin, config: PhonesConfig);
        return (await WaitForDevicesAsync(admin, devices)).Single(d => d.Name == "Phone 1");
    }

    /// <summary>"member" as a person who is tracked by phone 1, and at home.</summary>
    private static async Task<(PersonDto Person, int Present)> AnaAsync(HttpClient admin, HttpClient member, bool shared = true, int devices = 2)
    {
        var phone = await PhoneAsync(admin, devices);
        var person = await AddAsync(admin, "Ana", await UserIdAsync(admin, "member"), phone);
        await OkAsync(await ShareAsync(member, person, true, shared));
        await WaitForPersonAsync(member, person, PresenceState.Home);
        return (person, AttributeId(phone, CapabilityIds.Presence, "present"));
    }

    private static async Task LeaveAsync(HttpClient admin, HttpClient member, PersonDto person, int present)
    {
        await InjectAsync(admin, present, StateValue.False);
        await Task.Delay(200, Ct); // The wait starts when the report was looked at.
        await AdvanceAsync(admin, 601);
        await WaitForPersonAsync(member, person, PresenceState.Away);
    }

    private static async Task<PersonDto> AddAsync(HttpClient admin, string name, Guid? userId, params DeviceSummaryDto[] phones)
    {
        using var response = await admin.PostAsJsonAsync("/api/people", new CreatePersonRequest(name, userId, [.. phones.Select(p => MainEndpoint(p).Id)], 10), Ct);
        await response.ShouldHaveStatusAsync(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<PersonDto>(Ct))!;
    }

    private static Task<HttpResponseMessage> ShareAsync(HttpClient client, PersonDto person, bool tracked, bool shared) =>
        client.PutAsJsonAsync($"/api/people/{person.Id}/sharing", new SetPersonSharingRequest(tracked, shared), Ct);

    private static async Task<PersonDto> ReleaseAsync(HttpClient client, PersonDto person)
    {
        using var response = await client.DeleteAsync($"/api/people/{person.Id}/devices", Ct);
        await response.ShouldHaveStatusAsync(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<PersonDto>(Ct))!;
    }

    private static async Task SetStateAsync(HttpClient client, PersonDto person, PresenceState state) =>
        await OkAsync(await client.PutAsJsonAsync($"/api/people/{person.Id}/state", new SetPersonStateRequest(state), Ct));

    private static async Task<PersonDto?> FindAsync(HttpClient client, PersonDto person) =>
        (await client.GetFromJsonAsync<PersonDto[]>("/api/people", Ct))!.SingleOrDefault(p => p.Id == person.Id);

    private static Task WaitForPersonAsync(HttpClient client, PersonDto person, PresenceState state) =>
        RecordingRealtimePublisher.WaitUntilAsync(async () => (await FindAsync(client, person))?.State == state, $"the person is {state}");

    private static async Task<IReadOnlyList<NotificationDto>> NotificationsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<NotificationDto[]>("/api/notifications", Ct))!;

    private static async Task ReportAsync(HttpClient client, DeviceSummaryDto device, string availability)
    {
        using var response = await client.PostAsJsonAsync($"/api/_test/devices/{device.Id}/availability", new { availability }, Ct);
        await response.ShouldHaveStatusAsync(HttpStatusCode.NoContent);
    }

    private static async Task OkAsync(HttpResponseMessage response)
    {
        using (response)
        {
            await response.ShouldHaveStatusAsync(HttpStatusCode.OK);
        }
    }
}
