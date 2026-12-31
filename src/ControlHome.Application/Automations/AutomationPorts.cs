using ControlHome.Automation;

namespace ControlHome.Application.Automations;

/// <summary>The running automation engine (Infrastructure runs it with the device runtime).</summary>
public interface IAutomationRuntime
{
    /// <summary>
    /// Automations, or the home's place or time zone, changed: use them from now on. Call it after the change was saved. Does
    /// nothing when this process does not run automations.
    /// </summary>
    Task ReloadAsync();

    /// <summary>Runs exactly this version of an automation by hand.</summary>
    Task<ManualRunResult> RunAsync(AutomationSnapshot automation, string by, CancellationToken cancellationToken);
}

/// <summary>Hosts without a device runtime: no automation runs.</summary>
public sealed class NoAutomationRuntime : IAutomationRuntime
{
    public static NoAutomationRuntime Instance { get; } = new();

    public Task ReloadAsync() => Task.CompletedTask;

    public Task<ManualRunResult> RunAsync(AutomationSnapshot automation, string by, CancellationToken cancellationToken) =>
        Task.FromResult(new ManualRunResult(ManualRunStatus.Unavailable, Guid.Empty));
}
