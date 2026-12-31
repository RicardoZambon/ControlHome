using ControlHome.Domain.Automations;

namespace ControlHome.Automation.Tests;

public class SunTimesTests
{
    // Reference times from public almanacs, to the minute.
    [Theory]
    [InlineData("America/Sao_Paulo", -23.55, -46.63, "2026-12-27", "05:21", "18:55")]
    [InlineData("Europe/London", 51.51, -0.13, "2026-06-21", "04:43", "21:21")]
    [InlineData("America/New_York", 40.71, -74.01, "2026-03-20", "06:59", "19:08")]
    [InlineData("Asia/Tokyo", 35.68, 139.69, "2026-01-01", "06:51", "16:38")]
    [InlineData("Pacific/Auckland", -36.85, 174.76, "2026-12-21", "05:58", "20:39")]
    public void Finds_the_local_sunrise_and_sunset(string zoneId, double latitude, double longitude, string day, string sunrise, string sunset)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var date = DateOnly.Parse(day, null);

        Check(SunEvent.Sunrise, sunrise);
        Check(SunEvent.Sunset, sunset);

        void Check(SunEvent sunEvent, string expected)
        {
            var local = LocalTime.FromUtc(SunTimes.Find(sunEvent, date, latitude, longitude, zone).ShouldNotBeNull(), zone);
            DateOnly.FromDateTime(local).ShouldBe(date);
            Math.Abs((local.TimeOfDay - TimeSpan.Parse(expected, null)).TotalMinutes).ShouldBeLessThan(2.5, $"{sunEvent}: {local:HH:mm:ss}");
        }
    }

    [Theory]
    [InlineData("2026-12-21")]
    [InlineData("2026-06-21")]
    public void Has_no_result_when_the_sun_does_not_cross_the_horizon(string day)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Oslo");
        SunTimes.Find(SunEvent.Sunset, DateOnly.Parse(day, null), 69.65, 18.96, zone).ShouldBeNull();
        SunTimes.Find(SunEvent.Sunrise, DateOnly.Parse(day, null), 69.65, 18.96, zone).ShouldBeNull();
    }
}
