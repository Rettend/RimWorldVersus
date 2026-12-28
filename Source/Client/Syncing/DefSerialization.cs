using System;
using System.Collections.Generic;
using System.Reflection;
using Multiplayer.Client.Util;
using Multiplayer.Common;
using Verse;

namespace Multiplayer.Client
{
    public static class DefSerialization
    {
        public static Type[] DefTypes { get; private set; }
        private static Dictionary<Type, Type> hashableType = new();

        public static void Init()
        {
            DefTypes = TypeCache.AllSubclassesNonAbstractOrdered(typeof(Def));

            foreach (var defType in DefTypes)
            {
                var hashable = defType;
                for (var t = defType; t != typeof(Def); t = t.BaseType)
                    if (!t.IsAbstract)
                        hashable = t;

                hashableType[defType] = hashable;
            }
        }

        // Late additions such as Achtung's Rescuing have no short hash. Keep old zero-hash packets distinct.
        internal const ushort NamedDef = ushort.MaxValue - 1;

        internal static Def GetNamedDef(Type type, string name)
        {
            var def = GenDefDatabase.GetDef(hashableType[type], name, false);
            if (def == null || def.GetType() != type || def.shortHash != 0)
                throw new SerializationException($"Couldn't find runtime def {type} named {name}");
            return def;
        }

        private static Dictionary<Type, MethodInfo> methodCache = new();

        public static Def GetDef(Type defType, ushort hash)
        {
            return (Def)methodCache.GetOrAdd(
                hashableType[defType],
                static t => typeof(DefDatabase<>).MakeGenericType(t).GetMethod("GetByShortHash")
            ).Invoke(null, new[] { (object)hash });
        }
    }
}
