using Multiplayer.Client;
using Multiplayer.Common;
using Multiplayer.Common.Networking.Packet;

namespace Tests;

[TestFixture]
public class CommsTest
{
    [Test]
    public void FeedSequenceSurvivesEviction()
    {
        var feed = new CommsFeed();
        for (int i = 0; i < 201; i++)
            feed.Add(new(0, DateTime.UtcNow, 1, "Bob", 10, true, "everyone", "hello", "", 0, 1, 2, null, null, "", ""));
        Assert.That(feed.After(0)[0].sequence, Is.EqualTo(2));
        Assert.That(feed.After(200).Single().sequence, Is.EqualTo(201));
        Assert.That(feed.After(201), Is.Empty);
        Assert.That(feed.Latest, Is.EqualTo(201));
        Assert.That(feed.After(202), Is.EqualTo(feed.After(0)));
        Assert.That(new CommsFeed().After(202), Is.Empty);
        Assert.That(CommsFeed.TargetLabel("", 3, 5), Is.EqualTo("(3, 5)"));
        Assert.That(CommsFeed.TargetLabel("steel wall", 3, 5), Is.EqualTo("steel wall"));
    }

    [Test]
    public void SlicesRunClockwiseFromTop()
    {
        Assert.That(CommsFeed.Slice(0, 40), Is.Null);
        Assert.That(CommsFeed.Slice(0, -50), Is.EqualTo(PingType.Danger));
        Assert.That(CommsFeed.Slice(50, -10), Is.EqualTo(PingType.OnMyWay));
        Assert.That(CommsFeed.Slice(250, 300), Is.EqualTo(PingType.Trade));
        Assert.That(CommsFeed.Slice(-50, 60), Is.EqualTo(PingType.Help));
        Assert.That(CommsFeed.Slice(-50, -10), Is.EqualTo(PingType.Attack));
    }

    [Test]
    public void AmbiguousReleaseNeverBroadcasts()
    {
        Assert.That(PingInput.RecentShift(5, 4.75f), Is.True);
        Assert.That(PingInput.RecentShift(5, 4.74f), Is.False);
        Assert.That(PingInput.Decide(true, false, true, false, false, true, false), Is.EqualTo(PingRelease.Allies));
        Assert.That(PingInput.Decide(true, false, false, false, true, false, false), Is.EqualTo(PingRelease.Allies));
        Assert.That(PingInput.Decide(true, false, true, false, true, false, false), Is.EqualTo(PingRelease.Cancel));
        Assert.That(PingInput.Decide(true, false, false, true, false, false, false), Is.EqualTo(PingRelease.Wait));
        Assert.That(PingInput.Decide(true, false, false, false, false, false, false), Is.EqualTo(PingRelease.Cancel));
        Assert.That(PingInput.Decide(false, false, true, false, false, false, true), Is.EqualTo(PingRelease.Cancel));
        Assert.That(PingInput.Decide(false, false, true, false, false, false, false), Is.EqualTo(PingRelease.Everyone));
    }

    [Test]
    public void KeyboardFocusOnlyBlocksKeyboardStarts()
    {
        Assert.That(PingInput.AllowStart(false, true, false), Is.False);
        Assert.That(PingInput.AllowStart(true, true, false), Is.True);
        Assert.That(PingInput.AllowStart(true, false, true), Is.False);
        Assert.That(PingInput.AllowStart(false, false, true), Is.False);
    }

    [Test]
    public void OnlyFillAnUnusedSecondKeyOnce()
    {
        Assert.That(PingInput.FillBackslash(false, true, false), Is.True);
        Assert.That(PingInput.FillBackslash(true, true, false), Is.False);
        Assert.That(PingInput.FillBackslash(false, false, false), Is.False);
        Assert.That(PingInput.FillBackslash(false, true, true), Is.False);
    }

    [Test]
    public void InvalidInput()
    {
        var cell = new ClientPingLocPacket(1, -1, -1, 5, 6);
        Assert.That(cell.Valid, Is.True);
        Assert.That((cell with { type = (PingType)6 }).Valid, Is.False);
        Assert.That((cell with { planetTileId = 8 }).Valid, Is.False);
        Assert.That((cell with { factions = [0] }).Valid, Is.True);
        Assert.That((cell with { factions = [-1] }).Valid, Is.False);
        Assert.That((cell with { factions = [12, 12] }).Valid, Is.False);
        Assert.That((cell with { x = -1 }).Valid, Is.False);
        Assert.That(CommsPolicy.ValidText(new string('x', 129)), Is.False);
        Assert.That(CommsPolicy.ValidText("a\nb"), Is.False);
    }

    [Test]
    public void RejectedAttemptsDoNotExtendCooldown()
    {
        var server = new CommsLimit(6);
        for (int i = 0; i < 6; i++) Assert.That(server.Admit(0), Is.True);
        Assert.That(server.Admit(1), Is.False);
        var limit = new CommsLimit();
        for (int i = 0; i < 5; i++) Assert.That(limit.Admit(i * 500), Is.True);
        Assert.That(limit.Admit(4999), Is.False);
        Assert.That(limit.Admit(5000), Is.True);
        Assert.That(limit.Admit(5001), Is.False);
    }
}
