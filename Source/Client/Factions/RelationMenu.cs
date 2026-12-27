using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Response = Multiplayer.Client.Factions.RelationOffers.Action;

namespace Multiplayer.Client.Factions;

static class RelationMenu
{
    static readonly FactionRelationKind[] kinds = { FactionRelationKind.Ally, FactionRelationKind.Neutral, FactionRelationKind.Hostile };

    sealed class TitledMenu(List<FloatMenuOption> options, string heading) : FloatMenu(options, heading)
    {
        public override void ExtraOnGUI()
        {
            // FloatMenu positions its title separately, without clamping it to the screen.
            var menu = windowRect;
            Text.Font = GameFont.Small;
            float width = Mathf.Max(150f, 15f + Text.CalcSize(title).x);
            windowRect.x = Mathf.Min(menu.x, UI.screenWidth - width - TitleOffset.x);
            if (menu.y + TitleOffset.y < 0f) windowRect.y = menu.yMax - TitleOffset.y;
            try { base.ExtraOnGUI(); }
            finally { windowRect = menu; }
        }
    }

    static string Label(FactionRelationKind kind) => kind.GetLabelCap().Colorize(kind.GetColor());

    static string Choice(FactionRelationKind kind, FactionRelationKind current) => kind switch
    {
        FactionRelationKind.Ally => "MpVersusOfferAlliance",
        FactionRelationKind.Hostile => "MpVersusDeclareWar",
        _ => current == FactionRelationKind.Hostile ? "MpVersusOfferPeace" : "MpVersusEndAlliance"
    };

    public static Command_Action Command(Faction other)
    {
        var command = new Command_Action
        {
            defaultLabel = "MpVersusRelations".Translate(),
            defaultDesc = other.Name,
            icon = other.def.FactionIcon,
            groupKey = other.loadID,
            alsoClickIfOtherInGroupClicked = false,
            action = () => Open(other)
        };
        command.SetColorOverride(other.Color);
        return command;
    }

    public static void Draw(Rect rect, Faction other)
    {
        var actor = Faction.OfPlayer;
        var incoming = PlayerRelations.Current.offers.Pending(other, actor);
        var outgoing = PlayerRelations.Current.offers.Pending(actor, other);
        static string Offer(string key) => " (" + key.Translate().ToString().UncapitalizeFirst() + ")";

        var label = Label(actor.RelationKindWith(other));
        if (incoming != null)
            label += Offer(incoming.kind == FactionRelationKind.Ally ? "MpVersusAllianceOffer" : "MpVersusPeaceOffer");
        if (outgoing != null)
            label += Offer(outgoing.kind == FactionRelationKind.Ally ? "MpVersusAllianceSent" : "MpVersusPeaceSent");
        if (Widgets.ButtonText(rect, label)) Open(other);
    }

    public static void Open(Faction other)
    {
        var actor = Faction.OfPlayer;
        if (!PlayerRelations.CanNegotiate(actor, other)) return;
        var options = new List<FloatMenuOption>();
        var incoming = PlayerRelations.Current.offers.Pending(other, actor);
        var outgoing = PlayerRelations.Current.offers.Pending(actor, other);
        void Add(string key, FactionRelationKind kind, Response action)
        {
            options.Add(new FloatMenuOption(action is Response.Choose or Response.Accept
                    ? key.Translate().ToString().Colorize(kind.GetColor()) : key.Translate().ToString(),
                () => PlayerRelations.Respond(other, kind, action)));
        }
        if (incoming != null)
        {
            Add(incoming.kind == FactionRelationKind.Ally ? "MpVersusAcceptAlliance" : "MpVersusAcceptPeace", incoming.kind, Response.Accept);
            Add("MpVersusDecline", incoming.kind, Response.Decline);
        }
        if (outgoing != null) Add("MpVersusWithdraw", outgoing.kind, Response.Withdraw);
        var current = actor.RelationKindWith(other);
        foreach (var kind in kinds)
            if (kind != current && kind != incoming?.kind && kind != outgoing?.kind)
                Add(Choice(kind, current), kind, Response.Choose);
        Find.WindowStack.Add(new TitledMenu(options, other.Name));
    }

    public static void Setup(Rect rect, Faction[] players, int[] choices)
    {
        if (!Widgets.ButtonText(new Rect(rect.center.x - 75f, rect.y, 170f, 32f), "MpVersusRelations".Translate())) return;
        var options = players.Select((player, index) =>
        {
            var title = player.Name + ": " + Label((FactionRelationKind)choices[index]);
            return new FloatMenuOption(title, () =>
            {
                var actions = kinds.Select(kind => new FloatMenuOption(
                    kind == FactionRelationKind.Neutral ? Label(kind) :
                        Choice(kind, FactionRelationKind.Neutral).Translate().ToString().Colorize(kind.GetColor()),
                    () => choices[index] = (int)kind)).ToList();
                Find.WindowStack.Add(new TitledMenu(actions, title));
            });
        }).ToList();
        if (options.Count > 0) Find.WindowStack.Add(new FloatMenu(options));
    }
}