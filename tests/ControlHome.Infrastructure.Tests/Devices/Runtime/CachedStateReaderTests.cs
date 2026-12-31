using ControlHome.Application.Notifications;
using ControlHome.Automation;
using ControlHome.Connectors.Abstractions;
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
    public async Task While_the_people_cannot_be_read_every_presence_sensor_is_hidden()
    {
        await using var pipeline = new PipelineHarness();
        var phone = Light(pipeline.IntegrationId, Guid.CreateVersion7());
        phone.ExternalId = "phone-1";
        phone.Endpoints[0].Id = Guid.CreateVersion7();
        phone.Endpoints[0].Capabilities =
        [
            new EndpointCapability { Id = 90, CapabilityId = CapabilityIds.Presence, Attributes = [new DeviceAttribute { Id = 90, Key = "present" }] },
        ];
        var scopes = Substitute.For<IServiceScopeFactory>();
        scopes.CreateScope().Returns(_ => throw new InvalidOperationException("The database does not answer."));
        var home = Home(pipeline, scopes);

        // The database fails right after an import: that must neither stop the import nor show whose phone is where.
        await home.ReloadAsync();
        pipeline.Registry.Register(phone);
        pipeline.Processor.ReportState(pipeline.IntegrationId, new StateReport("phone-1", Endpoint.MainKey, CapabilityIds.Presence, "present", StateValue.True, T0));
        pipeline.Processor.ReportState(pipeline.IntegrationId, pipeline.Report(CapabilityIds.Switch, "on", StateValue.True));
        await pipeline.SettleAsync();

        pipeline.Registry.IsPersonDevice(phone.Id).ShouldBeTrue();
        pipeline.Publisher.Deltas.Select(d => d.AttributeId).ShouldBe([OnAttribute], "a light stays visible");

        // It is tried again, also without a new change.
        await Should.ThrowAsync<InvalidOperationException>(() => home.LookAsync(TestContext.Current.CancellationToken));
        pipeline.Registry.SetPersonDevices(new HashSet<Guid>());
        pipeline.Registry.IsPersonDevice(phone.Id).ShouldBeFalse();
    }

    private static HomeRuntime Home(PipelineHarness pipeline, IServiceScopeFactory scopes) => new(
        scopes,
        pipeline.Registry,
        pipeline.Cache,
        pipeline.Publisher,
        new NotificationSender(scopes, pipeline.Publisher, pipeline.Clock),
        pipeline.Clock,
        new Lazy<AutomationEngine>(() => throw new InvalidOperationException("Nothing moves here.")),
        NullLogger<HomeRuntime>.Instance);

    [Fact]
    public async Task A_value_is_live_only_while_its_device_is_online()
    {
        await using var pipeline = new PipelineHarness();
        var home = Home(pipeline, Substitute.For<IServiceScopeFactory>());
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
