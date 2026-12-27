using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text.RegularExpressions;
using System.Xml;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

// This is a creation-time snapshot, never a reference to the issuer's UI pawns.
// Every client, including the issuer, imports the same selected pawns together.
public class SharedMapPawnDraft : IExposable
{
    const int MaxCompressedBytes = 48 * 1024;
    const int MaxXmlBytes = 4 * 1024 * 1024;
    public List<Pawn> pawns = new();

    [ThreadStatic] internal static bool loading;

    public void ExposeData() => Scribe_Collections.Look(ref pawns, "pawns", LookMode.Deep);

    public static byte[] Export(List<Pawn> selectedPawns)
    {
        if (selectedPawns.Count != 3 || selectedPawns.Any(p => p == null || p.Spawned || p.thingIDNumber >= 0))
            throw new InvalidOperationException("Select three starting colonists.");

        var doc = ScribeUtil.LoadDocument(ScribeUtil.WriteExposable(new SharedMapPawnDraft { pawns = selectedPawns }));
        var faction = Find.FactionManager.AllFactions.First(f => f.IsPlayer && f != Multiplayer.WorldComp.spectatorFaction);
        foreach (XmlNode list in doc.SelectNodes("/root/root/pawns/li/inventory/innerContainer/innerList | /root/root/pawns/li/equipment/equipment/innerList"))
            list.RemoveAll();
        NormalizeTemporaryReferences(doc, faction.GetUniqueLoadID(), faction.ideos.PrimaryIdeo.GetUniqueLoadID());
        return Compress(ScribeUtil.XmlToByteArray(doc.DocumentElement));
    }

    internal static void NormalizeTemporaryReferences(XmlDocument doc, string factionId, string ideoId)
    {
        // The native wizard removes its temporary faction before submission.
        // Those references cannot cross the Scribe boundary. Use a real faction
        // and ideology during import; the final chosen ideology is applied only
        // after the complete pawn graph has loaded. No live pawn is modified.
        foreach (XmlNode node in doc.SelectNodes("//*[not(*)]"))
        {
            if (node.Name.EndsWith("Faction", StringComparison.OrdinalIgnoreCase) &&
                node.InnerText.StartsWith("Faction_-", StringComparison.Ordinal))
                node.InnerText = factionId;
            else if ((node.Name.EndsWith("Ideo", StringComparison.OrdinalIgnoreCase) || node.Name == "ideoForConversion") &&
                node.InnerText.StartsWith("Ideo_-", StringComparison.Ordinal))
                node.InnerText = ideoId;
        }
        // FactionManager.Remove can clear the preview pawn's faction when the
        // native page closes. Its receiving placeholder must still be explicit.
        foreach (XmlNode pawn in doc.SelectNodes("/root/root/pawns/li"))
        {
            var faction = pawn.SelectSingleNode("faction") ?? pawn.AppendChild(doc.CreateElement("faction"));
            ((XmlElement)faction).RemoveAttribute("IsNull");
            faction.InnerText = factionId;
            var tracker = pawn.SelectSingleNode("ideo") ?? pawn.AppendChild(doc.CreateElement("ideo"));
            ((XmlElement)tracker).RemoveAttribute("IsNull");
            var ideology = tracker.SelectSingleNode("ideo") ?? tracker.AppendChild(doc.CreateElement("ideo"));
            ((XmlElement)ideology).RemoveAttribute("IsNull");
            ideology.InnerText = ideoId;
        }
    }

    internal static SharedMapPawnDraft Import(XmlDocument data)
    {
        var references = ScribeUtil.sharedCrossRefs.allObjectsByLoadID;
        var previousKeys = new HashSet<string>(references.Keys, StringComparer.Ordinal);
        try { return ImportCore(data); }
        catch
        {
            // PostLoadInit registers carried apparel/equipment even before its
            // pawn is spawned. Do not retain those lookups after a rejected draft.
            foreach (var key in references.Keys.Where(k => !previousKeys.Contains(k)).ToList())
            {
                if (references[key] is Thing thing && Multiplayer.ThingsById.TryGetValue(thing.thingIDNumber, out var registered) &&
                    ReferenceEquals(thing, registered))
                    Multiplayer.ThingsById.Unregister(thing);
                references.Remove(key);
            }
            throw;
        }
    }

    internal static XmlDocument Validate(byte[] data)
    {
        var xml = Decompress(data);
        var doc = ScribeUtil.LoadDocument(xml);
        var pawnNodes = doc.SelectNodes("/root/root/pawns/li");
        if (pawnNodes.Count != 3)
            throw new InvalidOperationException("The starting pawn draft must contain three colonists.");
        var ids = doc.SelectNodes("//id").Cast<XmlNode>().Select(id => id.InnerText).ToList();
        if (ids.Count < 3 || ids.Distinct(StringComparer.Ordinal).Count() != ids.Count)
            throw new InvalidOperationException("The draft contains missing or duplicated Thing IDs.");
        foreach (var id in ids)
            if (!Regex.IsMatch(id, @"-[1-9]\d*$"))
                throw new InvalidOperationException("The draft contains a live Thing ID, not a starting-pawn preview ID.");

        var numbers = new HashSet<int>();
        foreach (XmlNode pawn in pawnNodes)
        {
            var def = pawn["def"]?.InnerText;
            if (def.NullOrEmpty() || DefDatabase<ThingDef>.GetNamedSilentFail(def)?.race?.Humanlike != true ||
                pawn["kindDef"] == null || DefDatabase<PawnKindDef>.GetNamedSilentFail(pawn["kindDef"].InnerText)?.race?.defName != def ||
                pawn["id"] == null || pawn["map"] != null || pawn["ideo"]?["ideo"] == null ||
                pawn.SelectSingleNode("inventory/innerContainer/innerList/li | equipment/equipment/innerList/li | carryTracker/innerContainer/innerList/li") != null)
                throw new InvalidOperationException("Invalid starting pawn or unexpected equipment.");
            foreach (var tracker in new[] { "name", "healthTracker", "needs", "story", "ageTracker", "skills", "workSettings", "apparel" })
                if (pawn[tracker] is not { HasChildNodes: true })
                    throw new InvalidOperationException($"Missing pawn data: {tracker}");
        }
        foreach (XmlNode id in doc.SelectNodes("//id"))
        {
            var def = id.ParentNode["def"]?.InnerText;
            if (string.IsNullOrEmpty(def) || !id.InnerText.StartsWith(def, StringComparison.Ordinal) ||
                !int.TryParse(id.InnerText.Substring(def.Length), System.Globalization.NumberStyles.AllowLeadingSign,
                    System.Globalization.CultureInfo.InvariantCulture, out int number) || number >= 0 || !numbers.Add(number))
                throw new InvalidOperationException("Invalid starting thing ID.");
            if (id.ParentNode.ParentNode.Name == "innerList" &&
                (DefDatabase<ThingDef>.GetNamedSilentFail(def)?.IsApparel != true ||
                 id.ParentNode["stackCount"] is { InnerText: not "1" }))
                throw new InvalidOperationException("Invalid starting apparel.");
        }
        return doc;
    }

    static SharedMapPawnDraft ImportCore(XmlDocument doc)
    {
        var xml = ScribeUtil.XmlToByteArray(doc.DocumentElement);
        var pawnNodes = doc.SelectNodes("/root/root/pawns/li");
        // Scribe can log an error and drop a failed child instead of throwing.
        // Verify the serialized trackers survived before creating any faction.
        var expectedNeeds = pawnNodes.Cast<XmlNode>().Select(p => p.SelectNodes("needs/needs/li/def")
            .Cast<XmlNode>().Select(n => n.InnerText).OrderBy(n => n, StringComparer.Ordinal).ToArray()).ToArray();
        var expectedHediffs = pawnNodes.Cast<XmlNode>().Select(p => p.SelectNodes("healthTracker/hediffSet/hediffs/li/def")
            .Cast<XmlNode>().Select(n => n.InnerText).OrderBy(n => n, StringComparer.Ordinal).ToArray()).ToArray();
        var expectedGenes = pawnNodes.Cast<XmlNode>().Select(p => p.SelectNodes("genes/xenogenes/li/def | genes/endogenes/li/def")
            .Cast<XmlNode>().Select(n => n.InnerText).OrderBy(n => n, StringComparer.Ordinal).ToArray()).ToArray();
        var expectedIdeos = pawnNodes.Cast<XmlNode>().Select(p => p.SelectSingleNode("ideo/ideo")?.InnerText).ToArray();

        // Live-created ideologies are not automatically added to MP's Scribe
        // directory. Supply real world references, never local preview ideos.
        ScribeUtil.sharedCrossRefs.RegisterLoaded(Faction.OfPlayer);
        foreach (var ideo in Find.IdeoManager.IdeosListForReading.Where(i => i.id >= 0))
        {
            ScribeUtil.sharedCrossRefs.RegisterLoaded(ideo);
            foreach (var precept in ideo.PreceptsListForReading)
                ScribeUtil.sharedCrossRefs.RegisterLoaded(precept);
        }

        SharedMapPawnDraft draft;
        loading = true;
        try
        {
            draft = SharedMapScribe.Read<SharedMapPawnDraft>(xml);
        }
        finally
        {
            loading = false;
        }

        if (draft?.pawns?.Count != 3)
            throw new InvalidOperationException("The starting pawns could not be loaded.");

        for (int i = 0; i < draft.pawns.Count; i++)
        {
            var pawn = draft.pawns[i];
            if (pawn == null || pawn.Spawned || pawn.Dead || pawn.thingIDNumber <= 0 || !pawn.RaceProps.Humanlike ||
                pawn.Faction?.IsPlayer != true || pawn.ideo?.Ideo == null || pawn.needs == null || pawn.health == null ||
                pawn.ideo.Ideo.GetUniqueLoadID() != expectedIdeos[i] ||
                !expectedNeeds[i].SequenceEqual(pawn.needs.AllNeeds.Select(n => n.def.defName).OrderBy(n => n, StringComparer.Ordinal)) ||
                !expectedHediffs[i].SequenceEqual(pawn.health.hediffSet.hediffs.Select(h => h.def.defName).OrderBy(n => n, StringComparer.Ordinal)) ||
                !expectedGenes[i].SequenceEqual((pawn.genes?.GenesListForReading.Select(g => g.def.defName) ?? Enumerable.Empty<string>()).OrderBy(n => n, StringComparer.Ordinal)))
                throw new InvalidOperationException("A starting pawn lost health, needs or ideology data while loading. Faction creation was cancelled.");
        }

        return draft;
    }

    // Native commands are limited to 65535 bytes, including all arguments.
    // Compress the complete graph rather than splitting Scribe cross-references
    // across independently decoded SendPawn calls. Leave room for the DTO.
    internal static byte[] Compress(byte[] xml)
    {
        if (xml.Length > MaxXmlBytes)
            throw new InvalidOperationException("The starting pawn draft is too large.");
        using var output = new MemoryStream();
        using (var compressor = new GZipStream(output, CompressionMode.Compress, leaveOpen: true))
            compressor.Write(xml, 0, xml.Length);
        if (output.Length > MaxCompressedBytes)
            throw new InvalidOperationException("The starting pawn draft exceeds Multiplayer's command size limit.");
        return output.ToArray();
    }

    internal static byte[] Decompress(byte[] data)
    {
        if (data == null || data.Length == 0 || data.Length > MaxCompressedBytes)
            throw new InvalidOperationException("The starting pawn draft is missing or too large.");
        using var input = new MemoryStream(data);
        using var decompressor = new GZipStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = decompressor.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (output.Length + read > MaxXmlBytes)
                throw new InvalidOperationException("The starting pawn draft expands beyond its size limit.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }
}

// Pawn.ExposeData loads health before needs. In a live draft import, constructing
// initial needs can query an addiction whose drug need has not loaded yet.
// Saved needs already have levels: do not generate or initialize replacements
// while LoadingVars. Normal generation, save loading and later ticks are intact.
[HarmonyPatch(typeof(Pawn_NeedsTracker), nameof(Pawn_NeedsTracker.AddOrRemoveNeedsAsAppropriate))]
static class SharedMapDraftNeedsPatch
{
    static bool Prefix() => !SharedMapPawnDraft.loading || Scribe.mode != LoadSaveMode.LoadingVars;
}

[HarmonyPatch(typeof(Need), MethodType.Constructor, typeof(Pawn))]
static class SharedMapDraftNeedConstructorPatch
{
    static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
    {
        var initialize = AccessTools.Method(typeof(Need), nameof(Need.SetInitialLevel));
        var replacement = AccessTools.Method(typeof(SharedMapDraftNeedConstructorPatch), nameof(Initialize));
        int replaced = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(initialize))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = replacement;
                replaced++;
            }
            yield return instruction;
        }
        if (replaced != 1)
            throw new InvalidOperationException("The Need constructor changed; shared-map draft loading requires a compatibility update.");
    }

    static void Initialize(Need need)
    {
        if (!SharedMapPawnDraft.loading || Scribe.mode != LoadSaveMode.LoadingVars)
            need.SetInitialLevel();
    }
}
