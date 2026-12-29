using System.Xml;
using Multiplayer.Client.Factions;

namespace Tests;

[TestFixture]
public class PawnDraftXmlTest
{
    static XmlDocument Draft()
    {
        var doc = new XmlDocument();
        doc.LoadXml("""
            <root><root><pawns><li>
              <def>Human</def><id>Human-2</id><kindDef>Colonist</kindDef><faction>Faction_1</faction>
              <name><first>Ben</first></name><healthTracker><hediffSet /></healthTracker>
              <needs><needs><li><def>Food</def></li></needs></needs><story><traits /></story><ageTracker><ageBiologicalTicks>50</ageBiologicalTicks></ageTracker>
              <skills><skills /></skills><workSettings><priorities /></workSettings><ideo><ideo>Ideo_1</ideo></ideo>
              <apparel><wornApparel><innerList /></wornApparel></apparel>
              <inventory><innerContainer><innerList /></innerContainer></inventory>
              <equipment><equipment><innerList /></equipment></equipment>
            </li></pawns></root></root>
            """);
        return doc;
    }

    [Test]
    public void StripsLocalGeneAbilityAndVerbIdsFromKitDrafts()
    {
        var doc = Draft();
        var pawn = doc.SelectSingleNode("//pawns/li")!;
        pawn.InnerXml += "<abilities><abilities><li><Id>-12</Id><verbTracker><loadID>Ability_-12</loadID></verbTracker></li></abilities></abilities>";
        PawnDraftXml.RemovePreviewAbilities(doc);
        Assert.That(pawn["abilities"]!["abilities"]!.HasChildNodes, Is.False);
        Assert.That(PawnDraftXml.Validate(doc, 1).Single(), Is.SameAs(pawn));
    }

    [TestCase("apparel/wornApparel")]
    [TestCase("inventory/innerContainer")]
    [TestCase("equipment/equipment")]
    public void RejectsInjectedItemsAndStripsPreviewGear(string path)
    {
        var doc = Draft();
        doc.SelectSingleNode($"//pawns/li/{path}/innerList")!.InnerXml = "<li><def>Gold</def><stackCount>1000</stackCount></li>";
        Assert.Throws<InvalidOperationException>(() => PawnDraftXml.Validate(doc, 1));
        PawnDraftXml.RemoveGear(doc);
        Assert.That(PawnDraftXml.Validate(doc, 1).Single()["name"]!.InnerText, Is.EqualTo("Ben"));
    }

    [Test]
    public void RejectsMissingDuplicateOrOutOfRangeSkills()
    {
        var pawn = Draft().SelectSingleNode("//pawns/li")!;
        var skills = pawn["skills"]!["skills"]!;
        string[] defs = ["Shooting", "Cooking"];
        skills.InnerXml = "<li><def>Shooting</def><level>10</level></li>";
        Assert.Throws<InvalidOperationException>(() => PawnDraftXml.ValidateSkills(pawn, defs));
        skills.AppendChild(skills.FirstChild!.CloneNode(true));
        Assert.Throws<InvalidOperationException>(() => PawnDraftXml.ValidateSkills(pawn, defs));
        skills.LastChild!["def"]!.InnerText = "Cooking";
        PawnDraftXml.ValidateSkills(pawn, defs);
        skills.LastChild!["level"]!.InnerText = "21";
        Assert.Throws<InvalidOperationException>(() => PawnDraftXml.ValidateSkills(pawn, defs));
    }

    [TestCase("<genes><endogenes><li><loadID>271</loadID></li></endogenes></genes>")]
    [TestCase("<genes><endogenes><li><loadID>-4</loadID></li><li><loadID>-4</loadID></li></endogenes></genes>")]
    [TestCase("<faction>Faction_2</faction>")]
    [TestCase("<skills IsNull='True'/>")]
    public void RejectsConflictingReferencesBeforeImport(string extra)
    {
        var doc = Draft();
        doc.SelectSingleNode("//pawns/li")!.InnerXml += extra;
        Assert.Throws<InvalidOperationException>(() => PawnDraftXml.Validate(doc, 1));
    }

    [Test]
    public void ValidatesCountIdentityAndTrackersBeforeImport()
    {
        var doc = Draft();
        Assert.Throws<InvalidOperationException>(() => PawnDraftXml.Validate(doc, 2));
        var pawn = doc.SelectSingleNode("//pawns/li")!;
        var copy = pawn.ParentNode!.AppendChild(pawn.CloneNode(true))!;
        Assert.Throws<InvalidOperationException>(() => PawnDraftXml.Validate(doc, 2));
        copy["id"]!.InnerText = "Human512";
        Assert.Throws<InvalidOperationException>(() => PawnDraftXml.Validate(doc, 2));
        copy["id"]!.InnerText = "Human-3";
        Assert.That(PawnDraftXml.Validate(doc, 2).Count(), Is.EqualTo(2));
        copy.RemoveChild(copy["healthTracker"]!);
        Assert.Throws<InvalidOperationException>(() => PawnDraftXml.Validate(doc, 2));
    }
}
