using Xunit;

namespace TarkovMonitor.Tests;

public sealed class MessageLogTests
{
    [Fact]
    public void UpsertReusesOneMessageAndOnlyNotifiesOnCreate()
    {
        using var log = new MessageLog();
        var notifications = new List<bool>();
        log.newMessage += (_, args) => notifications.Add(args.ShowNotification);

        log.UpsertMessage("position:1", "first");
        log.UpsertMessage("position:1", "second");

        Assert.Single(log.Messages);
        Assert.Equal("second", log.Messages[0].Message);
        Assert.Equal(new[] { true, false }, notifications);
    }
}
