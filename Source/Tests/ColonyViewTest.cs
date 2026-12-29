using Multiplayer.Client.Factions;

namespace Tests;

[TestFixture]
public class ColonyViewTest
{
    [TestCase(false, false, true, false)]
    [TestCase(false, true, true, true)]
    [TestCase(true, false, false, false)]
    [TestCase(true, true, false, false)]
    public void ForeignMapVisibility(bool hostile, bool allied, bool zones, bool orders)
    {
        var access = ColonyViewRules.Foreign(hostile, allied);
        Assert.That(ColonyViewRules.ShowZone(access, hidden: false), Is.EqualTo(zones));
        Assert.That(ColonyViewRules.ShowZone(access, hidden: true), Is.False);
        Assert.That(ColonyViewRules.ShowOrder(access, localTarget: false), Is.EqualTo(orders));
        Assert.That(ColonyViewRules.ShowOrder(access, localTarget: true), Is.False);
    }

    [TestCase(RimWorld.FactionRelationKind.Neutral)]
    [TestCase(RimWorld.FactionRelationKind.Hostile)]
    public void BlueprintOverlapFollowsCurrentAlliance(RimWorld.FactionRelationKind after)
    {
        var groups = new AllianceGroups([1, 2], (_, _) => RimWorld.FactionRelationKind.Neutral);
        bool Ignore(int owner, bool loading = false) => ColonyViewRules.IgnoreBlueprint(owner == 1,
            groups.Relation(1, owner) == RimWorld.FactionRelationKind.Ally, loading);

        Assert.That(Ignore(1), Is.False);
        Assert.That(Ignore(2), Is.True);
        groups.Choose(1, 2, RimWorld.FactionRelationKind.Ally);
        Assert.That(Ignore(2), Is.False);
        Assert.That(Ignore(2, loading: true), Is.True, "Loading preserves plans placed before the alliance.");
        Assert.That(Ignore(1, loading: true), Is.False);
        groups.Choose(1, 2, after);
        Assert.That(Ignore(2), Is.True);
    }

    [Test]
    public void OnlyAlliedSettingsForSupportedZonesAreEditable()
    {
        Assert.That(ColonyViewRules.EditSettings(ColonyView.Allied, supported: true), Is.True);
        Assert.That(ColonyViewRules.EditSettings(ColonyView.Allied, supported: false), Is.False);
        Assert.That(ColonyViewRules.EditSettings(ColonyView.Neutral, supported: true), Is.False);
        Assert.That(ColonyViewRules.EditSettings(ColonyView.Hidden, supported: true), Is.False);
    }
}
