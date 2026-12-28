using BuildingHub.Infrastructure.Messaging;
using Microsoft.Extensions.Configuration;

namespace BuildingHub.Infrastructure.Tests.Messaging;

public sealed class SiteLinksTests
{
    [Theory]
    [InlineData(null, null, false)]
    [InlineData(null, "true", true)]
    [InlineData("Container", "true", true)]
    [InlineData("SharedHosting", "false", false)]
    public void Polling_is_a_choice_of_the_container_profile(string? profile, string? polling, bool polls) =>
        Assert.Equal(polls, Read(profile, polling).Polling);

    [Fact]
    public void Polling_on_shared_hosting_stops_the_start() =>
        Assert.Throws<InvalidOperationException>(() => Read("SharedHosting", "true"));

    private static SiteLinks Read(string? profile, string? polling) => new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["Hosting:Profile"] = profile, ["Messaging:Polling"] = polling })
        .Build());
}
