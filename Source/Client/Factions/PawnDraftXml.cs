using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;

namespace Multiplayer.Client.Factions;

static class PawnDraftXml
{
    internal static void RemoveGear(XmlDocument doc)
    {
        foreach (XmlNode pawn in doc.SelectNodes("/root/root/pawns/li")!)
            foreach (XmlNode list in pawn.SelectNodes("inventory/innerContainer/innerList | equipment/equipment/innerList | apparel/wornApparel/innerList | apparel/lockedApparel | inventory/itemsNotForSale | inventory/unpackedCaravanItems")!)
                list.RemoveAll();
    }

    internal static void RemovePreviewAbilities(XmlDocument doc)
    {
        foreach (XmlNode list in doc.SelectNodes("/root/root/pawns/li/abilities/abilities")!)
            list.RemoveAll();
    }

    internal static void ValidateSkills(XmlNode pawn, IEnumerable<string> definitions)
    {
        var missing = new HashSet<string>(definitions, StringComparer.Ordinal);
        foreach (XmlNode skill in pawn.SelectNodes("skills/skills/*")!)
        {
            if (skill.Name != "li" || skill["def"] is not { } def || !missing.Remove(def.InnerText) ||
                skill["level"] is { } level && (!int.TryParse(level.InnerText, NumberStyles.None,
                    CultureInfo.InvariantCulture, out int value) || value > 20))
                throw new InvalidOperationException("Invalid starting skill.");
        }
        if (missing.Count != 0)
            throw new InvalidOperationException("Missing starting skills.");
    }

    internal static IEnumerable<XmlNode> Validate(XmlDocument doc, int count)
    {
        var pawns = doc.SelectNodes("/root/root/pawns/li")!.Cast<XmlNode>().ToArray();
        if (count is < 1 or > 10 || pawns.Length != count || doc.SelectNodes("/root/root/pawns/*")!.Count != count ||
            doc.SelectNodes("/root/root")!.Count != 1 || doc.SelectNodes("/root/root/pawns")!.Count != 1 ||
            doc.SelectSingleNode("//innerList/*") != null || doc.SelectNodes("//id")!.Count != count)
            throw new InvalidOperationException("Unexpected starting pawn count or gear.");

        var numbers = new HashSet<int>();
        foreach (var pawn in pawns)
        {
            var def = pawn["def"]?.InnerText;
            var id = pawn["id"]?.InnerText;
            if (string.IsNullOrEmpty(def) || id == null || !id.StartsWith(def, StringComparison.Ordinal) ||
                !int.TryParse(id.Substring(def.Length), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int number) ||
                number >= -1 || !numbers.Add(number))
                throw new InvalidOperationException("Invalid or duplicate starting pawn ID.");

            if (pawn.Attributes?["Class"] is { Value: not ("Pawn" or "Verse.Pawn") } ||
                pawn.Attributes?["IsNull"] != null || pawn["map"] != null || pawn["healthTracker"]?["healthState"] is { InnerText: not "Mobile" } ||
                pawn["ideo"]?["ideo"] == null || pawn["kindDef"] == null || pawn["faction"] == null ||
                pawn.SelectSingleNode("needs/needs/li") == null || pawn.SelectSingleNode("healthTracker/hediffSet") == null ||
                pawn.ChildNodes.Cast<XmlNode>().GroupBy(node => node.Name).Any(group =>
                    group.Count() > 1 && group.Key is "def" or "id" or "kindDef" or "faction" or "ideo" or
                        "inventory" or "apparel" or "equipment" or "healthTracker" or "needs" or "skills" or "genes"))
                throw new InvalidOperationException("Invalid starting pawn.");

            foreach (var tracker in new[] { "name", "healthTracker", "needs", "story", "ageTracker", "skills", "workSettings", "apparel", "ideo" })
                if (pawn[tracker] is not { HasChildNodes: true } node || node.Attributes?["IsNull"] != null)
                    throw new InvalidOperationException($"Missing pawn data: {tracker}");
        }
        foreach (var path in new[] { "healthTracker/hediffSet/hediffs/li", "genes/xenogenes/li | genes/endogenes/li" })
        {
            var ids = new HashSet<int>();
            foreach (var pawn in pawns)
                foreach (XmlNode item in pawn.SelectNodes(path)!)
                    if (!int.TryParse(item["loadID"]?.InnerText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int id) ||
                        id >= -1 || !ids.Add(id))
                        throw new InvalidOperationException("Invalid or duplicate starting health or gene ID.");
        }
        return pawns;
    }
}
