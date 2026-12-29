using Multiplayer.Client.Factions;

namespace Tests;

[TestFixture]
public class TravelPartyTest
{
    [Test]
    public void PaceUsesSlowestRegardlessOfJoinOrder()
    {
        var party = new TravelParty<string> { members = ["a", "bbbb", "cc"] };
        Assert.That(party.Pace(c => c.Length), Is.EqualTo(4));
        party.Leave("bbbb");
        Assert.That(party.Pace(c => c.Length), Is.EqualTo(2));
        Assert.That(party.Leader, Is.EqualTo("a"));
    }

    [Test]
    public void NextInLineLeadsUntilOnlyOneRemains()
    {
        var party = new TravelParty<string> { members = ["c", "b", "a"] };
        party.Leave("c");
        Assert.That(party.Leader, Is.EqualTo("b"));
        party.Leave("c");
        Assert.That(party.members, Is.EqualTo(new[] { "b", "a" }));
        party.Leave("a");
        Assert.That(party.Leader, Is.Null);
        Assert.That(party.members, Is.Empty);
    }
}
