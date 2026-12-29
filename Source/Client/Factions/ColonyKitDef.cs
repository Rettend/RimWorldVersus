using System.Collections.Generic;
using System.Xml;
using RimWorld;
using UnityEngine;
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
    public Color dye = Color.white;
    public Vector2 sun = new(.5f, .4f);
    public List<KitLayer> scene = new();
    public bool goodForNewPlayers;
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
    public KitLook look;
}

// Only for pictures. The real founders get their own looks.
public class KitLook
{
    public Gender gender = Gender.Female;
    public BodyTypeDef body;
    public HeadTypeDef head;
    public HairDef hair;
    public BeardDef beard;
    public Color hairColor = new(.32f, .20f, .14f);
    public Color skinColor = new(.82f, .61f, .45f);
}

// One line of a kit's picture, such as <li thing="Cloth" x="20" y="40" size="30" />.
public class KitLayer
{
    public string thing;
    public string stuff;
    public string tex;
    public string terrain;
    public string walls;
    public string light;
    public int pawn = -1;
    public string gear;
    public int count = 1;
    public Rot4 rot = Rot4.South;
    public float x;
    public float y;
    public float size = 30;
    public float height;
    public float tile = 60;
    public float angle;
    public float foot = .13f;
    public float alpha = 1;
    public float bright = 1;
    public float shadow = 1;
    public bool flip;
    public bool standing;
    public Color color = Color.white;

    public void LoadDataFromXmlCustom(XmlNode xml)
    {
        foreach (XmlAttribute attribute in xml.Attributes)
        {
            var field = typeof(KitLayer).GetField(attribute.Name);
            field.SetValue(this, ParseHelper.FromString(attribute.Value, field.FieldType));
        }
    }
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
