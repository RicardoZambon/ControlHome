using System.Text.Json;
using ControlHome.Domain.Automations;

namespace ControlHome.Domain.Tests.Automations;

public sealed class ApprovedCommandTests
{
    private static readonly ApprovedCommand _approved = new(Guid.NewGuid(), "cover", "setPosition", Json("""{"position":10,"speed":1}"""), "garage");

    [Theory]
    [InlineData("""{"speed":1,"position":10.0}""", true)]
    [InlineData("""{"position":100,"speed":1}""", false)]
    [InlineData("""{"position":10}""", false)]
    [InlineData("{}", false)]
    [InlineData(null, false)]
    public void Arguments_are_compared_by_value(string? arguments, bool covered) =>
        _approved.Covers(_approved with { Arguments = arguments is null ? null : Json(arguments) }).ShouldBe(covered);

    [Fact]
    public void Missing_null_and_empty_arguments_are_the_same()
    {
        var none = _approved with { Arguments = null };
        none.Covers(none with { Arguments = Json("{}") }).ShouldBeTrue();
        (none with { Arguments = Json("{}") }).Covers(none with { Arguments = Json("null") }).ShouldBeTrue();
    }

    [Fact]
    public void Everything_else_must_be_the_same()
    {
        _approved.Covers(_approved with { EndpointId = Guid.NewGuid() }).ShouldBeFalse();
        _approved.Covers(_approved with { CapabilityId = "lock" }).ShouldBeFalse();
        _approved.Covers(_approved with { Command = "open" }).ShouldBeFalse();
        _approved.Covers(_approved with { DeviceClass = "gate" }).ShouldBeFalse();
        _approved.Covers(_approved with { DeviceClass = null }).ShouldBeFalse();
    }

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();
}
