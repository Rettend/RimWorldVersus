using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Multiplayer.Client.AsyncTime;
using Multiplayer.Common;
using RimWorld.Planet;
using Verse;

namespace Multiplayer.Client;

// Only command IDs go into saved/synchronized state. Usernames belong to the live
// player list, which can differ during catch-up and must never be copied into it.
public class SharedPauseOverlayState(World world) : WorldComponent(world)
{
    List<SharedPauseMapAuthor> authors = new();

    public int GetAuthor(int mapId) => authors.FirstOrDefault(a => a.mapId == mapId)?.playerId
        ?? ScheduledCommand.NoPlayer;

    public void SetAuthor(int mapId, int playerId)
    {
        var author = authors.FirstOrDefault(a => a.mapId == mapId);
        if (playerId == ScheduledCommand.NoPlayer)
        {
            if (author != null)
                authors.Remove(author);
        }
        else if (author != null)
            author.playerId = playerId;
        else
            authors.Add(new SharedPauseMapAuthor { mapId = mapId, playerId = playerId });
    }

    public void Clear() => authors.Clear();

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_Collections.Look(ref authors, "sharedPauseAuthors", LookMode.Deep);
        authors ??= new();
    }
}

public class SharedPauseMapAuthor : IExposable
{
    public int mapId;
    public int playerId = ScheduledCommand.NoPlayer;

    public void ExposeData()
    {
        Scribe_Values.Look(ref mapId, "mapId");
        Scribe_Values.Look(ref playerId, "playerId", ScheduledCommand.NoPlayer);
    }
}

// TickPatch's issued-by-self flag is local-only and cannot identify a remote
// author. Keep the actual scheduled command in scope while its native handler runs.
[HarmonyPatch]
static class SharedPauseOverlayCommand
{
    internal static ScheduledCommand Current;

    static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(AsyncTimeComp), nameof(AsyncTimeComp.ExecuteCmd));
        yield return AccessTools.Method(typeof(AsyncWorldTimeComp), nameof(AsyncWorldTimeComp.ExecuteCmd));
    }

    static void Prefix(ScheduledCommand cmd, out ScheduledCommand __state)
    {
        __state = Current;
        Current = cmd;
    }

    static void Finalizer(ScheduledCommand __state) => Current = __state;
}

[HarmonyPatch(typeof(AsyncTimeComp), nameof(AsyncTimeComp.DesiredTimeSpeed), MethodType.Setter)]
static class SharedPauseOverlaySpeedChange
{
    static void Prefix(AsyncTimeComp __instance, out TimeSpeed __state) => __state = __instance.DesiredTimeSpeed;

    static void Postfix(AsyncTimeComp __instance, TimeSpeed value, TimeSpeed __state)
    {
        if (Multiplayer.Client == null)
            return;

        var state = Find.World?.GetComponent<SharedPauseOverlayState>();
        if (state == null)
            return;

        int mapId = __instance.TickableId;
        if (value != TimeSpeed.Paused)
        {
            state.SetAuthor(mapId, ScheduledCommand.NoPlayer);
            return;
        }

        var cmd = SharedPauseOverlayCommand.Current;
        bool manual = cmd != null && cmd.playerId != ScheduledCommand.NoPlayer &&
            cmd.type is CommandType.MapTimeSpeed or CommandType.GlobalTimeSpeed or CommandType.TimeSpeedVote;
        if (!manual)
        {
            // Automatic no-op pauses do not replace the author of an existing pause.
            if (__state != TimeSpeed.Paused || cmd?.type == CommandType.TimeSpeedVote)
                state.SetAuthor(mapId, ScheduledCommand.NoPlayer);
            return;
        }

        if (cmd.type != CommandType.TimeSpeedVote)
        {
            if (__state != TimeSpeed.Paused)
                state.SetAuthor(mapId, cmd.playerId);
            return;
        }

        int voteScope = Multiplayer.GameComp.asyncTime ? mapId : ScheduledCommand.Global;
        int author = state.GetAuthor(mapId);
        bool HasPauseVote(int playerId) => Multiplayer.GameComp.playerData.TryGetValue(playerId, out var data) &&
            data.GetTimeVoteOrNull(voteScope) == TimeVote.Paused;

        if (__state != TimeSpeed.Paused)
            state.SetAuthor(mapId, HasPauseVote(cmd.playerId) ? cmd.playerId : ScheduledCommand.NoPlayer);
        else if (author != ScheduledCommand.NoPlayer && !HasPauseVote(author))
        {
            // The first effective voter keeps credit until they withdraw their pause.
            // If others still hold it, choose a remaining blocker deterministically.
            int remaining = Multiplayer.GameComp.playerData.Keys.Where(HasPauseVote).OrderBy(id => id)
                .DefaultIfEmpty(ScheduledCommand.NoPlayer).First();
            state.SetAuthor(mapId, remaining);
        }
    }
}

// Native hosting deliberately starts paused. Player IDs are session-local and
// may be reused on rehosting, so this is not a continuation of an old author's pause.
[HarmonyPatch(typeof(HostUtil), "SetGameState")]
static class SharedPauseOverlayHostStart
{
    static void Postfix() => Find.World?.GetComponent<SharedPauseOverlayState>()?.Clear();
}
