using System;
using System.IO;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ForestRewrite
{
    internal static class EmbeddedDefaults
    {
        internal static void Install(string directory,Assembly assembly,Action<string> installed)
        {
            Directory.CreateDirectory(directory);
            foreach(var name in new[]{"settings.json","forest-rewrite-plan.json","biome-overrides.json","forest-town.json"}) {
                string destination=Path.Combine(directory,name);
                bool upgradeEmpty=false;
#if FOREST_CLIENT
                if(name=="biome-overrides.json" && File.Exists(destination)) {
                    try {
                        var painting=BiomePaintPlan.Parse(File.ReadAllText(destination));
                        upgradeEmpty=painting.cells.Length==0 && !painting.lake.custom;
                    }
                    catch(Newtonsoft.Json.JsonException) { }
                    catch(InvalidDataException) { }
                }
#endif
                if(File.Exists(destination) && !upgradeEmpty)continue;
                using(var source=assembly.GetManifestResourceStream("ForestRewrite.Defaults."+name)) {
                    if(source==null)throw new InvalidDataException("Embedded ForestRewrite default missing: "+name);
                    string temporary=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
                    try {
                        using(var file=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))source.CopyTo(file);
                        if(upgradeEmpty) {
                            // Keep the prior empty map recoverable; never replace authored cells.
                            File.Replace(temporary,destination,destination+".before-0.7.4-"+Guid.NewGuid().ToString("N")+".bak");
                        }
                        else try {File.Move(temporary,destination);}
                        catch(IOException) {if(!File.Exists(destination))throw;}
                    }finally {if(File.Exists(temporary))File.Delete(temporary);}
                }
                if(File.Exists(destination))installed?.Invoke(destination);
            }
            UpgradeShippedLakeLayout(directory,assembly,installed);
        }

        static void UpgradeShippedLakeLayout(string directory,Assembly assembly,Action<string> installed)
        {
            string paintPath=Path.Combine(directory,"biome-overrides.json");
            string settingsPath=Path.Combine(directory,"settings.json");
            bool upgradePaint=false;
            JObject currentSettings;
            string shippedPaint=null;
            try {
                var painting=BiomePaintPlan.Parse(File.ReadAllText(paintPath));
                if(!painting.lake.custom) {
                    var currentPlan=JsonConvert.DeserializeObject<Plan>(File.ReadAllText(Path.Combine(directory,"forest-rewrite-plan.json")));
                    var releasePlan=JsonConvert.DeserializeObject<Plan>(ReadDefault(assembly,"forest-rewrite-plan.json"));
                    if(currentPlan?.boundary==null || (currentPlan.protectedAreas?.Length??0)!=0 ||
                        JsonConvert.SerializeObject(currentPlan.boundary)!=JsonConvert.SerializeObject(releasePlan.boundary))return;

                    string currentPaint=ForestRewriteMod.BiomeFingerprint(painting.cells);
                    shippedPaint=ReadDefault(assembly,"biome-overrides.json");
                    string shippedFingerprint=ForestRewriteMod.BiomeFingerprint(BiomePaintPlan.Parse(shippedPaint).cells);
                    // Recognize earlier release contents even if the player's JSON was reformatted.
                    upgradePaint=currentPaint=="745067887256A47D74F3" || currentPaint=="4F6A3FCA171004684F9E";
                    if(!upgradePaint && currentPaint!=shippedFingerprint)return;
                }
                currentSettings=JObject.Parse(File.ReadAllText(settingsPath));
            }
            catch(JsonException) { return; }
            catch(InvalidDataException) { return; }

            if(upgradePaint) ReplaceDefault(paintPath,shippedPaint,installed);
            if(currentSettings.GetValue("EnableForestLake",StringComparison.OrdinalIgnoreCase)==null) {
                currentSettings["EnableForestLake"]=true;
                ReplaceDefault(settingsPath,currentSettings.ToString(Formatting.Indented)+Environment.NewLine,installed);
            }
        }

        static string ReadDefault(Assembly assembly,string name)
        {
            using(var source=assembly.GetManifestResourceStream("ForestRewrite.Defaults."+name)) {
                if(source==null)throw new InvalidDataException("Embedded ForestRewrite default missing: "+name);
                using(var reader=new StreamReader(source))return reader.ReadToEnd();
            }
        }

        static void ReplaceDefault(string destination,string text,Action<string> installed)
        {
            string temporary=destination+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                File.WriteAllText(temporary,text);
                File.Replace(temporary,destination,destination+".before-0.7.17-"+Guid.NewGuid().ToString("N")+".bak");
            } finally { if(File.Exists(temporary))File.Delete(temporary); }
            installed?.Invoke(destination);
        }
    }
}

