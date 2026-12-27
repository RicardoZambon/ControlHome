using ControlHome.Automation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ControlHome.Application.Automations;

public static class AutomationsServiceCollectionExtensions
{
    /// <summary>
    /// Registers the scenes and automations feature. Unless the device runtime is registered, no automation runs
    /// (<see cref="NoAutomationRuntime"/>).
    /// </summary>
    public static IServiceCollection AddAutomations(this IServiceCollection services)
    {
        services.TryAddSingleton<IAutomationRuntime>(NoAutomationRuntime.Instance);
        services.TryAddSingleton<SceneRunner>();
        services.TryAddSingleton<IActionRunner, AutomationActionRunner>();
        services.AddScoped<AutomationChecker>();
        services.AddScoped<SceneService>();
        services.AddScoped<AutomationService>();
        return services;
    }
}
