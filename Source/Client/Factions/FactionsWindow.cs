using System;
using System.Linq;
using Multiplayer.Client.Util;
using Multiplayer.Common.Networking.Packet;
using RimWorld;
using UnityEngine;
using Verse;

namespace Multiplayer.Client.Factions;

public class FactionsWindow : Window
{
    public override Vector2 InitialSize { get; } = new(700, 600);

    private static Vector2 scroll;

    public FactionsWindow()
    {
        doCloseX = true;
    }

    public override void DoWindowContents(Rect inRect)
    {
        var group = DragAndDropWidget.NewGroup();

        Layouter.BeginArea(inRect);
        if (SharedMapSetupLock.OwnerName is { } owner)
        {
            var session = Multiplayer.session;
            Layouter.BeginHorizontal();
            Layouter.Label("MpVersusSettingUp".Translate(owner));
            if (Multiplayer.LocalServer != null && Layouter.Button("MpVersusCancelSetup".Translate(), 140f, 28f))
                Multiplayer.Client.Send(new ClientSharedMapSetupPacket(false, 0, session.setupRequest, cancelOwner: session.setupOwner));
            Layouter.EndHorizontal();
        }
        Layouter.BeginScroll(ref scroll, spacing: 0f);

        var factions = RelationMenu.Grouped(Find.FactionManager.AllFactions.Where(f => f.IsPlayer && !ColonyOwnership.Instance.Retired(f.loadID)));

        void DrawFactionInLastRect(Faction faction)
        {
            DragAndDropWidget.DropArea(group, Layouter.LastRect(), playerId =>
            {
                var player = Multiplayer.session.GetPlayerInfo((int)playerId);
                if (player == null || Multiplayer.LocalServer == null)
                    return;
                if (faction == Multiplayer.WorldComp.spectatorFaction)
                    Multiplayer.Client.Send(new ClientSetFactionPacket(player.id, faction.loadID));
                else
                    Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                        "MpVersusGiveColony".Translate(faction.Name, player.username),
                        () => Multiplayer.Client.Send(new ClientSetFactionPacket(player.id, faction.loadID, transfer: true))));
            }, null);

            Layouter.BeginVerticalInLastRect(spacing: 1f);

            Layouter.BeginHorizontal();
            {
                Layouter.BeginVertical(spacing: 0f, false);
                Layouter.Rect(0f, 5f);

                if (Layouter.Button(">", 20f, 20f))
                    Multiplayer.Client.Send(new ClientSetFactionPacket(Multiplayer.session.playerId, faction.loadID));

                TooltipHandler.TipRegion(Layouter.LastRect(), "Switch faction");

                Layouter.EndVertical();

                using (MpStyle.Set(GameFont.Medium))
                    Layouter.Label(faction.Name);

                if (ColonyKits.Of(faction) is { Open: false } kit && Layouter.Button(kit.LabelCap, 88f, 26f))
                    Find.WindowStack.Add(new ColonyKitWindow(kit));

                var colorRect = Layouter.Rect(20f, 20f);
                Widgets.DrawBoxSolid(colorRect.ContractedBy(2f), faction.Color);
                Widgets.DrawBox(colorRect);
                bool editable = !PlayerRelations.Active || faction == Multiplayer.RealPlayerFaction && PlayerRelations.Player(faction);
                if (editable) Widgets.DrawHighlightIfMouseover(colorRect);

                if (editable && Widgets.ButtonInvisible(colorRect))
                {
                    Find.WindowStack.Add(new Dialog_ChooseFactionColor(color =>
                    {
                        FactionCreator.ChangeFactionColor(faction, color);
                    }, faction.Color));
                }

                if (editable) TooltipHandler.TipRegion(colorRect, "MpChangeFactionColor".Translate());
            }
            Layouter.EndHorizontal();

            if (PlayerRelations.CanNegotiate(Faction.OfPlayer, faction))
                RelationMenu.Draw(Layouter.FixedHeight(32f), faction);

            foreach (var p in Multiplayer.session.players)
            {
                if (p.factionId != faction.loadID)
                    continue;

                var rect = Layouter.ContentRect(p.username);

                if (Multiplayer.LocalServer != null && DragAndDropWidget.Draggable(group, rect, p.id))
                    Widgets.Label(rect with { position = Event.current.mousePosition }, p.username);
                else
                    Widgets.Label(rect, p.username);
            }

            Layouter.EndVertical();
        }

        for (int i = 0; i < factions.Count; i++)
        {
            Layouter.BeginHorizontal();

            float height = 23 * Multiplayer.session.players.Count(p => p.factionId == factions[i].loadID) + 67f;
            if (i + 1 < factions.Count)
                height = Math.Max(23 * Multiplayer.session.players.Count(p => p.factionId == factions[i+1].loadID) + 67f, height);
            height = Math.Max(200, height);

            Layouter.FixedHeight(height);
            DrawFactionInLastRect(factions[i]);
            i++;

            Layouter.FixedHeight(height);
            if (i < factions.Count) DrawFactionInLastRect(factions[i]);

            Layouter.EndHorizontal();
        }

        Layouter.EndScroll();
        Layouter.EndArea();
    }
}
