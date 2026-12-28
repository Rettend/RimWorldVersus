using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Multiplayer.Client.Factions;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class Yart
{
    private const string Queue = "YART.Data.ResearchQueueManager";
    private const string Registry = "YART.Data.ChannelRegistry";
    private const string Tab = "YART.MainTabWindow_YART";
    private static Type queueType;
    private static MethodInfo getQueue;
    private static Func<IEnumerable> channels;
    private static Func<ResearchProjectDef, object> channelOf;
    private static Action invalidate;
    private static bool repeating;

    internal static ModPatches Prepare(Assembly assembly)
    {
        var plan = Resolve(assembly);
        foreach (var method in assembly.GetType("YART.Compat.MultiplayerCompat", true).GetMethods())
            if (method.Name.StartsWith("Cmd_", StringComparison.Ordinal) && !Sync.methodBaseToInternalId.ContainsKey(method))
                throw new InvalidOperationException($"YART didn't register {method.Name} with Multiplayer.");

        getQueue = plan.Method(Queue, "GetQueue", "IReadOnlyList`1(ResearchChannel)");
        channels = (Func<IEnumerable>)plan.Method(Registry, "get_All", "static IReadOnlyList`1()")
            .CreateDelegate(typeof(Func<IEnumerable>));
        channelOf = (Func<ResearchProjectDef, object>)plan.Method(Registry, "Of", "static ResearchChannel(ResearchProjectDef)")
            .CreateDelegate(typeof(Func<ResearchProjectDef, object>));
        invalidate = (Action)plan.Method("YART.Data.ResearchNode", "InvalidateAllStates", "static Void()")
            .CreateDelegate(typeof(Action));
        queueType = assembly.GetType(Queue, true);
        return plan;
    }

    internal static ModPatches Resolve(Assembly assembly)
    {
        if (assembly.ManifestModule.ModuleVersionId != new Guid("26e2b2d4-401a-4ec6-a4d7-371d54e1f8a1"))
            throw new InvalidOperationException("Unreviewed YART build; check queue actions and persistence.");
        var plan = new ModPatches(assembly, typeof(Yart));
        plan.Add(Queue, "GameComponentTick", "Void()", prefix: nameof(Tick));
        plan.Add(Queue, "LoadedGame", "Void()", prefix: nameof(Loaded));
        plan.Add(Queue, "ChannelOf", "static ResearchChannel(ResearchProjectDef)", prefix: nameof(Channel));
        plan.Native(typeof(ResearchProjectDef), nameof(ResearchProjectDef.CanBeResearchedAt), prefix: nameof(OwnBench));

        // SyncTemplates returns early on local vanilla clicks, but Harmony still runs postfixes.
        foreach (string method in new[] { "FinishProject", "SetCurrentProject", "StopProject" })
            plan.Add($"YART.ResearchManager_{method}_Patch", "Postfix",
                method == "FinishProject" ? "static Void(ResearchProjectDef,Boolean)" : "static Void(ResearchProjectDef)",
                prefix: nameof(ApplyNotification));
        plan.Add("YART.ResearchManager_FinishProject_Patch", "Prefix", "static Void(ResearchProjectDef,Boolean&,Boolean&)",
            reads: [plan.Filter("YART.YARTModSettings", "completionLetterInsteadOfDialog", 1, nameof(UseLetter))]);

        void HideDevTools(List<CodeInstruction> il) => ModPatches.Replace(il, OpCodes.Call, "Verse.Prefs.get_DevMode", 1,
            AccessTools.Method(typeof(Yart), nameof(DevMode)));
        plan.Add(Tab, "DoQueueBar", "Void(Rect,Single)", change: HideDevTools);
        plan.Add(Tab, "DrawTechprintBlock", "Single(ResearchNode,Single,Single,Single)", change: HideDevTools);
        return plan;
    }

    internal static GameComponent CurrentQueue() => queueType == null ? null : Current.Game.GetComponent(queueType);

    internal static GameComponent NewQueue()
    {
        if (queueType == null) return null;
        var queue = (GameComponent)Activator.CreateInstance(queueType, Current.Game);
        // GetQueue lazily inserts keys. UI reads must never decide TryStartAllHeads iteration order.
        foreach (var channel in channels())
            getQueue.Invoke(queue, [channel]);
        return queue;
    }

    internal static void Expose(ref GameComponent queue)
    {
        if (queueType == null) return;
        Scribe_Deep.Look(ref queue, "yartQueue", Current.Game);
        if (Scribe.mode == LoadSaveMode.LoadingVars) queue ??= NewQueue();
    }

    // YART.Instance and the native save both read this slot. Only other factions are deep-saved above.
    internal static void Select(List<GameComponent> components, GameComponent queue, ref int index)
    {
        if (index < 0 || index >= components.Count || components[index]?.GetType() != queue.GetType())
        {
            index = 0;
            while (index < components.Count && components[index]?.GetType() != queue.GetType()) index++;
            if (index == components.Count)
            {
                components.Add(queue);
                return;
            }
        }
        if (components[index] != queue) components[index] = queue;
    }

    internal static void InvalidateView() => invalidate?.Invoke();

    private static bool Tick()
    {
        if (!PlayerRelations.Active || repeating) return true;
        if (Find.TickManager.TicksGame % 250 != 0) return false;
        return FactionRepeater.Template(Multiplayer.WorldComp.factionData,
            data => data.researchQueue.GameComponentTick(), null, ref repeating, allMaps: true);
    }

    private static bool Loaded() => !PlayerRelations.Active || FactionRepeater.Template(Multiplayer.WorldComp.factionData,
        data => data.researchQueue.LoadedGame(), null, ref repeating);

    private static bool Channel(ResearchProjectDef __0, ref object __result)
    {
        if (Multiplayer.Client == null) return true;
        __result = channelOf(__0);
        return false;
    }

    private static bool OwnBench(Building_ResearchBench __0) => !PlayerRelations.Active || __0.Faction == Faction.OfPlayer ||
        PlayerRelations.Allied(Faction.OfPlayer, __0.Faction);
    private static bool ApplyNotification() => !Multiplayer.InInterface;
    private static bool UseLetter(bool enabled) => Multiplayer.Client == null ? enabled : !PlayerRelations.Active;
    private static bool DevMode() => Multiplayer.Client == null && Prefs.DevMode;
}
