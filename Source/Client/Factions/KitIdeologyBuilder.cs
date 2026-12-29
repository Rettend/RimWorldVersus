using RimWorld;

namespace Multiplayer.Client.Factions;

public static class KitIdeologyBuilder
{
    // Runs in shared simulation for joiners, so every random choice must come from Verse.Rand.
    // The caller assigns it to the faction and adds it to IdeoManager.
    public static Ideo Create(ColonyKitDef kit, FactionDef faction) =>
        throw new System.NotImplementedException();
}
