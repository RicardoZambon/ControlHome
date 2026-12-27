using ControlHome.Application.Automations;
using ControlHome.Application.People;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ControlHome.Application.Homes;

public static class HomesServiceCollectionExtensions
{
    /// <summary>Registers the home settings feature's application services.</summary>
    public static IServiceCollection AddHomes(this IServiceCollection services)
    {
        services.TryAddSingleton<IAutomationRuntime>(NoAutomationRuntime.Instance);
        services.TryAddSingleton<IHomeRuntime>(NoHomeRuntime.Instance);
        services.AddScoped<HomeService>();
        return services;
    }
}
