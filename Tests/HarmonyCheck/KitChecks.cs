using System.Xml.Linq;

static class KitChecks
{
    internal static void Check(string output, string game)
    {
        var data = Path.Combine(game, "Data");
        var file = Path.Combine(output, "..", "Defs", "ColonyKits.xml");
        if (!Directory.Exists(data) || !File.Exists(file))
        {
            Console.WriteLine("SKIP colony kits (needs game data and mod defs)");
            return;
        }

        Dictionary<(string, string), XElement> defs = new();
        foreach (var expansion in new[] { "Core", "Royalty", "Ideology", "Biotech", "Odyssey" })
        foreach (var xml in Directory.EnumerateFiles(Path.Combine(data, expansion, "Defs"), "*.xml", SearchOption.AllDirectories))
        foreach (var def in XDocument.Load(xml).Root.Elements())
            if (def.Element("defName") is { } name)
                defs[(def.Name.LocalName, name.Value)] = def;

        XElement Require(string type, string name) =>
            defs.TryGetValue((type, name), out var def) ? def : throw new Exception($"Missing {type} {name}");

        var kits = XDocument.Load(file).Root.Elements().ToList();
        if (kits.Count != 8) throw new Exception("Expected seven kits and Crashlanded.");
        foreach (var kit in kits)
        {
            string name = (string)kit.Element("defName");
            foreach (var item in kit.Descendants("thing").Concat(kit.Descendants("stuff")))
            {
                if (item.Value == "Psytrainer_Skip") Require("AbilityDef", "Skip");
                else Require("ThingDef", item.Value);
            }
            foreach (var animal in kit.Descendants("kind")) Require("PawnKindDef", animal.Value);
            if (name == "VersusKit_Crashlanded") continue;

            var ideology = kit.Element("ideology");
            Require("PreceptDef", ideology.Element("ritual").Value);
            Require("RitualAttachableOutcomeEffectDef", ideology.Element("reward").Value);
            var pattern = (string)ideology.Element("ritualPattern");
            if (pattern != null) Require("RitualPatternDef", pattern);
            if (name == "VersusKit_Outriders" && pattern != "CelebrationSkyLanterns")
                throw new Exception("Spring Roundup must be a skylantern festival");

            var roles = kit.Element("founders").Elements().ToArray();
            if (roles.Length != 3) throw new Exception($"{name}: expected three founders");
            Require("XenotypeDef", roles[0].Element("xenotype").Value);
            foreach (var role in roles)
            {
                var skills = role.Element("skills").Elements().ToList();
                if (skills.Count != 3) throw new Exception($"{name}: expected three skill floors");
                foreach (var skill in skills) Require("SkillDef", skill.Name.LocalName);
                if (role.Element("implant") is { } implant) Require("RecipeDef", implant.Value);
                if (role.Element("title") is { } title) Require("RoyalTitleDef", title.Value);
            }
            foreach (var gene in kit.Descendants("xenogenes").Concat(kit.Descendants("genes")).Elements())
            {
                if (gene.Value.StartsWith("Aptitude"))
                {
                    var pair = gene.Value.Split('_');
                    Require("GeneTemplateDef", pair[0]);
                    Require("SkillDef", pair[1]);
                }
                else Require("GeneDef", gene.Value);
            }
            var projects = kit.Element("research").Elements().Select(p => Require("ResearchProjectDef", p.Value)).ToList();
            int cost = projects.Distinct().Sum(p => (int)p.Element("baseCost"));
            if (cost != 4600 || projects.Count != projects.Distinct().Count())
                throw new Exception($"{name}: expected 4600 research points in unique projects, got {cost}");
            Console.WriteLine($"OK {name} {cost}");
        }
    }
}
