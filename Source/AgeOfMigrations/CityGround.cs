using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace AgeOfMigrations
{
    /// <summary>
    /// Cities stand on open ground: plains, desert or forest, never in the mountains, on rocks, in a river or a swamp.
    /// On the world map they are placed on such tiles where one is near; and whenever the map of a city is made
    /// (a visit or a siege), its tile is made flat and dry for the moment of making it: no hills or mountains, no river,
    /// no mountain, cave, lake or valley features, no swamp. The world itself is left as it was. Camps and forts are not touched.
    /// </summary>
    public static class CityGround
    {
        private static readonly string[] BadFeature = { "Mountain", "Cliff", "Cave", "Cavern", "River", "Lake", "Pond", "Valley", "Canyon", "Chasm",
                                                        "Crater", "Hill", "Lava", "Swamp", "Marsh", "Wetland", "Bog", "Geyser", "Archipelago", "Island", "Basin", "Gorge" };
        private static readonly string[] BadBiome = { "Swamp", "Bog", "Ice", "Glacial", "Lava", "Scar", "Glow", "Marsh" };

        public static bool BadBiomeDef(BiomeDef b) => b != null && BadBiome.Any(x => b.defName.Contains(x));

        /// <summary>The lists on a tile whose name says rivers (they changed names between versions).</summary>
        private static IEnumerable<FieldInfo> ListFields(object tile, string word) =>
            AccessTools.GetDeclaredFields(tile.GetType()).Concat(tile.GetType().BaseType != null ? AccessTools.GetDeclaredFields(tile.GetType().BaseType) : Enumerable.Empty<FieldInfo>())
                .Where(f => !f.IsStatic && typeof(IList).IsAssignableFrom(f.FieldType) && f.Name.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);

        public static bool HasRiver(Tile t)
        {
            if (t == null) return false;
            try { return ListFields(t, "river").Any(f => f.GetValue(t) is IList l && l.Count > 0); } catch { return false; }
        }

        /// <summary>Good ground for a city on the world map.</summary>
        public static bool Good(Tile t) => t != null && !t.WaterCovered && t.hilliness <= Hilliness.SmallHills && !HasRiver(t) && !BadBiomeDef(t.PrimaryBiome);

        public static bool IsCity(MapParent p)
        {
            if (!(p is Settlement s) || s.Faction == null || s.Faction == Faction.OfPlayer && !WorldComponent_Campaign.Active) return false;
            return !(SettlementKinds.TryGet(s, out bool camp, out _) && camp);
        }

        /// <summary>Makes the tile flat and dry; the returned action puts it back.</summary>
        public static Action Clear(Tile t)
        {
            var undo = new List<Action>();
            var hill = t.hilliness;
            t.hilliness = Hilliness.Flat;
            undo.Add(() => t.hilliness = hill);
            var swamp = t.swampiness;
            t.swampiness = 0f;
            undo.Add(() => t.swampiness = swamp);
            var biome = t.PrimaryBiome;
            if (BadBiomeDef(biome))
            {
                BiomeDef to = null;
                string n = biome.defName;
                if (n.Contains("Ice") || n.Contains("Glacial")) to = DefDatabase<BiomeDef>.GetNamedSilentFail("Tundra");
                else if (n.Contains("Cold") || n.Contains("Bog")) to = DefDatabase<BiomeDef>.GetNamedSilentFail("BorealForest");
                else if (n.Contains("Tropical")) to = DefDatabase<BiomeDef>.GetNamedSilentFail("TropicalRainforest");
                to = to ?? DefDatabase<BiomeDef>.GetNamedSilentFail("TemperateForest");
                if (to != null) { t.PrimaryBiome = to; undo.Add(() => t.PrimaryBiome = biome); }
            }
            // rivers: an empty list for the moment
            foreach (var f in ListFields(t, "river"))
            {
                var old = f.GetValue(t);
                if (!(old is IList l) || l.Count == 0) continue;
                try { f.SetValue(t, Activator.CreateInstance(f.FieldType)); undo.Add(() => f.SetValue(t, old)); } catch { }
            }
            // features of the ground (mountains, caves, lakes ...): only the ones that break open ground go
            foreach (var f in ListFields(t, "mutator"))
            {
                if (!(f.GetValue(t) is IList l) || l.Count == 0) continue;
                var keep = new List<object>();
                foreach (var m in l) keep.Add(m);
                var bad = keep.Where(m => m is Def d && BadFeature.Any(x => d.defName.IndexOf(x, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
                if (bad.Count == 0) continue;
                foreach (var m in bad) l.Remove(m);
                undo.Add(() => { l.Clear(); foreach (var m in keep) l.Add(m); });
            }
            return () => { for (int i = undo.Count - 1; i >= 0; i--) try { undo[i](); } catch { } };
        }
    }

    /// <summary>While the map of a city is made, its tile is open, flat, dry ground.</summary>
    [HarmonyPatch]
    public static class Patch_CityGround
    {
        private static IEnumerable<MethodBase> TargetMethods() =>
            typeof(MapGenerator).GetMethods(BindingFlags.Public | BindingFlags.Static).Where(m => m.Name == "GenerateMap" && m.GetParameters().Any(p => p.ParameterType == typeof(MapParent)));

        public static void Prefix(object[] __args, out Action __state)
        {
            __state = null;
            try
            {
                var parent = __args.OfType<MapParent>().FirstOrDefault();
                if (parent == null || !CityGround.IsCity(parent)) return;
                var t = Find.WorldGrid[parent.Tile];
                if (t != null) __state = CityGround.Clear(t);
            }
            catch (Exception e) { Log.Warning("[Age of Migrations] city ground: " + e.Message); }
        }

        public static void Finalizer(Action __state) => __state?.Invoke();
    }
}
