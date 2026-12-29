using System.Collections.Generic;
using RimWorld;
using Verse;

namespace Multiplayer.Client.Factions;

public class ColonyKitDef : Def
{
    public int order;
    public string focus;
    public string quote;
    public string opening;
    public string weakness;
    public string weaknessShort;
    public ThingDef signatureItem;
    public string signature;
    public string accent;
    public Gender portraitGender;
    public HairDef portraitHair;
    public BodyTypeDef portraitBody;
    public bool goodForNewPlayers;
    public List<ThingDef> showcase = new();
    public List<KitFounder> founders = new();
    public List<KitThing> supplies = new();
    public List<KitAnimal> animals = new();
    public List<ResearchProjectDef> research = new();
    public KitIdeology ideology;
    public List<KitNote> milestones = new();

    // What's That Mod appends a source credit after the description.
    public string Summary => description.Split('\n')[0];

    // Without founders the player picks colonists, beliefs and research as in a normal start.
    public bool Open => founders.Count == 0;
}

public class KitFounder
{
    public string label;
    public string note;
    public XenotypeDef xenotype;
    public List<GeneDef> xenogenes = new();
    public List<SkillRequirement> skills = new();
    public List<KitThing> wear = new();
    public RecipeDef implant;
    public RoyalTitleDef title;
    public int unspentHonor;
    public bool tribalChildhood;
}

public class KitThing
{
    public ThingDef thing;
    public ThingDef stuff;
    public int count = 1;
    public List<GeneDef> genes = new();
}

public class KitAnimal
{
    public PawnKindDef kind;
    public Gender gender;
    public bool newborn;
    public float age = 4f;
}

public class KitIdeology
{
    public string name;
    public string effects;
    public MemeDef structure;
    public MemeDef meme;
    public StyleCategoryDef style;
    public List<PreceptDef> precepts = new();
    public PreceptDef ritual;
    public RitualPatternDef ritualPattern;
    public string ritualName;
    public RitualAttachableOutcomeEffectDef reward;
    public ThingDef relic;
    public string relicName;
    public List<KitNote> path = new();
}

public class KitNote
{
    public string title;
    public string text;
}
