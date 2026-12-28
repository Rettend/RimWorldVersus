using System.Collections.Generic;
using System.Linq;
using Multiplayer.API;
using Multiplayer.Client.Factions;
using Multiplayer.Client.Patches;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Persistent;

public class GrowthMomentSession(Map location) : ExposableSession(location), ITickingSession
{
    static SessionManager Manager(Map map) => map == null ? Multiplayer.WorldComp.sessionManager : map.MpComp().sessionManager;

    public static GrowthMomentSession GetSessionFor(Pawn pawn)
    {
        var world = Manager(null).GetFirstOfType<GrowthMomentSession>(s => s.Pawn == pawn);
        if (world != null) return world;
        foreach (var map in Find.Maps)
            if (map.MpComp()?.sessionManager.GetFirstOfType<GrowthMomentSession>(s => s.Pawn == pawn) is { } session)
                return session;
        return null;
    }

    // There isn't a trait selected.
    public const int NullTraitIdx = -1; // intentionally the same as the "not found" return value for IndexOf

    // There's a chance to have a trait choice of "No Trait". It's represented by this
    public const int NoTraitTraitIdx = -2;

    private ChoiceLetter_GrowthMoment letter;
    public Pawn Pawn => letter?.pawn;
    internal static Faction Recipient(ChoiceLetter_GrowthMoment choice) =>
        FactionLetterStack.Recipient(choice) ?? choice.pawn?.Faction;
    internal Faction Owner => letter == null ? null : Recipient(letter);
    bool Visible => !PlayerRelations.Active || Owner == Multiplayer.RealPlayerFaction;
    public int traitIdx = NullTraitIdx;
    public List<int> passionIndexes = [];
    public bool uiDirty; // if true, received or sent an update

    public override bool IsCurrentlyPausing(Map map) => false;

    public override bool IsSessionValid => letter != null && !letter.ArchiveView && !Pawn.Dead;

    public override FloatMenuOption GetBlockingWindowOptions(ColonistBar.Entry entry)
    {
        if (!Visible || Map != entry.map) return null;
        return new FloatMenuOption("MpGrowthMomentSession".Translate(Pawn.Name.ToStringShort), OpenWindow);
    }

    public override Map Map { get; } = location;

    [SyncMethod]
    public void UpdateChoices(int traitIdx, List<int> passionIndexes)
    {
        if (!IsSessionValid || passionIndexes == null ||
            traitIdx < NoTraitTraitIdx || traitIdx == NoTraitTraitIdx && !letter.noTraitOptionShown ||
            traitIdx >= (letter.traitChoices?.Count ?? 0) ||
            passionIndexes.Any(i => i < 0 || i >= (letter.passionChoices?.Count ?? 0)) ||
            passionIndexes.Distinct().Count() != passionIndexes.Count) return;
        this.traitIdx = traitIdx;
        this.passionIndexes = passionIndexes;
        this.uiDirty = true;
    }

    public void OpenWindow()
    {
        if (!Visible || !IsSessionValid) return;
        if (!GrowthChoices.Ready(letter))
        {
            // A save from before eager generation can have a session but no options.
            if (Multiplayer.InInterface)
            {
                GrowthMomentWindow.OpenSessionWindow(letter);
                return;
            }
            letter.TrySetChoices();
        }
        var window = new GrowthMomentWindow(letter.text, letter);
        Find.WindowStack.Add(window);
    }

    public void Tick()
    {
        if (!IsSessionValid)
        {
            Manager(Map).RemoveSession(this);
            return;
        }

        if (!GrowthChoices.Ready(letter)) letter.TrySetChoices();
        if (!FactionLetterStack.Active && letter.TimeoutActive && letter.disappearAtTick <= LetterClock.Now(Map) + 1)
            CloseDialogsForExpiredLetters.ApplyDefault(letter);
    }

    internal void MoveToWorld()
    {
        if (!IsSessionValid) return;
        if (!FactionLetterStack.Active && Multiplayer.GameComp.asyncTime && letter.TimeoutActive)
            letter.disappearAtTick += LetterClock.Now(null) - LetterClock.Now(Map);
        LetterClock.Bind(letter, null);
        Manager(null).AddSession(new GrowthMomentSession(null)
        {
            letter = letter,
            traitIdx = traitIdx,
            passionIndexes = passionIndexes,
            uiDirty = true
        });
    }

    public override void ExposeData()
    {
        base.ExposeData();

        Scribe_References.Look(ref letter, "pawn");
        Scribe_Values.Look(ref traitIdx, "traitIdx");
        Scribe_Collections.Look(ref passionIndexes, "passionIndexes", LookMode.Value);
    }

    [SyncMethod]
    public static GrowthMomentSession TryAddSession(ChoiceLetter_GrowthMoment letter)
    {
        if (letter == null || letter.ArchiveView || letter.pawn.Dead) return null;
        letter.TrySetChoices();
        var pawn = letter.pawn;
        var sess = GetSessionFor(pawn);
        if (sess == null)
        {
            var map = pawn.MapHeld;
            var sessionManager = Manager(map);
            LetterClock.Bind(letter, map);
            sess = new GrowthMomentSession(map) { letter = letter };
            if (!sessionManager.AddSession(sess))
            {
                // Shouldn't happen if the session doesn't exist already, show an error just in case
                Log.Error(
                    $"Failed trying to created a session of type {nameof(GrowthMomentSession)} - prior session did not exist and creating session failed.");
                return null;
            }
        }

        return sess;
    }
}

public class GrowthMomentWindow : Dialog_GrowthMomentChoices
{
#nullable enable
    public GrowthMomentSession? Session => GrowthMomentSession.GetSessionFor(letter.pawn);

    public GrowthMomentWindow(TaggedString text, ChoiceLetter_GrowthMoment letter) : base(text, letter) =>
        UpdateChoicesFromSession();

    // 6: max number of available passions in vanilla rimworld
    private static List<SkillDef> tmpChosenPassions = new(capacity: 6);

    public override void DoWindowContents(Rect inRect)
    {
        var session = Session;
        if (session == null || !session.IsSessionValid || session.Pawn != letter.pawn ||
            PlayerRelations.Active && session.Owner != Multiplayer.RealPlayerFaction)
        {
            Close();
            return;
        }

        if (session.uiDirty) UpdateChoicesFromSession();

        var prevChosenTrait = chosenTrait;
        chosenPassions.CopyToList(tmpChosenPassions);
        base.DoWindowContents(inRect);
        if (chosenTrait != prevChosenTrait || !tmpChosenPassions.SequenceEqual(chosenPassions))
        {
            var traitIdx = chosenTrait == ChoiceLetter_GrowthMoment.NoTrait
                ? GrowthMomentSession.NoTraitTraitIdx
                : letter.traitChoices?.IndexOf(chosenTrait) ?? GrowthMomentSession.NullTraitIdx;
            var passionIndexes = chosenPassions.Select(passion => letter.passionChoices.IndexOf(passion)).ToList();
            session.UpdateChoices(traitIdx, passionIndexes);
        }
    }

    private void UpdateChoicesFromSession()
    {
        var session = Session;
        if (session == null) return;
        chosenTrait = session.traitIdx switch
        {
            GrowthMomentSession.NoTraitTraitIdx => ChoiceLetter_GrowthMoment.NoTrait,
            GrowthMomentSession.NullTraitIdx => null,
            var i when letter.traitChoices is { } traits && i >= 0 && i < traits.Count => traits[i],
            _ => null
        };

        chosenPassions.Clear();
        foreach (var passionIdx in session.passionIndexes ?? [])
            if (letter.passionChoices is { } passions && passionIdx >= 0 && passionIdx < passions.Count)
                chosenPassions.Add(passions[passionIdx]);

        session.uiDirty = false;
    }

    [MpPostfix(typeof(LetterStack), nameof(LetterStack.ReceiveLetter),
        [typeof(Letter), typeof(string), typeof(int), typeof(bool)])]
    static void ReceiveLetterPatch(LetterStack __instance, Letter let, int delayTicks)
    {
        if (Multiplayer.Client == null || delayTicks != 0 || let.ID < 0) return;
        if (let is ChoiceLetter_GrowthMoment letterGrowth && __instance.LettersListForReading.Contains(let))
            GrowthMomentSession.TryAddSession(letterGrowth);
    }

    [MpPrefix(typeof(WindowStack), nameof(WindowStack.Add), [typeof(Window)])]
    static bool WindowStackAddPatch(ref Window window)
    {
        if (Multiplayer.Client == null || window is not Dialog_GrowthMomentChoices dialog ||
            dialog.letter.ArchiveView || window is GrowthMomentWindow)
            return true;

        if (GrowthMomentSession.GetSessionFor(dialog.letter.pawn) is { } session)
            session.OpenWindow();
        else
            OpenSessionWindow(dialog.letter);

        return false;
    }

    [MpPrefix(typeof(ChoiceLetter_GrowthMoment), nameof(ChoiceLetter_GrowthMoment.MakeChoices))]
    static bool ValidateChoices(ChoiceLetter_GrowthMoment __instance, List<SkillDef>? skills, Trait? trait)
    {
        if (Multiplayer.Client == null || Multiplayer.InInterface) return true;
        if (__instance.ArchiveView || __instance.pawn.Dead) return false;
        if (!Multiplayer.ExecutingCmds) return true;
        if ((skills?.Count ?? 0) != System.Math.Min(__instance.passionGainsCount, __instance.passionChoices?.Count ?? 0) ||
            skills != null && (skills.Distinct().Count() != skills.Count || skills.Any(s =>
                s == null || __instance.passionChoices?.Contains(s) != true ||
                !ChoiceLetter_GrowthMoment.IsValidGrowthPassionOption(__instance.pawn, s, checkGenes: false)))) return false;
        if (trait == ChoiceLetter_GrowthMoment.NoTrait) return __instance.noTraitOptionShown;
        if (trait == null) return __instance.traitChoices.NullOrEmpty();
        return __instance.traitChoices?.Any(t => t.def == trait.def && t.Degree == trait.Degree) == true &&
            !__instance.pawn.story.traits.HasTrait(trait.def);
    }

    [MpPostfix(typeof(ChoiceLetter_GrowthMoment), nameof(ChoiceLetter_GrowthMoment.MakeChoices))]
    static void MakeChoicesPatch(ChoiceLetter_GrowthMoment __instance)
    {
        if (Multiplayer.Client == null) return;
        // The code would work fine without this patch, however, the dialog button under the colonist bar would be
        // removed only after a tick passed. Thanks to this patch, it is instant.
        if (!__instance.choiceMade) return;
        GrowthMomentSession.GetSessionFor(__instance.pawn)?.Tick();
    }

    [SyncMethod]
    internal static void OpenSessionWindow(ChoiceLetter_GrowthMoment letter)
    {
        var sess = GrowthMomentSession.TryAddSession(letter);
        if (Multiplayer.ExecutingCmds && TickPatch.currentExecutingCmdIssuedBySelf) sess?.OpenWindow();
    }
}
