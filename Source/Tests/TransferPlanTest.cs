using Multiplayer.Client.Persistent;

namespace Tests;

[TestFixture]
public class TransferPlanTest
{
    [Test]
    public void LiveRefreshKeepsOnlyTheSameLeadingStacks()
    {
        var a = new object();
        var b = new object();
        var c = new object();
        var before = new List<object> { a, b };
        Assert.That(TransferPlan.SharedCapacity(before, [a, b, c], _ => 3), Is.EqualTo(6));
        Assert.That(TransferPlan.SharedCapacity(before, [a, c, b], _ => 3), Is.EqualTo(3));
        Assert.That(TransferPlan.SharedCapacity(before, [b, a], _ => 3), Is.Zero);
        Assert.That(TransferPlan.SharedCapacity(before, [], _ => 3), Is.Zero);
    }

    [Test]
    public void LiveRefreshCapsAtTheCurrentStackSizes()
    {
        var a = new object();
        var b = new object();
        var row = new List<object> { a, b };
        Assert.That(TransferPlan.SharedCapacity(row, row, t => t == a ? 1 : 7), Is.EqualTo(8));
        Assert.That(TransferPlan.SharedCapacity(row, row, t => t == a ? 0 : 7), Is.Zero);
        Assert.That(TransferPlan.SharedCapacity(row, row, _ => int.MaxValue), Is.EqualTo(int.MaxValue));
    }

    [Test]
    public void KeepsTheRequestedStacksWhenRowsMove()
    {
        var counts = new int[3];
        Assert.That(TransferPlan.Match([12, 4, 20, 1, 21, 3],
            [(20, 1, 0), (21, 10, 0), (90, 8, 1), (12, 9, 2)], counts), Is.True);
        Assert.That(counts, Is.EqualTo(new[] { 4, 0, 4 }));
    }

    [Test]
    public void RegroupsOnlyTheRequestedUnits()
    {
        var counts = new int[2];
        Assert.That(TransferPlan.Match([1, 3, 2, 1, 3, 5],
            [(3, 5, 0), (1, 8, 0), (2, 1, 1)], counts), Is.True);
        Assert.That(counts, Is.EqualTo(new[] { 8, 1 }));
        Assert.That(TransferPlan.Match([1, 3, 2, 1], [(1, 4, 0), (2, 1, 0)], new int[1]), Is.False);
    }

    [Test]
    public void DistinguishesAnEmptyOrderFromAMissingSnapshot()
    {
        Assert.That(TransferPlan.Match([], [(7, 4, 0)], new int[1]), Is.True);
        Assert.That(TransferPlan.Match(null!, [(7, 4, 0)], new int[1]), Is.False);
        Assert.That(TransferPlan.Match([7, 1], [(7, 0, 0)], new int[1]), Is.False);
    }

    [Test]
    public void DoesNotSubstituteAnotherPawnOrStack()
    {
        Assert.That(TransferPlan.Match([7, 1], [(9, 1, 0)], new int[1]), Is.False);
        Assert.That(TransferPlan.Match([7, 1], [(9, 1, 0), (7, 1, 0)], new int[1]), Is.False);
        Assert.That(TransferPlan.Match([7, 5], [(7, 4, 0), (8, 5, 0)], new int[1]), Is.False);
        Assert.That(TransferPlan.Match([7, 4, 8, 1], [(7, 5, 0), (8, 1, 0)], new int[1]), Is.False);
    }

    [Test]
    public void RejectsDuplicateOrInvalidAmounts()
    {
        Assert.That(TransferPlan.Match([7, 2, 7, 1], [(7, 4, 0)], new int[1]), Is.False);
        Assert.That(TransferPlan.Match([7, 2], [(7, 4, 0), (7, 4, 1)], new int[2]), Is.False);
        Assert.That(TransferPlan.Match([7, -1], [(7, 4, 0)], new int[1]), Is.False);
        Assert.That(TransferPlan.Match([7], [(7, 4, 0)], new int[1]), Is.False);
        Assert.That(TransferPlan.Match([7, int.MaxValue, 8, 1], [(7, int.MaxValue, 0), (8, 1, 0)], new int[1]), Is.False);
    }
}
