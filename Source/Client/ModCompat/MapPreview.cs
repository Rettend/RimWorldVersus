using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using RimWorld;
using Verse;

namespace Multiplayer.Client.ModCompat;

internal static class MapPreview
{
    private static Action hide;
    private static PropertyInfo instance;
    private static FieldInfo worker;
    private static Thread stopping;

    internal static ModPatches Resolve(Assembly loader)
    {
        // Lunar loads its components separately from RimWorld's mod assemblies.
        var assemblies = AppDomain.CurrentDomain.GetAssemblies();
        var ui = assemblies.Single(a => a.GetName().Name == "MapPreviewMod");
        var generator = assemblies.Single(a => a.GetName().Name == "MapPreview")
            .GetType("MapPreview.MapPreviewGenerator", true);
        var plan = new ModPatches(ui, typeof(MapPreview));
        const string manager = "MapPreview.WorldInterfaceManager";
        plan.Add(manager, "UpdateWhileWorldShown", "static Void(WorldSelector)", prefix: nameof(Allowed));
        plan.Add(manager, "UpdateToolbar", "static Void()", prefix: nameof(Allowed));
        plan.Add("MapPreview.Patches.Patch_RimWorld_PlaySettings", "DoPlaySettingsGlobalControls",
            "static Void(WidgetRow,Boolean)", prefix: nameof(Allowed));
        plan.Native(generator, "QueuePreviewRequest", prefix: nameof(Allowed));
        instance = generator.GetProperty("Instance") ?? throw new MissingMemberException("MapPreviewGenerator.Instance");
        worker = generator.GetField("_workerThread", BindingFlags.NonPublic | BindingFlags.Instance);
        if (worker?.FieldType != typeof(Thread)) throw new MissingFieldException("MapPreviewGenerator._workerThread");
        hide = (Action)plan.Method(manager, "UpdateWhileWorldHidden", "static Void()").CreateDelegate(typeof(Action));
        return plan;
    }

    private static bool Allowed() => Multiplayer.session == null && Multiplayer.LocalServer == null && Multiplayer.game == null;

    internal static bool StopWorker()
    {
        if (hide == null) return true;
        hide();
        if (instance.GetValue(null) is IDisposable generator)
        {
            stopping = (Thread)worker.GetValue(generator);
            generator.Dispose();
        }

        // WaitUntilIdle can report success while the worker is sleeping inside generation.
        if (stopping != null && !stopping.Join(5000))
        {
            Messages.Message("Map Preview is still generating a map. Try again in a moment.", MessageTypeDefOf.RejectInput, false);
            return false;
        }
        stopping = null;
        return true;
    }
}
