using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;

internal static class ColonyChecks
{
    internal static void Quests(Assembly game, Assembly mp)
    {
        Type Client(string name) => mp.GetType("Multiplayer.Client." + name, true);
        object New(string name) => RuntimeHelpers.GetUninitializedObject(game.GetType(name, true));
        var state = RuntimeHelpers.GetUninitializedObject(Client("MultiplayerGame"));
        var lookup = AccessTools.Method(Client("Factions.ColonyQuestCache"), "For");
        var def = New("RimWorld.QuestScriptDef");
        var map = New("Verse.Map");
        var a = New("RimWorld.Faction");
        var b = New("RimWorld.Faction");
        object Cache(object target, object faction) => lookup.Invoke(null, [state, def, target, faction]);
        var first = Cache(map, a);
        if (Cache(map, b) == first || Cache(New("Verse.Map"), a) == first || Cache(null, a) == first ||
            Cache(map, null) == first || Cache(map, a) != first)
            throw new Exception("Quest eligibility cache leaked or lost a context");

        void Set(object obj, string name, object value) => AccessTools.Field(obj.GetType(), name).SetValue(obj, value);
        var existing = New("RimWorld.Quest");
        Set(existing, "root", def);
        Set(existing, "appearanceTick", 50000);
        var next = New("RimWorld.QuestScriptDef");
        var incident = New("RimWorld.IncidentDef");
        Set(incident, "questScriptDef", def);
        var props = New("RimWorld.StorytellerCompProperties_SingleOnceFixed");
        Set(props, "incident", incident);
        var comp = New("RimWorld.StorytellerComp_SingleOnceFixed");
        Set(comp, "props", props);
        var blocks = AccessTools.Method(Client("Factions.ColonyQuestLimits+FixedDayQuests"), "Blocks");
        var comps = (IList)Activator.CreateInstance(blocks.GetParameters()[3].ParameterType);
        bool Blocks(object root, int tick) => (bool)blocks.Invoke(null, [existing, root, tick, comps]);
        if (Blocks(next, 50000)) throw new Exception("Unrelated quest delayed fixed-day offer");
        comps.Add(comp);
        if (!Blocks(next, 229999) || Blocks(next, 230000) || !Blocks(def, 230000))
            throw new Exception("Fixed-day quest cooldown or uniqueness failed");

        var ownership = Client("Factions.ColonyOwnership");
        var records = Activator.CreateInstance(ownership, [null]);
        var set = AccessTools.Method(ownership, "Set");
        var owner = Activator.CreateInstance(set.GetParameters()[1].ParameterType, ["Founder", 0UL, false]);
        int Joined(int id) => (int)AccessTools.Method(ownership, "JoinedTick").Invoke(records, [id]);
        set.Invoke(records, [1, owner, null]);
        if (Joined(1) != 0) throw new Exception("Legacy founder acquired a join date");
        set.Invoke(records, [1, owner, 200000]);
        var rollback = (Action)AccessTools.Method(ownership, "Snapshot").Invoke(records, []);
        set.Invoke(records, [1, owner, null]);
        set.Invoke(records, [2, owner, 400000]);
        if (Joined(1) != 200000 || Joined(2) != 400000) throw new Exception("Founding date lost on owner update");
        rollback();
        if (Joined(1) != 200000 || Joined(2) != 0) throw new Exception("Founding date survived rollback");
        Console.WriteLine("COLONIES quest cache isolation, fixed-day spacing, founder dates and rollback");
    }
}
