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
              <def>Human</def><id>Human-2</id><kindDef>Colonist</kindDef>
              <name><first>Ben</first></name><healthTracker><hediffSet /></healthTracker>
              <needs><needs /></needs><story><traits /></story><ageTracker><ageBiologicalTicks>50</ageBiologicalTicks></ageTracker>
              <skills><skills /></skills><workSettings><priorities /></workSettings><ideo><ideo>Ideo_1</ideo></ideo>
              <apparel><wornApparel><innerList /></wornApparel></apparel>
              <inventory><innerContainer><innerList /></innerContainer></inventory>
              <equipment><equipment><innerList /></equipment></equipment>
            </li></pawns></root></root>
            """);
        return doc;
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
