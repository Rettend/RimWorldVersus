namespace Multiplayer.Client.Factions;

internal static class SharedWorkRules
{
    internal static bool TakesPrecedence(bool frame, int id, bool otherFrame, int otherId) =>
        frame != otherFrame ? frame : id < otherId;

    internal static bool CanClaim(bool assigned, bool freeSlot, bool ownBed, bool foreignOwner) =>
        assigned || freeSlot || ownBed && !foreignOwner;
}
