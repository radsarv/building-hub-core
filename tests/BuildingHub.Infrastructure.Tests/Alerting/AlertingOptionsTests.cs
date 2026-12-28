using BuildingHub.Domain.Platform;
using BuildingHub.Infrastructure.Alerting;
using Microsoft.Extensions.Configuration;

namespace BuildingHub.Infrastructure.Tests.Alerting;

/// <summary>Where alerts go (R-0019 FR-3, R-0021 FR-13): a wrong setting stops the start instead of losing alerts.</summary>
public sealed class AlertingOptionsTests
{
    [Fact]
    public void Nothing_set_means_no_alerts()
    {
        var options = Read();

        Assert.Empty(options.EmailTo);
        Assert.Null(options.Messenger);
    }

    [Fact]
    public void Recipients_and_the_channel_are_read()
    {
        var options = Read(("Email:To:0", "ops@example.org"), ("Email:To:1", " second@example.org "), ("Messenger:Provider", "bale"), ("Messenger:ChatId", "-4500000001"));

        Assert.Equal(["ops@example.org", "second@example.org"], options.EmailTo);
        Assert.Equal((Messenger.Bale, -4_500_000_001L), (options.Messenger, options.ChatId));
    }

    [Theory]
    [InlineData("Telegram", "1")]
    [InlineData("Other", "1")]
    [InlineData("Bale", null)]
    [InlineData("Bale", "@ops")]
    [InlineData("Bale", "0")]
    public void A_channel_that_cannot_work_stops_the_start(string provider, string? chat) =>
        Assert.Throws<InvalidOperationException>(() => Read(("Messenger:Provider", provider), ("Messenger:ChatId", chat)));

    [Fact]
    public void A_recipient_that_is_no_address_stops_the_start() =>
        Assert.Throws<InvalidOperationException>(() => Read(("Email:To:0", "ops@example.org"), ("Email:To:1", "<")));

    private static AlertingOptions Read(params (string Key, string? Value)[] settings) => new(new ConfigurationBuilder()
        .AddInMemoryCollection(settings.ToDictionary(s => "Alerting:" + s.Key, s => s.Value))
        .Build());
}
