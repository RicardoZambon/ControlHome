using System.Net;
using System.Net.Http.Json;
using ControlHome.Application.Automations;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;

namespace ControlHome.Api.IntegrationTests.Devices;

/// <summary>Helpers for tests that save automations, change values and move the clock.</summary>
public abstract class AutomationsTestBase(DevicesApiFactory factory) : DevicesTestBase(factory)
{
    protected static Task<HttpResponseMessage> SaveAsync(HttpClient client, string name, AutomationDefinition definition, bool allowSafetyCritical = false) =>
        client.PostAsJsonAsync("/api/automations", new SaveAutomationRequest(name, true, definition, allowSafetyCritical, null), Ct);

    protected static async Task<AutomationDto> CreateAsync(HttpClient admin, string name, AutomationDefinition definition)
    {
        using var response = await SaveAsync(admin, name, definition);
        await response.ShouldHaveStatusAsync(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<AutomationDto>(Ct))!;
    }

    protected static async Task<AutomationDto> ApproveAsync(HttpClient admin, string name, AutomationDefinition definition)
    {
        using var response = await SaveAsync(admin, name, definition, allowSafetyCritical: true);
        await response.ShouldHaveStatusAsync(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<AutomationDto>(Ct))!;
    }

    protected static async Task<AutomationDto> GetAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<AutomationDto>($"/api/automations/{id}", Ct))!;

    /// <summary>Saves other commands into the scene, with the safety permission.</summary>
    protected static async Task<SceneDto> SaveSceneAsync(HttpClient admin, SceneDto old, params SceneCommand[] commands)
    {
        using var response = await admin.PutAsJsonAsync($"/api/scenes/{old.Id}", new SaveSceneRequest(old.Name, commands, true, old.Version), Ct);
        await response.ShouldHaveStatusAsync(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<SceneDto>(Ct))!;
    }

    protected static async Task<SceneDto> CreateSceneAsync(HttpClient admin, string name, params SceneCommand[] commands)
    {
        using var response = await admin.PostAsJsonAsync("/api/scenes", new SaveSceneRequest(name, commands, false, null), Ct);
        await response.ShouldHaveStatusAsync(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<SceneDto>(Ct))!;
    }

    protected static async Task<Guid> RunAsync(HttpClient client, Guid id)
    {
        using var response = await client.PostAsync($"/api/automations/{id}/run", null, Ct);
        await response.ShouldHaveStatusAsync(HttpStatusCode.Accepted);
        return (await response.Content.ReadFromJsonAsync<AutomationRunAcceptedDto>(Ct))!.RunId;
    }

    protected static async Task<IReadOnlyList<AutomationRunDto>> RunsAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<AutomationRunDto[]>($"/api/automations/{id}/runs", Ct))!;

    protected static async Task<AutomationRunDto> WaitForRunAsync(HttpClient client, Guid id)
    {
        AutomationRunDto? run = null;
        await RecordingRealtimePublisher.WaitUntilAsync(
            async () => (run = (await RunsAsync(client, id)).FirstOrDefault(r => r.Status != AutomationRunStatuses.Running)) is not null,
            "a run has ended");
        return run!;
    }

    protected static async Task InjectAsync(HttpClient client, int attributeId, StateValue value)
    {
        using var response = await client.PostAsJsonAsync($"/api/_test/devices/{attributeId}/state", new { value }, Ct);
        await response.ShouldHaveStatusAsync(HttpStatusCode.NoContent);
    }

    protected static Task<DateTimeOffset> ClockAsync(HttpClient client) => AdvanceAsync(client, 0);

    protected static async Task<DateTimeOffset> AdvanceAsync(HttpClient client, double seconds)
    {
        using var response = await client.PostAsJsonAsync("/api/_test/clock", new { advanceSeconds = seconds }, Ct);
        await response.ShouldHaveStatusAsync(HttpStatusCode.OK);
        return (await response.BodyAsync()).GetProperty("nowUtc").GetDateTimeOffset();
    }
}
