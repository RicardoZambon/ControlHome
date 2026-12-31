using ControlHome.Application.Abstractions;
using ControlHome.Application.Automations;
using ControlHome.Application.Devices;
using ControlHome.Application.Notifications;
using ControlHome.Application.People;
using ControlHome.Application.Realtime;
using ControlHome.Automation;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Devices;
using ControlHome.Infrastructure.Devices;
using ControlHome.Infrastructure.Homes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace ControlHome.Infrastructure.Automations;

/// <summary>
/// The automation engine as part of the device runtime: it runs only in the process that holds the runtime lease, on the
/// runtime clock.
/// </summary>
public sealed class AutomationRuntime(AutomationEngine engine, AutomationStore store, IServiceScopeFactory scopes, RuntimeClock clock) : IAutomationRuntime
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using (var scope = scopes.CreateAsyncScope())
        {
            // Runs that were active when the app stopped (or crashed) do not continue.
            DateTimeOffset? now = clock.Time.GetUtcNow();
            await scope.ServiceProvider.GetRequiredService<IControlHomeDb>().AutomationRuns
                .Where(r => r.Status == AutomationRunStatuses.Running)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(r => r.Status, AutomationRunStatuses.Interrupted).SetProperty(r => r.FinishedAtUtc, now),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        store.Start();
        await engine.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Stops the runs and saves how they ended.</summary>
    public async Task StopAsync()
    {
        await engine.StopAsync().ConfigureAwait(false);
        await store.StopAsync().ConfigureAwait(false);
    }

    /// <summary>Forgets everything (test reset, before the database is emptied).</summary>
    public async Task ClearAsync()
    {
        await engine.ClearAsync().ConfigureAwait(false);
        await store.ClearAsync().ConfigureAwait(false);
    }

    public Task ReloadAsync() => engine.ReloadAsync(CancellationToken.None);

    public Task<ManualRunResult> RunAsync(AutomationSnapshot automation, string by, CancellationToken cancellationToken) =>
        engine.RunAsync(automation, by, cancellationToken);
}

/// <summary>Current values for conditions, from the runtime's state cache.</summary>
public sealed class CachedStateReader(DeviceRegistry registry, StateCache cache, HomeRuntime home) : IStateReader
{
    public HomeReading Home => home.Reading;

    /// <summary>A person's device has no value here: automations use the person, who decides whether they share it.</summary>
    public StateReading? Find(AttributeRef attribute) =>
        registry.Find(attribute) is { } info && !registry.IsPersonDevice(info.DeviceId) && cache.TryGet(info.AttributeId, out var state)
            ? new StateReading(
                state.Value,
                state.LastChangedAtUtc,
                state.Restored,
                registry.FindDevice(info.DeviceId) is { Availability: Availability.Online })
            : null;
}

/// <summary>Hands value changes from the state pipeline to the engine.</summary>
public sealed class AutomationStateSubscriber(AutomationEngine engine, DeviceRegistry registry) : IStateChangeSubscriber
{
    public ValueTask OnStateChangedAsync(IReadOnlyList<AttributeStateChange> changes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(changes);
        List<AttributeChange>? relevant = null;
        foreach (var change in changes)
        {
            if ((change.Changed || change.IsEvent) && registry.TryGet(change.AttributeId, out var attribute)
                && !registry.IsPersonDevice(attribute.DeviceId))
            {
                (relevant ??= []).Add(new AttributeChange(
                    DeviceRegistry.RefOf(attribute),
                    change.PreviousValue,
                    change.Value,
                    change.ObservedAtUtc,
                    change.IsEvent,
                    change.PreviousRestored));
            }
        }

        if (relevant is not null)
        {
            engine.OnChanges(relevant);
        }

        return ValueTask.CompletedTask;
    }
}

public static class AutomationRuntimeServiceCollectionExtensions
{
    /// <summary>The automation engine with its ports. The device runtime starts and stops it.</summary>
    public static IServiceCollection AddAutomationRuntime(this IServiceCollection services)
    {
        services.TryAddSingleton(sp => new HomeRuntime(
            sp.GetRequiredService<IServiceScopeFactory>(),
            sp.GetRequiredService<DeviceRegistry>(),
            sp.GetRequiredService<StateCache>(),
            sp.GetRequiredService<IRealtimePublisher>(),
            sp.GetRequiredService<NotificationSender>(),
            sp.GetRequiredService<RuntimeClock>(),
            // The engine reads the home from here.
            new Lazy<AutomationEngine>(sp.GetRequiredService<AutomationEngine>),
            sp.GetRequiredService<ILogger<HomeRuntime>>()));
        services.Replace(ServiceDescriptor.Singleton<IHomeRuntime>(sp => sp.GetRequiredService<HomeRuntime>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStateChangeSubscriber, PresenceSubscriber>());
        services.TryAddSingleton<SceneRunner>();
        services.TryAddSingleton<IActionRunner, AutomationActionRunner>();
        services.TryAddSingleton<AutomationStore>();
        services.TryAddSingleton<IAutomationStore>(sp => sp.GetRequiredService<AutomationStore>());
        services.TryAddSingleton<IStateReader, CachedStateReader>();
        services.TryAddSingleton(sp => new AutomationEngine(
            sp.GetRequiredService<IAutomationStore>(),
            sp.GetRequiredService<IStateReader>(),
            sp.GetRequiredService<IActionRunner>(),
            sp.GetRequiredService<RuntimeClock>().Time,
            sp.GetRequiredService<ILogger<AutomationEngine>>()));
        services.TryAddSingleton<AutomationRuntime>();
        services.Replace(ServiceDescriptor.Singleton<IAutomationRuntime>(sp => sp.GetRequiredService<AutomationRuntime>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IStateChangeSubscriber, AutomationStateSubscriber>());
        return services;
    }
}
