using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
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
    List<CustomXenotype> xenotypes = new();

    [ThreadStatic] internal static bool loading;

    public void ExposeData()
    {
        Scribe_Collections.Look(ref pawns, "pawns", LookMode.Deep);
        Scribe_Collections.Look(ref xenotypes, "xenotypes", LookMode.Deep);
        xenotypes ??= new();
    }

    internal void RegisterXenotypes()
    {
        if (xenotypes.Count == 0) return;
        var database = Current.Game.customXenotypeDatabase.customXenotypes;
        int before = database.Count;
        foreach (var custom in xenotypes)
            if (!database.Any(x => x.name == custom.name && x.inheritable == custom.inheritable &&
                                   x.IconDef == custom.IconDef && x.genes.Count == custom.genes.Count &&
                                   x.genes.All(custom.genes.Contains)))
                database.Add(custom);
        var affected = database.Count == before ? pawns : pawns.Concat(PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead);
        foreach (var pawn in affected)
            if (pawn.genes != null)
            {
                pawn.genes.cachedHasCustomXenotype = null;
                pawn.genes.cachedCustomXenotype = null;
            }
    }

    public static byte[] Export(List<Pawn> selectedPawns, ColonyKitDef kit = null)
    {
        if (selectedPawns.Count is < 1 or > 10 || selectedPawns.Any(p => p == null || p.Spawned || p.thingIDNumber >= 0))
            throw new InvalidOperationException("Select the starting colonists.");

        // This fragment has external faction and ideology references until normalization.
        var fragment = new XmlDocument();
        var draft = new SharedMapPawnDraft { pawns = selectedPawns };
        if (ModsConfig.BiotechActive)
            for (int i = 0; i < selectedPawns.Count; i++)
            {
                var custom = StartingPawnUtility.GetGenerationRequest(i).ForcedCustomXenotype;
                if (custom != null && !draft.xenotypes.Contains(custom)) draft.xenotypes.Add(custom);
            }
        fragment.LoadXml(Scribe.saver.DebugOutputFor(draft));
        var doc = new XmlDocument();
        var root = doc.AppendChild(doc.CreateElement("root")).AppendChild(doc.CreateElement("root"));
        foreach (XmlAttribute attribute in fragment.DocumentElement.Attributes)
            root.Attributes.Append((XmlAttribute)doc.ImportNode(attribute, true));
        foreach (XmlNode child in fragment.DocumentElement.ChildNodes)
            root.AppendChild(doc.ImportNode(child, true));
        if (kit != null) ((XmlElement)root).SetAttribute("kit", kit.defName);
        var faction = Find.FactionManager.AllFactions.First(f => f.IsPlayer && f != Multiplayer.WorldComp.spectatorFaction);
        PawnDraftXml.RemoveGear(doc);
        if (kit is { Open: false })
            PawnDraftXml.RemovePreviewAbilities(doc);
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

    internal static XmlDocument Validate(byte[] data, Scenario scenario, bool legacy)
    {
        var doc = ScribeUtil.LoadDocument(Decompress(data));
        if (legacy)
            PawnDraftXml.RemoveGear(doc);
        if (doc.SelectSingleNode("/root/root/@Class") is { } type &&
            type.Value != GenTypes.GetTypeNameWithoutIgnoredNamespaces(typeof(SharedMapPawnDraft)))
            throw new InvalidOperationException("Unexpected starting pawn draft type.");
        var placeholder = Find.FactionManager.AllFactions.First(f => f.IsPlayer && f != Multiplayer.WorldComp.spectatorFaction);
        var kind = scenario.playerFaction.factionDef.basicMemberKind;
        var customs = doc.SelectNodes("/root/root/xenotypes/*");
        if (customs.Count > doc.SelectNodes("/root/root/pawns/li").Count ||
            doc.SelectNodes("/root/root/xenotypes").Count > 1 || customs.Count > 0 && !ModsConfig.BiotechActive)
            throw new InvalidOperationException("Unexpected custom xenotypes.");
        foreach (XmlNode custom in customs)
        {
            if (custom.Name != "li" || custom.Attributes?["Class"] != null ||
                string.IsNullOrWhiteSpace(custom["name"]?.InnerText) ||
                custom["iconDef"] is { InnerText: not ("null" or "") } icon &&
                    DefDatabase<XenotypeIconDef>.GetNamedSilentFail(icon.InnerText) == null)
                throw new InvalidOperationException("Invalid custom xenotype.");
            foreach (XmlNode gene in custom.SelectNodes("genes/*"))
                if (DefDatabase<GeneDef>.GetNamedSilentFail(gene.InnerText) == null)
                    throw new InvalidOperationException("Unknown custom xenotype gene.");
        }
        foreach (var pawn in PawnDraftXml.Validate(doc, FactionCreator.GetStartingPawnsCountForScenario(scenario)))
        {
            if (kind?.race?.race?.Humanlike != true || pawn["def"].InnerText != kind.race.defName ||
                pawn["kindDef"].InnerText != kind.defName)
                throw new InvalidOperationException("Unexpected starting pawn kind.");
            if (pawn["faction"].InnerText != placeholder.GetUniqueLoadID() ||
                pawn["ideo"]["ideo"].InnerText != placeholder.ideos.PrimaryIdeo.GetUniqueLoadID())
                throw new InvalidOperationException("Unexpected starting faction or ideology.");
            PawnDraftXml.ValidateSkills(pawn, DefDatabase<SkillDef>.AllDefs.Select(skill => skill.defName));
            CheckDefs<TraitDef>(pawn, "story/traits/allTraits/li");
            CheckDefs<NeedDef>(pawn, "needs/needs/li");
            CheckDefs<HediffDef>(pawn, "healthTracker/hediffSet/hediffs/li");
            CheckDefs<GeneDef>(pawn, "genes/xenogenes/li | genes/endogenes/li");
        }
        return doc;
    }

    static void CheckDefs<T>(XmlNode pawn, string path) where T : Def, new()
    {
        foreach (XmlNode node in pawn.SelectNodes(path))
            if (node["def"] == null || DefDatabase<T>.GetNamedSilentFail(node["def"].InnerText) == null)
                throw new InvalidOperationException($"Invalid starting {typeof(T).Name}.");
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

        if (draft?.pawns?.Count != pawnNodes.Count)
            throw new InvalidOperationException("The starting pawns could not be loaded.");

        if (draft.xenotypes.Count != doc.SelectNodes("/root/root/xenotypes/li").Count ||
            draft.xenotypes.Any(x => x?.genes == null ||
                !draft.pawns.Any(p => p?.genes?.xenotypeName == x.name && GeneUtility.PawnIsCustomXenotype(p, x))))
            throw new InvalidOperationException("Custom xenotype does not match the starting colonists.");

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
