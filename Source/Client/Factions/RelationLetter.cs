using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Response = Multiplayer.Client.Factions.RelationOffers.Action;

namespace Multiplayer.Client.Factions;

public sealed class RelationLetter : ChoiceLetter
{
    int from, to;
    bool proposal;
    FactionRelationKind kind;

    public static void Send(Faction sender, Faction recipient, FactionRelationKind kind, bool proposal, TaggedString text)
    {
        int a = sender.loadID, b = recipient.loadID;
        var stack = Find.LetterStack;
        foreach (var previous in stack.letters.OfType<RelationLetter>().Where(l =>
                     l.proposal && (l.from == a && l.to == b || l.from == b && l.to == a)).ToList())
            stack.RemoveLetter(previous);

        stack.ReceiveLetter(new RelationLetter
        {
            ID = Find.UniqueIDsManager.GetNextLetterID(),
            def = LetterDefOf.NeutralEvent,
            Label = (proposal ? kind == FactionRelationKind.Ally ? "MpVersusAllianceOffer" : "MpVersusPeaceOffer" : "MpVersusRelations").Translate(),
            Text = text,
            relatedFaction = sender == Faction.OfPlayer ? recipient : sender,
            from = a, to = b, proposal = proposal, kind = kind
        });
    }

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_Values.Look(ref from, "from");
        Scribe_Values.Look(ref to, "to");
        Scribe_Values.Look(ref proposal, "proposal");
        Scribe_Values.Look(ref kind, "kind");
    }

    bool Pending => Faction.OfPlayer.loadID == to && relatedFaction?.loadID == from &&
        PlayerRelations.CanNegotiate(Faction.OfPlayer, relatedFaction) &&
        PlayerRelations.Current.offers.Pending(relatedFaction, Faction.OfPlayer) is { } offer &&
        offer.from == from && offer.kind == kind;

    public override bool CanShowInLetterStack => !proposal || Pending;

    public override IEnumerable<DiaOption> Choices
    {
        get
        {
            if (proposal && !ArchivedOnly && Pending)
            {
                yield return Answer(kind == FactionRelationKind.Ally ? "MpVersusAcceptAlliance" : "MpVersusAcceptPeace", Response.Accept);
                yield return Answer("MpVersusDecline", Response.Decline);
            }
            yield return Option_Close;
        }
    }

    DiaOption Answer(string key, Response response) => new(key.Translate())
    {
        resolveTree = true,
        action = () =>
        {
            if (!ArchivedOnly && Pending)
                RelationMenu.Respond(relatedFaction, kind, response, key);
        }
    };

    public override void DrawButtonAt(float topY)
    {
        var rect = new Rect(UI.screenWidth - DrawWidth - 12f, topY, DrawWidth, DrawHeight);
        if (Event.current.type == EventType.MouseDown && Event.current.button == 1 && Mouse.IsOver(rect))
        {
            Find.LetterStack.RemoveLetter(this);
            Event.current.Use();
        }
        else if (Widgets.ButtonImage(rect, relatedFaction?.def.FactionIcon ?? def.Icon, relatedFaction?.Color ?? Color.white))
            OpenLetter();
    }
}
