using System.Collections.Generic;
using System.Linq;
using System.Text;
using Multiplayer.Client.Factions;
using Multiplayer.Client.Util;
using Multiplayer.Common.Networking.Packet;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace Multiplayer.Client
{
    public static class FactionSidebar
    {
        private static SidebarTabs currentTab = SidebarTabs.CreateFaction;

        private static string factionNameTextField;
        private static Color factionColor = new Color32(0x00, 0xBC, 0xD8, 255);
        private static bool setupNextMapFromTickZero;

        private static Vector2 joinFactionScroll;

        private enum SidebarTabs
        {
            CreateFaction,
            JoinFaction
        }

        public static void DoFactionSidebarContents(Rect inRect)
        {
            using var _ = MpStyle.Set(GameFont.Small);

            var tabs = new List<TabRecord>
            {
            new("MpCreateFaction".Translate(), () => currentTab = SidebarTabs.CreateFaction, currentTab == SidebarTabs.CreateFaction),
            new("MpJoinFaction".Translate(), () => currentTab = SidebarTabs.JoinFaction, currentTab == SidebarTabs.JoinFaction),
            };
            inRect.yMin += 35f;

            TabDrawer.DrawTabs(inRect, tabs);


            GUI.BeginGroup(new Rect(0, inRect.yMin, inRect.width, inRect.height));
            {
                Rect groupRect = inRect.AtZero();
                switch (currentTab)
                {
                    case SidebarTabs.CreateFaction:
                        DrawFactionCreator(groupRect);
                        break;
                    case SidebarTabs.JoinFaction:
                        DrawFactionChooser(groupRect);
                        break;
                }
            }
            GUI.EndGroup();
        }

        private static void DrawFactionChooser(Rect inRect)
        {
            var allPlayerFactions = RelationMenu.Grouped(Find.FactionManager.AllFactions.Where(f => PlayerRelations.Player(f) && !ColonyOwnership.Instance.Retired(f.loadID)));

            // Join Faction Headline
            inRect.yMin += 5f;
            using (MpStyle.Set(GameFont.Medium))
                Widgets.Label(inRect.Right(16), "MpJoinFaction".Translate());
            inRect.yMin += 25f + 5f;
            // END Join Faction Headline

            // Line
            float lineX = inRect.x + 16f;
            float lineY = inRect.yMin;
            float lineWidth = inRect.width - 32f;
            Widgets.DrawLineHorizontal(lineX, lineY, lineWidth);
            inRect.yMin += 5f;
            // END Line

            // Faction List
            Rect outRect = new Rect(0, inRect.yMin + 10, inRect.width - 16, inRect.height - 20);
            float height = allPlayerFactions.Sum(p => PlayerRelations.CanNegotiate(Faction.OfPlayer, p) ? 74 : 40);
            Rect viewRect = new Rect(0, 0, outRect.width - 16f, height);
            Widgets.BeginScrollView(outRect, ref joinFactionScroll, viewRect, true);

            float y = 0;
            int i = 0;

            foreach (var playerFaction in allPlayerFactions)
            {
                Rect entryRect = new Rect(16, y, viewRect.width - 16, 40);
                if (i % 2 == 0)
                    Widgets.DrawAltRect(entryRect);

                var nameRect = entryRect;
                nameRect.xMax -= 114f;
                if (ColonyKits.Of(playerFaction) is { Open: false } kit)
                {
                    nameRect.xMax -= 92f;
                    if (Widgets.ButtonText(new Rect(nameRect.xMax, y + 6f, 88f, 28f), kit.LabelCap))
                        Find.WindowStack.Add(new ColonyKitWindow(kit));
                }
                using (MpStyle.Set(TextAnchor.MiddleLeft))
                    LabelWithIcon(nameRect, playerFaction.Name.Truncate(nameRect.width - 40f), playerFaction.def.FactionIcon, playerFaction.Color, 0.6f);

                Rect joinButton = new Rect(entryRect.xMax - 75, entryRect.y + 5, 70, 40 - 10);
                if (Widgets.ButtonText(joinButton, "MpJoin".Translate()))
                {
                    var factionHome = SharedMapFactionArrival.FactionMaps(playerFaction).FirstOrDefault();
                    if (factionHome != null)
                    {
                        Current.Game.CurrentMap = factionHome;
                        Find.World.renderer.wantedMode = WorldRenderMode.None;
                    }

                    Multiplayer.Client.Send(
                        new ClientSetFactionPacket(Multiplayer.session.playerId, playerFaction.loadID));
                }

                Rect locateButton = new Rect(entryRect.xMax - 110, entryRect.y+7, 24, 24);
                if (Widgets.ButtonImage(locateButton, TexButton.OpenInspector))
                {
                    var factionHomes = SharedMapFactionArrival.FactionMaps(playerFaction).ToList();

                    if (factionHomes.Count == 1)
                    {
                        CameraJumper.TryJumpAndSelect(factionHomes[0].Parent, CameraJumper.MovementMode.Pan);
                    }
                    else if (factionHomes.Count > 1)
                    {
                        List<FloatMenuOption> list = new();
                        foreach (Map m in factionHomes)
                        {
                            if (!m.IsPocketMap)
                            {
                                string label = m.Parent.LabelCap;
                                if (GravshipUtility.TryGetNameOfGravshipOnMap(m, out string shipName))
                                    label += " (" + shipName + ")";

                                var capturedMap = m; // <-- Closure-safe
                                list.Add(new FloatMenuOption(label, () =>
                                {
                                    CameraJumper.TryJumpAndSelect(capturedMap.Parent, CameraJumper.MovementMode.Pan);
                                },
                                capturedMap.Parent.ExpandingIcon,
                                capturedMap.Parent.ExpandingIconColor));
                            }
                        }
                        Find.WindowStack.Add(new FloatMenu(list));
                    }
                }

                TooltipHandler.TipRegion(locateButton, "MpLocateOnMap".Translate());

                y += entryRect.height;
                if (PlayerRelations.CanNegotiate(Faction.OfPlayer, playerFaction))
                {
                    RelationMenu.Draw(new Rect(entryRect.x, y, entryRect.width, 30f), playerFaction);
                    y += 34;
                }
                i++;
            }
            Widgets.EndScrollView();
            // END Faction List
        }
        private static void DrawFactionCreator(Rect inRect)
        {
            // Create Faction Headline
            inRect.yMin += 5f;
            using (MpStyle.Set(GameFont.Medium))
                Widgets.Label(inRect.Right(16), "MpCreateFaction".Translate());
            inRect.yMin += 25f + 5f;
            // END Create Faction Headline

            // Line
            float lineX = inRect.x + 16f;
            float lineY = inRect.yMin;
            float lineWidth = inRect.width - 32f;
            Widgets.DrawLineHorizontal(lineX, lineY, lineWidth);
            inRect.yMin += 5f;
            // END Line

            // Row Settings
            float rowHeight = 25f;
            float spacing = 5f;

            Rect outRect = new Rect(0, inRect.yMin + 10, inRect.width - 16, inRect.height - 20);
            Rect viewRect = new Rect(16, outRect.y, outRect.width - 16f, 300);
            // END Row Settings

            // Faction Name Row
            float fieldWidth = 160f;

            viewRect.yMin += 5f;
            Vector2 labelSize = Text.CalcSize("MpFactionName".Translate());
            float labelWidth = labelSize.x;

            Rect factionNameRowRect = new Rect(
                viewRect.x,
                viewRect.y,
                viewRect.width,
                rowHeight
            );

            Rect labelRect = new Rect(
                factionNameRowRect.x,
                factionNameRowRect.y,
                labelWidth,
                rowHeight
            );
            using (MpStyle.Set(GameFont.Small))
                Widgets.Label(labelRect, "MpFactionName".Translate());

            Rect fieldRect = new Rect(
                factionNameRowRect.xMax - fieldWidth,
                factionNameRowRect.y,
                fieldWidth,
                rowHeight
            );
            factionNameTextField = Widgets.TextField(fieldRect, factionNameTextField);

            viewRect.yMin += rowHeight + spacing;
            // END Faction Name Row

            // Faction Color Picker
            rowHeight = 24f;
            float boxSize = 24f;

            Rect colorRowRect = new Rect(viewRect.x, viewRect.y, viewRect.width, rowHeight);

            Rect colorPreviewRect = new Rect(
                colorRowRect.xMax - boxSize,
                colorRowRect.y + (rowHeight - boxSize) / 2f,
                boxSize,
                boxSize
            );

            Rect colorPreviewlabelRect = new Rect(
              colorRowRect.x,
              colorRowRect.y,
              colorRowRect.width - boxSize - spacing,
              rowHeight
            );
            using (MpStyle.Set(GameFont.Small))
                Widgets.Label(colorPreviewlabelRect, "MpFactionColor".Translate());


            Widgets.DrawBoxSolid(colorPreviewRect, factionColor);
            Widgets.DrawBox(colorPreviewRect);
            Widgets.DrawHighlightIfMouseover(colorPreviewRect);

            if (Widgets.ButtonInvisible(colorPreviewRect))
            {
                Find.WindowStack.Add(new Dialog_ChooseFactionColor(color =>
                {
                    factionColor = color;
                },factionColor));
            }
            viewRect.yMin += rowHeight + spacing;
            // END Faction Color Picker

            // Default Map Time Row
            float checkSize = 24f;
            bool asyncTimeDisabled = !Multiplayer.GameComp.asyncTime;

            StringBuilder sb = new StringBuilder();
            if (asyncTimeDisabled)
            {
                sb.Append("MpAsyncTimeDisabled".Translate());
            }
            sb.AppendLine("MpDefaultMapTimeDesc1".Translate());
            sb.AppendLine("MpDefaultMapTimeDesc2".Translate());
            sb.AppendLine("MpDefaultMapTimeDesc3".Translate());

            Rect defaultMapTimeRowRect = new Rect(viewRect.x, viewRect.y, viewRect.width, rowHeight);

            Rect checkRect = new Rect(
                defaultMapTimeRowRect.xMax - checkSize,
                defaultMapTimeRowRect.y + (rowHeight - checkSize) / 2f,
                checkSize,
                checkSize
            );

            Rect defaultMapTimelabelRect = new Rect(
                defaultMapTimeRowRect.x,
                defaultMapTimeRowRect.y,
                defaultMapTimeRowRect.width - checkSize - spacing,
                rowHeight
            );

            using (MpStyle.Set(GameFont.Small))
                Widgets.Label(defaultMapTimelabelRect, "MpDefaultMapTime".Translate());

            MpUI.Checkbox(
                checkRect.position.x,
               checkRect.position.y,
               ref setupNextMapFromTickZero,
               asyncTimeDisabled,
               checkSize);

            TooltipHandler.TipRegion(defaultMapTimeRowRect, sb.ToString());

            viewRect.yMin += rowHeight + spacing;
            // END Default Map Time Row

            var tile = SelectedStartingTile();
            var sharedMap = Find.Maps.FirstOrDefault(m => m.Tile == tile && m.ParentFaction?.IsPlayer == true);
            var scenarioRect = new Rect(viewRect.x, viewRect.y, viewRect.width, 30f);
            var retry = Multiplayer.session.retryColony;
            if (retry != null && retry.data.startingTile == tile && retry.mapId == (sharedMap?.uniqueID ?? -1) &&
                SharedMapSetupLock.OwnerName == null)
            {
                if (Widgets.ButtonText(scenarioRect, "MpVersusRetryColony".Translate()))
                    retry.Retry(sharedMap, factionNameTextField, factionColor);
            }
            else
                Widgets.Label(scenarioRect, Find.Scenario.name);
            viewRect.yMin += scenarioRect.height + spacing;

            // Buttons
            float buttonHeight = 35f;

            Rect createFactionRect = new Rect(
                viewRect.x,
                viewRect.yMin + spacing + 5f,
                viewRect.width,
                buttonHeight
            );
            if (SharedMapSetupLock.OwnerName is { } owner)
                Widgets.Label(createFactionRect, "MpVersusSettingUp".Translate(owner));
            else if (Widgets.ButtonText(createFactionRect, "MpSettleFaction".Translate()))
            {
                if (sharedMap != null || FactionCreationCanBeStarted())
                    SharedMapFactionPages.Open(sharedMap, factionNameTextField, factionColor, tile, setupNextMapFromTickZero);
            }

            Rect selectRandomSiteRect = new Rect(
                viewRect.x,
                createFactionRect.yMax + spacing + 10f,
                viewRect.width,
                buttonHeight
            );
            if (Widgets.ButtonText(selectRandomSiteRect, "MpSelectRandomSite".Translate()))
            {
                SoundDefOf.Click.PlayOneShotOnCamera(null);
                if (ModsConfig.OdysseyActive && Rand.Bool)
                {
                    Find.WorldInterface.SelectedTile = TileFinder.RandomSettlementTileFor(Find.WorldGrid.Surface, Faction.OfPlayer, true, (PlanetTile x) => x.Tile.Landmark != null);
                }
                else
                {
                    Find.WorldInterface.SelectedTile = TileFinder.RandomStartingTile();
                }
                CameraJumper.TryJumpAndSelect(new GlobalTargetInfo(Find.WorldInterface.SelectedTile), CameraJumper.MovementMode.Pan);
            }

            Rect worldFactionsRect = new Rect(
             viewRect.x,
             selectRandomSiteRect.yMax + spacing,
             viewRect.width,
             buttonHeight
            );
            if (Widgets.ButtonText(worldFactionsRect, "MpWorldFactions".Translate()))
            {
                Find.WindowStack.Add(new Dialog_FactionDuringLanding());
            }
            // END Buttons
        }

        // Clicking a settlement icon selects its world object, not necessarily
        // the underlying tile. Prefer that explicit selection over a stale tile.
        private static PlanetTile SelectedStartingTile() =>
            Find.WorldSelector.SingleSelectedObject?.Tile ?? Find.WorldInterface.SelectedTile;

        private static bool FactionCreationCanBeStarted()
        {
            var tileError = new StringBuilder();
            var tile = SelectedStartingTile();

            if (string.IsNullOrWhiteSpace(factionNameTextField))
            {
                ShowRejectInputMessage("MpEmptyFactionName".Translate());
                return false;
            }
            else if (tile < 0)
            {
                ShowRejectInputMessage("MustSelectStartingSite".TranslateWithBackup("MustSelectLandingSite"));
                return false;
            }
            else if (!TileFinder.IsValidTileForNewSettlement(tile, tileError))
            {
                ShowRejectInputMessage(tileError.ToString());
                return false;
            }
            return true;
        }

        private static void ShowRejectInputMessage(string message)
        {
            Messages.Message(message, MessageTypeDefOf.RejectInput, historical: false);
        }
        public static void LabelWithIcon(Rect rect, string label, Texture2D labelIcon, Color iconColor, float labelIconScale = 1f)
        {
            float num = Mathf.Min((float)labelIcon.width, rect.height);
            Rect outerRect = new Rect(rect.x, rect.y, num, rect.height);
            rect.xMin += num;
            Color color = GUI.color;
            GUI.color = new Color(iconColor.r, iconColor.g, iconColor.b, iconColor.a * GUI.color.a);
            Widgets.DrawTextureFitted(outerRect, labelIcon, labelIconScale, 1f);
            GUI.color = color;
            Widgets.Label(rect, label);
        }
    }
}
