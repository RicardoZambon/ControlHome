using ControlHome.Application.Notifications;
using ControlHome.Automation;
using ControlHome.Domain.Automations;
using ControlHome.Domain.Capabilities;
using ControlHome.Domain.Devices;
using ControlHome.Infrastructure.Automations;
using ControlHome.Infrastructure.Homes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using static ControlHome.Infrastructure.Tests.Devices.Runtime.PipelineHarness;

namespace ControlHome.Infrastructure.Tests.Devices.Runtime;

public sealed class CachedStateReaderTests
{
    [Fact]
    public async Task A_value_is_live_only_while_its_device_is_online()
    {
        await using var pipeline = new PipelineHarness();
        var scopes = Substitute.For<IServiceScopeFactory>();
        var home = new HomeRuntime(
            scopes,
            pipeline.Registry,
            pipeline.Cache,
            pipeline.Publisher,
            new NotificationSender(scopes, pipeline.Publisher, pipeline.Clock),
            pipeline.Clock,
            new Lazy<AutomationEngine>(() => throw new InvalidOperationException("Nothing moves here.")),
            NullLogger<HomeRuntime>.Instance);
        var reader = new CachedStateReader(pipeline.Registry, pipeline.Cache, home);
        pipeline.Processor.ReportState(pipeline.IntegrationId, pipeline.Report(CapabilityIds.Switch, "on", StateValue.True));
        await ReachAsync(Availability.Online);
        pipeline.Registry.TryGet(OnAttribute, out var info).ShouldBeTrue();
        var on = new AttributeRef(info.EndpointId, CapabilityIds.Switch, "on");
        reader.Find(on)!.IsLive.ShouldBeTrue();

        foreach (var silent in new[] { Availability.Offline, Availability.Unknown })
        {
            await ReachAsync(silent);
            reader.Find(on)!.IsLive.ShouldBeFalse();
        }

        async Task ReachAsync(Availability availability)
        {
            pipeline.Processor.ReportAvailability(pipeline.IntegrationId, DeviceExternalId, availability);
            await pipeline.SettleAsync();
        }
    }
}
