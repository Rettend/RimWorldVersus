using Multiplayer.Common;
using Multiplayer.Common.Networking.Packet;

namespace Tests;

[TestFixture]
public class CommsTest
{
    [Test]
    public void InvalidInput()
    {
        var cell = new ClientPingLocPacket(1, -1, -1, 5, 6);
        Assert.That(cell.Valid, Is.True);
        Assert.That((cell with { type = (PingType)6 }).Valid, Is.False);
        Assert.That((cell with { planetTileId = 8 }).Valid, Is.False);
        Assert.That((cell with { factions = [-1] }).Valid, Is.False);
        Assert.That((cell with { factions = [12, 12] }).Valid, Is.False);
        Assert.That((cell with { x = -1 }).Valid, Is.False);
        Assert.That(CommsPolicy.ValidText(new string('x', 129)), Is.False);
        Assert.That(CommsPolicy.ValidText("a\nb"), Is.False);
    }

    [Test]
    public void RejectedAttemptsDoNotExtendCooldown()
    {
        var limit = new CommsLimit();
        for (int i = 0; i < 5; i++) Assert.That(limit.Admit(i * 500), Is.True);
        Assert.That(limit.Admit(4999), Is.False);
        Assert.That(limit.Admit(5000), Is.True);
        Assert.That(limit.Admit(5001), Is.False);
    }
}
