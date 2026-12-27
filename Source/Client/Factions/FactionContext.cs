using System.Collections.Generic;
using RimWorld;
using Verse;

namespace Multiplayer.Client
{
    public static class FactionContext
    {
        public static Stack<Faction> stack = new();

        public static Faction Push(Faction newFaction, bool force = false)
        {
            if (newFaction == null || !force && Find.FactionManager.ofPlayer == newFaction || !newFaction.def.isPlayer)
            {
                stack.Push(null);
                return null;
            }

            stack.Push(Find.FactionManager.OfPlayer);
            Select(newFaction);

            return newFaction;
        }

        public static Faction Pop()
        {
            Faction f = stack.Pop();
            if (f != null)
                Select(f);
            return f;
        }

        private static void Select(Faction faction)
        {
            Set(faction);
            if (Multiplayer.Client != null && Multiplayer.game != null)
                Multiplayer.WorldComp?.SetFaction(faction);
        }

        public static void Set(Faction newFaction)
        {
            Find.FactionManager.ofPlayer = newFaction;
        }

        public static void Clear()
        {
            stack.Clear();
        }
    }

}

