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

    [Test]
    public void OnlyAlliedSettingsForSupportedZonesAreEditable()
    {
        Assert.That(ColonyViewRules.EditSettings(ColonyView.Allied, supported: true), Is.True);
        Assert.That(ColonyViewRules.EditSettings(ColonyView.Allied, supported: false), Is.False);
        Assert.That(ColonyViewRules.EditSettings(ColonyView.Neutral, supported: true), Is.False);
        Assert.That(ColonyViewRules.EditSettings(ColonyView.Hidden, supported: true), Is.False);
    }
}
