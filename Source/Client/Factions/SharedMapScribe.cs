using System;
using Verse;

namespace Multiplayer.Client.Factions;

static class SharedMapScribe
{
    // Do not let a failed deep load strand the global loader in LoadingVars or
    // keep draft cross-references alive. Nested serialization is rejected rather
    // than clearing a caller's active loader. Its idle handler state is retained.
    internal static T Read<T>(byte[] xml, Action<T> beforeFinish = null) where T : IExposable
    {
        if (Scribe.mode != LoadSaveMode.Inactive || ScribeUtil.loading || ScribeUtil.sharedCrossRefs.tempKeys.Count != 0)
            throw new InvalidOperationException("Another serialization operation is active.");

        var loader = Scribe.loader;
        var previousRefs = loader.crossRefs;
        var previousIniter = loader.initer;
        var previousXml = loader.curXmlParent;
        var previousParent = loader.curParent;
        var previousPath = loader.curPathRelToParent;
        var previousDefault = ScribeUtil.defaultCrossRefs;
        bool previousRemoveMaps = ScribeUtil.removeMapRefs;
        var previousVersion = ScribeMetaHeaderUtility.loadedGameVersion;
        loader.crossRefs = new CrossRefHandler();
        loader.initer = new PostLoadIniter();
        ScribeUtil.defaultCrossRefs = loader.crossRefs.loadedObjectDirectory;
        ScribeUtil.removeMapRefs = false;
        try
        {
            return ScribeUtil.ReadExposable<T>(xml, beforeFinish);
        }
        finally
        {
            ScribeUtil.loading = false;
            try { loader.ForceStop(); }
            finally
            {
                ScribeUtil.sharedCrossRefs.UnregisterAllTemp();
                loader.crossRefs = previousRefs;
                loader.initer = previousIniter;
                loader.curXmlParent = previousXml;
                loader.curParent = previousParent;
                loader.curPathRelToParent = previousPath;
                ScribeUtil.defaultCrossRefs = previousDefault;
                ScribeUtil.removeMapRefs = previousRemoveMaps;
                ScribeMetaHeaderUtility.loadedGameVersion = previousVersion;
                Scribe.mode = LoadSaveMode.Inactive;
            }
        }
    }
}
