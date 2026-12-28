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

    internal static List<Faction> Grouped(IEnumerable<Faction> factions)
    {
        var list = factions.OrderBy(f => f.loadID).ToList();
        if (!PlayerRelations.Active) return list;
        int First(Faction f) => list.First(p => p == f || PlayerRelations.Pair(f, p) &&
            p.RelationKindWith(f) == FactionRelationKind.Ally).loadID;
        int own = list.Contains(Faction.OfPlayer) ? First(Faction.OfPlayer) : -1;
        return list.OrderBy(f => First(f) == own ? -1 : First(f)).ToList();
    }

    static string Name(int id) => Find.FactionManager.GetById(id).Name;
    static string Names(IEnumerable<int> ids) => string.Join(", ", ids.Select(Name));

    internal static void Respond(Faction other, FactionRelationKind kind, Response action, string key)
    {
        var actor = Faction.OfPlayer;
        if (!PlayerRelations.CanNegotiate(actor, other)) return;
        void Send() => PlayerRelations.Respond(other, kind, action);
        if (action is Response.Decline or Response.Withdraw)
        {
            Send();
            return;
        }

        int a = actor.loadID, b = other.loadID;
        var groups = PlayerRelations.Groups();
        var left = groups.Members(a);
        var right = groups.Members(b);
        var lines = new List<string>();
        if (kind == FactionRelationKind.Ally)
        {
            if (groups.Blocker(a, b) != null) return;
            if (right.Length > 1)
                lines.Add("MpVersusAlsoAllies".Translate(Names(right.Where(id => id != b))));
            if (left.Length > 1)
                lines.Add("MpVersusAlsoJoining".Translate(Names(left.Where(id => id != a))));
            groups.Choose(a, b, kind);
            var wars = groups.Changes().Where(c => c.After == FactionRelationKind.Hostile).ToList();
            void Wars(int id, string label)
            {
                var enemies = wars.Where(c => c.A == id || c.B == id).Select(c => c.A == id ? c.B : c.A).ToList();
                if (enemies.Count != 0) lines.Add(label.Translate(Names(enemies)));
            }
            Wars(a, "MpVersusAlsoWar");
            Wars(b, "MpVersusTheirWar");
            lines.Add("MpVersusSharedResearch".Translate());
        }
        else if (groups.Relation(a, b) == FactionRelationKind.Ally)
        {
            if (right.Length > 2)
            {
                var others = Names(right.Where(id => id != a));
                lines.Add("MpVersusLeave".Translate(others));
                if (kind == FactionRelationKind.Hostile)
                    lines.Add("MpVersusWarSides".Translate(actor.Name, others));
            }
        }
        else if (left.Length > 1 || right.Length > 1)
            lines.Add((kind == FactionRelationKind.Hostile ? "MpVersusWarSides" : "MpVersusPeaceSides")
                .Translate(Names(left), Names(right)));

        if (lines.Count == 0) Send();
        else Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(string.Join("\n", lines), Send,
            title: key.Translate() + ": " + other.Name));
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
                () => Respond(other, kind, action, key)));
        }
        if (incoming != null)
        {
            Add(incoming.kind == FactionRelationKind.Ally ? "MpVersusAcceptAlliance" : "MpVersusAcceptPeace", incoming.kind, Response.Accept);
            Add("MpVersusDecline", incoming.kind, Response.Decline);
        }
        if (outgoing != null) Add("MpVersusWithdraw", outgoing.kind, Response.Withdraw);
        var current = actor.RelationKindWith(other);
        var blocker = PlayerRelations.Groups().Blocker(actor.loadID, other.loadID);
        foreach (var kind in kinds)
            if (kind == FactionRelationKind.Ally && blocker is int id)
                options.Add(new FloatMenuOption("MpVersusOfferAlliance".Translate() + " (" + "MpVersusAtWarWith".Translate(Name(id)) + ")", null));
            else if (kind != current && kind != incoming?.kind && kind != outgoing?.kind)
                Add(Choice(kind, current), kind, Response.Choose);
        Find.WindowStack.Add(new TitledMenu(options, other.Name));
    }

    public static void Setup(Rect rect, Faction[] players, int[] choices)
    {
        if (!Widgets.ButtonText(new Rect(rect.center.x - 75f, rect.y, 170f, 32f), "MpVersusRelations".Translate())) return;
        var groups = PlayerRelations.Groups();
        var indices = Enumerable.Range(0, players.Length).ToList();
        var options = indices.GroupBy(i => groups.Members(players[i].loadID)[0]).Select(group =>
        {
            int id = players[group.First()].loadID;
            var title = Names(group.Select(i => players[i].loadID)) + ": " + Label((FactionRelationKind)choices[group.First()]);
            return new FloatMenuOption(title, () =>
            {
                var actions = new List<FloatMenuOption>();
                foreach (var kind in kinds)
                {
                    var label = kind == FactionRelationKind.Neutral ? Label(kind) :
                        Choice(kind, FactionRelationKind.Neutral).Translate().ToString().Colorize(kind.GetColor());
                    if (kind == FactionRelationKind.Ally)
                    {
                        var enemies = indices.Where(i => groups.Relation(id, players[i].loadID) == FactionRelationKind.Hostile);
                        int conflict = enemies.Where(i => choices[i] == (int)FactionRelationKind.Ally).DefaultIfEmpty(-1).First();
                        if (conflict >= 0)
                        {
                            actions.Add(new FloatMenuOption(label + " (" + "MpVersusAtWarWith".Translate(players[conflict].Name) + ")", null));
                            continue;
                        }
                        var wars = enemies.Where(i => choices[i] != (int)FactionRelationKind.Hostile).Select(i => players[i].loadID).ToList();
                        if (wars.Count > 0) label += "\n" + "MpVersusAlsoWar".Translate(Names(wars));
                    }
                    actions.Add(new FloatMenuOption(label, () =>
                    {
                        foreach (int i in group) choices[i] = (int)kind;
                    }));
                }
                Find.WindowStack.Add(new TitledMenu(actions, title));
            });
        }).ToList();
        if (options.Count > 0) Find.WindowStack.Add(new FloatMenu(options));
    }
}