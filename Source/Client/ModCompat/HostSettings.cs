using System;
using System.Collections.Generic;
using System.Linq;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal sealed class HostSettings
{
    private sealed record Source(string Key, Func<IExposable> Capture, Func<IExposable> Create);
    private static readonly List<Source> sources = new();
    private readonly Dictionary<string, IExposable> values = new();

    internal static Func<ModSettings> Register(string key, Type settings)
    {
        if (!typeof(ModSettings).IsAssignableFrom(settings) || settings.GetConstructor(Type.EmptyTypes) == null)
            throw new InvalidOperationException(settings.FullName);
        return Register(key, () => LoadedModManager.runningModClasses.Values.Single(m =>
            m.modSettings?.GetType() == settings).modSettings, () => (ModSettings)Activator.CreateInstance(settings));
    }

    internal static Func<T> Register<T>(string key, Func<T> capture, Func<T> create) where T : class, IExposable
    {
        sources.Add(new Source(key, capture, create));
        var fallback = create();
        return () => Multiplayer.game?.gameComp?.hostSettings.values.GetValueOrDefault(key) as T ?? fallback;
    }

    internal void Capture()
    {
        foreach (var source in sources)
            if (!values.ContainsKey(source.Key)) values.Add(source.Key, source.Capture());
    }

    internal void ExposeData()
    {
        foreach (var source in sources)
        {
            if (Scribe.mode != LoadSaveMode.LoadingVars && !values.ContainsKey(source.Key)) continue;
            if (!Scribe.EnterNode(source.Key)) continue;
            try
            {
                if (Scribe.mode == LoadSaveMode.LoadingVars) values[source.Key] = source.Create();
                values[source.Key].ExposeData();
            }
            finally { Scribe.ExitNode(); }
        }
    }
}
