using Multiplayer.Client.Factions;
using static RimWorld.FactionRelationKind;

namespace RimWorld
{
    public enum FactionRelationKind { Hostile, Neutral, Ally }
}

namespace Tests
{
    [TestFixture]
    public class AllianceGroupsTest
    {
        static AllianceGroups Groups(params (int a, int b, RimWorld.FactionRelationKind kind)[] pairs) =>
            new([6, 4, 3, 5, 1, 2], (a, b) => pairs.Where(p => p.a == a && p.b == b)
                .Select(p => p.kind).DefaultIfEmpty(Neutral).Single());

        [Test]
        public void MergeUnitesBothGroupsAndInheritsWarsOnBothSides()
        {
            var groups = Groups((1, 2, Ally), (3, 4, Ally), (1, 5, Hostile), (2, 5, Hostile),
                (3, 6, Hostile), (4, 6, Hostile));
            groups.Choose(2, 3, Ally);
            for (int id = 1; id <= 4; id++)
            {
                Assert.That(groups.Members(id), Is.EqualTo(new[] { 1, 2, 3, 4 }));
                Assert.That(groups.Relation(id, 5), Is.EqualTo(Hostile));
                Assert.That(groups.Relation(id, 6), Is.EqualTo(Hostile));
            }
            Assert.That(groups.Changes(), Has.Count.EqualTo(8));
            Assert.That(groups.Relation(5, 6), Is.EqualTo(Neutral));
        }

        [Test]
        public void WarBetweenOtherMembersBlocksMerge()
        {
            var groups = Groups((1, 2, Ally), (3, 4, Ally), (2, 4, Hostile));
            Assert.That(groups.Blocker(1, 3), Is.EqualTo(4));
            Assert.That(groups.ValidOffer(1, 3, Ally), Is.False);
            groups.Choose(1, 3, Ally);
            Assert.That(groups.Changes(), Is.Empty);
        }

        [TestCase(Neutral)]
        [TestCase(Hostile)]
        public void LeaveKeepsOutsideWar(RimWorld.FactionRelationKind kind)
        {
            var groups = Groups((1, 2, Ally), (1, 3, Ally), (2, 3, Ally), (1, 4, Hostile),
                (2, 4, Hostile), (3, 4, Hostile));
            groups.Choose(2, 1, kind);
            Assert.That(groups.Relation(2, 1), Is.EqualTo(kind));
            Assert.That(groups.Relation(2, 3), Is.EqualTo(kind));
            Assert.That(groups.Relation(1, 3), Is.EqualTo(Ally));
            Assert.That(groups.Relation(2, 4), Is.EqualTo(Hostile));
            Assert.That(groups.Changes(), Has.Count.EqualTo(2));
        }

        [Test]
        public void AnyMemberCanMakeWarAndPeaceAfterThreeWayMerge()
        {
            var groups = Groups((1, 2, Ally), (3, 4, Ally), (5, 6, Ally));
            groups.Choose(2, 3, Hostile);
            Assert.That(groups.ValidOffer(4, 1, Neutral), Is.True);
            Assert.That(groups.Changes(), Has.Count.EqualTo(4));
            groups.Choose(1, 4, Neutral);
            Assert.That(groups.Changes(), Is.Empty);
            groups.Choose(2, 4, Ally);
            groups.Choose(3, 6, Ally);
            groups.Remove(4);
            Assert.That(groups.Members(1), Is.EqualTo(new[] { 1, 2, 3, 5, 6 }));
            Assert.That(groups.Relation(4, 6), Is.EqualTo(Neutral));
        }

        [Test]
        public void ChangedTermsCancelOffers()
        {
            var groups = Groups((1, 2, Hostile));
            groups.Choose(3, 1, Ally);
            Assert.That(groups.Changes().Any(c => AllianceGroups.Invalidates(c, 1, 2, Neutral)), Is.True);
            Assert.That(groups.Changes().Any(c => AllianceGroups.Invalidates(c, 3, 4, Ally)), Is.True);
            Assert.That(groups.Changes().Any(c => AllianceGroups.Invalidates(c, 5, 6, Ally)), Is.False);
            Assert.That(groups.ValidOffer(3, 2, Ally), Is.False);
            groups.Choose(3, 2, Neutral);
            Assert.That(groups.ValidOffer(1, 2, Neutral), Is.False);
        }

        [Test]
        public void ArrivalPrioritizesWarAndOffersOncePerCompatibleGroup()
        {
            var groups = Groups((1, 2, Ally), (3, 4, Ally), (3, 5, Hostile), (4, 5, Hostile));
            var offers = groups.Arrive(6, [(5, Ally), (4, Ally), (1, Ally), (3, Ally), (2, Hostile)]);
            Assert.That(offers, Is.EqualTo(new[] { 3 }));
            Assert.That(groups.Relation(6, 1), Is.EqualTo(Hostile));
            Assert.That(groups.Relation(6, 2), Is.EqualTo(Hostile));
        }

        [Test]
        public void NormalizeKeepsFirstCompatibleLinksAndPropagatesWars()
        {
            var groups = Groups((1, 2, Ally), (2, 3, Ally), (1, 3, Hostile), (3, 4, Ally), (4, 5, Ally));
            groups.Normalize();
            Assert.That(groups.Members(2), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(groups.Members(5), Is.EqualTo(new[] { 3, 4, 5 }));
            Assert.That(groups.Relation(2, 5), Is.EqualTo(Hostile));
            Assert.That(groups.Relation(1, 3), Is.EqualTo(Hostile));
            var before = groups.Changes();
            groups.Normalize();
            Assert.That(groups.Changes(), Is.EqualTo(before));
        }
    }
}
