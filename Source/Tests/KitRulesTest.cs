using Multiplayer.Client.Factions;

namespace Tests;

[TestFixture]
public class KitRulesTest
{
    [TestCase("<values><li>VersusKit_Outriders</li></values>", "VersusKit_Outriders")]
    [TestCase("<values><li>VersusKit_Crashlanded</li></values>", "VersusKit_Crashlanded")]
    [TestCase("<values />", "")]
    public void ReadsStartingKitFromWorldHistory(string values, string expected)
    {
        using var input = new System.IO.StringReader(
            $"<game><world><components><li><versusColonyKits>{values}</versusColonyKits></li></components></world><maps/></game>");
        using var reader = System.Xml.XmlReader.Create(input);
        Assert.That(KitRules.SavedKit(reader), Is.EqualTo(expected));
    }

    [TestCase(3, 8, 12, 4)]
    [TestCase(6, 8, 12, 6)]
    [TestCase(1, -4, 5, 9)]
    [TestCase(5, 0, 5, 5)]
    [TestCase(18, 4, 12, 18)]
    public void RaiseOnlyToDisplayedFloor(int roll, int aptitude, int floor, int expected)
    {
        Assert.That(KitRules.BaseLevel(roll, aptitude, floor), Is.EqualTo(expected));
    }

    [TestCase("ab", true)]
    [TestCase("ba", true)]
    [TestCase("a", false)]
    [TestCase("aa", false)]
    [TestCase("abb", false)]
    [TestCase("abc", false)]
    [TestCase("ac", false)]
    public void RequiresEveryGeneExactlyOnce(string actual, bool expected)
    {
        Assert.That(KitRules.SameGenes(actual, "ab"), Is.EqualTo(expected));
    }
}
