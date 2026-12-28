using Multiplayer.Client.Persistent;

namespace Tests;

[TestFixture]
public class TradeTermsTest
{
    [Test]
    public void ConfirmedShortSaleRequiresBothExactAmounts()
    {
        int[] offered = [0, 100, 75, -4, 13, 4];
        Assert.That(TradeTerms.Matches(offered, [0, 100, 75, -4, 13, 4]), Is.True);
        Assert.That(TradeTerms.Matches(offered, [0, 101, 75, -4, 13, 4]), Is.False);
        Assert.That(TradeTerms.Matches(offered, [0, 100, 74, -4, 13, 4]), Is.False);
        Assert.That(TradeTerms.Matches(offered, [0, 100, 76, -4, 13, 4]), Is.False);
    }

    [TestCase(8, false)]
    [TestCase(9, true)]
    [TestCase(10, true)]
    public void GiftMustDeliverAtLeastTheDisplayedGoodwill(int goodwill, bool accepted) =>
        Assert.That(TradeTerms.Matches([1, 9, -4, 13, 4], [1, goodwill, -4, 13, 4]), Is.EqualTo(accepted));

    [Test]
    public void ExtraGoodwillCannotReplaceTheAgreedGoods()
    {
        int[] offered = [1, 9, -4, 13, 4];
        Assert.That(TradeTerms.Matches(offered, [1, 10, -4, 14, 4]), Is.False);
        Assert.That(TradeTerms.Matches(offered, [1, 10, -5, 13, 5]), Is.False);
        Assert.That(TradeTerms.Matches(offered, [1, 10]), Is.False);
        Assert.That(TradeTerms.Matches(offered, [0, 10, -4, 13, 4]), Is.False);
        Assert.That(TradeTerms.Matches(offered, null!), Is.False);
    }

    [TestCase(59, true, false)]
    [TestCase(60, true, true)]
    [TestCase(119, false, false)]
    [TestCase(120, false, true)]
    public void RefreshIntervalStartsAtLastRebuild(int elapsed, bool dirty, bool due) =>
        Assert.That(TradeTerms.RefreshDue(113 + elapsed, 113, dirty), Is.EqualTo(due));

    [Test]
    public void EditsCanExtendAnIdleTradeButNeverAPawnWait()
    {
        const int timeout = 15000;
        const int start = 173;
        const int renewed = start + 80 + timeout;
        Assert.That(TradeTerms.Expired(start + timeout - 1, renewed, start, timeout), Is.False);
        Assert.That(TradeTerms.Expired(start + timeout, renewed, start, timeout), Is.True);
        Assert.That(TradeTerms.Expired(start + timeout, renewed, null, timeout), Is.False);
        Assert.That(TradeTerms.Expired(renewed, renewed, null, timeout), Is.True);
    }
}
