using RimWorld;
using Verse;

namespace RimWorldVersus
{
    // Native pod contents are deep-saved. Keep the owner marker with the initial
    // kit so saving/joining before landing does not create client-local state.
    // Reimplement IExposable because ActiveTransporterInfo.ExposeData is nonvirtual.
    public sealed class VersusStartingSuppliesPodInfo : ActiveTransporterInfo, IExposable
    {
        public Faction startingFaction;

        public VersusStartingSuppliesPodInfo() { }
        public VersusStartingSuppliesPodInfo(IThingHolder parent) : base(parent) { }

        public new void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref startingFaction, "versusStartingFaction");
        }
    }
}
