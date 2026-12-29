using Multiplayer.Client.Factions;

namespace Tests;

[TestFixture]
public class SharedWorkTest
{
    [TestCase(true, false, false, true, true)]
    [TestCase(false, true, false, true, true)]
    [TestCase(false, false, false, false, false)]
    [TestCase(false, false, true, true, false)]
    [TestCase(false, false, true, false, true)]
    public void BedAssignmentsProtectAlliedOwners(bool assigned, bool freeSlot, bool ownBed, bool foreignOwner, bool allowed)
    {
        Assert.That(SharedWorkRules.CanClaim(assigned, freeSlot, ownBed, foreignOwner), Is.EqualTo(allowed));
    }

    [TestCase(false, 10, false, 11)]
    [TestCase(true, 12, false, 11)]
    [TestCase(true, 10, true, 11)]
    public void OverlappingPlansHaveOneWinnerInEitherScanOrder(bool frame, int id, bool otherFrame, int other)
    {
        Assert.That(SharedWorkRules.TakesPrecedence(frame, id, otherFrame, other), Is.True);
        Assert.That(SharedWorkRules.TakesPrecedence(otherFrame, other, frame, id), Is.False);
    }
}
