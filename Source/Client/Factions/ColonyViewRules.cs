namespace Multiplayer.Client.Factions;

internal enum ColonyView { Hidden, Neutral, Allied }

internal static class ColonyViewRules
{
    internal static ColonyView Foreign(bool hostile, bool allied) =>
        hostile ? ColonyView.Hidden : allied ? ColonyView.Allied : ColonyView.Neutral;

    internal static bool IgnoreBlueprint(bool sameOwner, bool allied, bool loading) =>
        !sameOwner && (loading || !allied);

    internal static bool ShowZone(ColonyView view, bool hidden) => view != ColonyView.Hidden && !hidden;

    internal static bool EditSettings(ColonyView view, bool supported) => view == ColonyView.Allied && supported;

    internal static bool ShowOrder(ColonyView view, bool localTarget) => view == ColonyView.Allied && !localTarget;
}
