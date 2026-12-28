using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

internal static class MintGear
{
    internal static void Check(Assembly game, Assembly mp)
    {
        var mint = mp.GetType("Multiplayer.Client.ModCompat.MintMenus", true);
        object New(string name) => RuntimeHelpers.GetUninitializedObject(game.GetType(name, true));
        FieldInfo Field(object obj, string name) => AccessTools.Field(obj.GetType(), name);
        object Call(string name, params object[] args) => AccessTools.Method(mint, name).Invoke(null, args);
        foreach (var command in new[] { "Order", "Stock", "Cancel" })
            if (!AccessTools.Method(mint, command).CustomAttributes.Any(a => a.AttributeType.Name == "SyncMethodAttribute"))
                throw new Exception($"Mint gear command {command} is not synchronized");

        var session = AccessTools.Field(mp.GetType("Multiplayer.Client.Multiplayer", true), "session");
        var state = RuntimeHelpers.GetUninitializedObject(session.FieldType);
        var client = AccessTools.Field(session.FieldType, "client");
        var connection = client.FieldType.Assembly.GetType("Multiplayer.Common.LiteNetConnection", true);
        client.SetValue(state, RuntimeHelpers.GetUninitializedObject(connection));
        var tracker = Activator.CreateInstance(game.GetType("RimWorld.Pawn_InventoryStockTracker", true));
        var entries = (IDictionary)Field(tracker, "stockEntries").GetValue(tracker);
        var group = New("Verse.InventoryStockGroupDef");
        var item = New("Verse.ThingDef");
        Field(group, "defaultThingDef").SetValue(group, item);
        var original = session.GetValue(null);
        try
        {
            session.SetValue(null, state);
            var actor = New("RimWorld.Faction");
            var def = New("RimWorld.FactionDef");
            Field(def, "isPlayer").SetValue(def, true);
            Field(actor, "def").SetValue(actor, def);
            var foreign = New("Verse.Pawn");
            Field(foreign, "factionInt").SetValue(foreign, New("RimWorld.Faction"));
            if ((bool)Call("Controlled", foreign, actor)) throw new Exception("Mint accepted a foreign pawn");

            var jobs = New("Verse.AI.Pawn_JobTracker");
            var current = New("Verse.AI.Job");
            var queued = New("Verse.AI.Job");
            Field(current, "loadID").SetValue(current, 42);
            Field(queued, "loadID").SetValue(queued, 43);
            Field(jobs, "curJob").SetValue(jobs, current);
            var queue = Activator.CreateInstance(game.GetType("Verse.AI.JobQueue", true));
            Field(jobs, "jobQueue").SetValue(jobs, queue);
            queue.GetType().GetMethod("EnqueueLast").Invoke(queue, [queued, null]);
            if (Call("FindJob", jobs, 42, false) != current || Call("FindJob", jobs, 43, true) != queued ||
                Call("FindJob", jobs, 43, false) != null || Call("FindJob", jobs, 42, true) != null ||
                Call("FindJob", jobs, 41, false) != null)
                throw new Exception("Mint cancellation matched a stale or different job");

            var preview = Call("PreviewStock", tracker, group);
            if (entries.Count != 0 || Field(preview, "thingDef").GetValue(preview) != item)
                throw new Exception("Mint browsing created or lost a default inventory stock entry");
            var live = New("RimWorld.InventoryStockEntry");
            entries.Add(group, live);
            var draft = Call("PreviewStock", tracker, group);
            Field(draft, "count").SetValue(draft, 3);
            if ((int)Field(live, "count").GetValue(live) != 0 || Field(draft, "group").GetValue(draft) != group)
                throw new Exception("Mint picker changed live inventory stock or lost its group");
            session.SetValue(null, null);
            if (Call("PreviewStock", tracker, group) != live)
                throw new Exception("Mint stock picker no longer edits the original entry in single player");
        }
        finally { session.SetValue(null, original); }
        Console.WriteLine("Mint gear: synced commands, foreign pawn, job identity, detached stock defaults and edits, single-player entry");
    }
}
