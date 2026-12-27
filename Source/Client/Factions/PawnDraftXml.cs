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

            if (pawn["map"] != null || pawn["healthTracker"]?["healthState"] is { InnerText: not "Mobile" } ||
                pawn["ideo"]?["ideo"] == null || pawn["kindDef"] == null ||
                pawn.ChildNodes.Cast<XmlNode>().GroupBy(node => node.Name).Any(group =>
                    group.Count() > 1 && group.Key is "def" or "id" or "kindDef" or "inventory" or "apparel" or "equipment"))
                throw new InvalidOperationException("Invalid starting pawn.");

            foreach (var tracker in new[] { "name", "healthTracker", "needs", "story", "ageTracker", "skills", "workSettings", "apparel" })
                if (pawn[tracker] is not { HasChildNodes: true })
                    throw new InvalidOperationException($"Missing pawn data: {tracker}");
        }
        return pawns;
    }
}
