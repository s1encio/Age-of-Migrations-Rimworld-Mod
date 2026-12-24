using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using HarmonyLib;
using UnityEngine;
using Verse;
using Verse.AI;

namespace AgeOfMigrations
{
    // =====================================================================================================================
    // Custom battle: the siege. A Roman or Persian town is built in the north of the field: a ring of walls with a
    // gatehouse in the south wall, streets, a forum or bazaar, a temple and houses. The attackers come from the south.
    //  - battering rams are great roofed sheds on wheels; a unit is put to one and pushes it to the gate
    //  - onagers are units of their own: a crew of three who move the engine and shoot where they are told
    // =====================================================================================================================

    public class Onager : IExposable
    {
        public Vector3 pos, goal;
        public bool moving;
        public float angle;
        public int side, next, unit = -1;
        public IntVec3 fireCell = IntVec3.Invalid;
        public int stones = SiegeBattle.OnagerStones;    // shots left
        public void ExposeData()
        {
            Scribe_Values.Look(ref stones, "stones", SiegeBattle.OnagerStones);
            Scribe_Values.Look(ref pos, "pos"); Scribe_Values.Look(ref goal, "goal"); Scribe_Values.Look(ref moving, "moving");
            Scribe_Values.Look(ref angle, "angle"); Scribe_Values.Look(ref side, "side"); Scribe_Values.Look(ref next, "next");
            Scribe_Values.Look(ref unit, "unit", -1); Scribe_Values.Look(ref fireCell, "fireCell", IntVec3.Invalid);
        }
    }

    public class SiegeRam : IExposable
    {
        public Vector3 pos, goal;
        public bool moving, ai;
        public float angle;
        public int side, crew = -1, next;
        public void ExposeData()
        {
            Scribe_Values.Look(ref pos, "pos"); Scribe_Values.Look(ref goal, "goal"); Scribe_Values.Look(ref moving, "moving");
            Scribe_Values.Look(ref ai, "ai"); Scribe_Values.Look(ref angle, "angle"); Scribe_Values.Look(ref side, "side");
            Scribe_Values.Look(ref crew, "crew", -1); Scribe_Values.Look(ref next, "next");
        }
    }

    public class Shot
    {
        public Vector3 from, to;
        public int start, dur, side;
    }

    [StaticConstructorOnStartup]
    public static class SiegeBattle
    {
        public const float OnagerRange = 75f, RamLength = 7f, RamWidth = 4f;
        public const int OnagerReload = 420;
        public const int OnagerStones = 20;      // an onager carries twenty stones into a battle

        /// <summary>What an onager aims at when you right-click near the walls: the gate if the click is within six cells
        /// of it, else the nearest piece of the enemy's wall within four.</summary>
        public static Thing FortNear(CustomBattle b, IntVec3 c, Map map)
        {
            if (!c.InBounds(map)) return null;
            if (b.gate != null && !b.gate.Destroyed && b.gate.Spawned && (b.gate.Position - c).LengthHorizontal <= 6f) return b.gate;
            var here = c.GetEdifice(map);
            if (here != null && IsFortification(here)) return here;
            Thing best = null; float bd = 99f;
            foreach (var cell in GenRadial.RadialCellsAround(c, 4f, true))
            {
                if (!cell.InBounds(map)) continue;
                var ed = cell.GetEdifice(map);
                if (ed == null || !IsFortification(ed)) continue;
                float d = (cell - c).LengthHorizontalSquared;
                if (d < bd) { bd = d; best = ed; }
            }
            return best;
        }
        private static readonly Material RamMat = MaterialPool.MatFrom("Things/LR/Siege/LR_Ram", ShaderDatabase.Cutout);
        private static readonly Material OnagerMat = MaterialPool.MatFrom("Things/LR/Siege/LR_Onager", ShaderDatabase.Cutout);
        private static readonly Material StoneMat = MaterialPool.MatFrom("Things/LR/Siege/LR_Stone", ShaderDatabase.Cutout);
        private static readonly Texture2D BarFill = SolidColorMaterials.NewSolidColorTexture(new Color(0.85f, 0.7f, 0.3f));
        private static readonly Texture2D BarLow = SolidColorMaterials.NewSolidColorTexture(new Color(0.85f, 0.3f, 0.22f));

        public static CampaignUnitDef OnagerDef => DefDatabase<CampaignUnitDef>.GetNamedSilentFail("LR_Unit_Siege_Onager");

        // ------------------------------------------------------------------------------------------------ the town
        private static ThingDef Def(params string[] names)
        {
            foreach (var n in names) { var d = DefDatabase<ThingDef>.GetNamedSilentFail(n); if (d != null) return d; }
            return null;
        }
        private static TerrainDef Floor(params string[] names)
        {
            foreach (var n in names) { var d = DefDatabase<TerrainDef>.GetNamedSilentFail(n); if (d != null) return d; }
            return null;
        }

        /// <summary>The siege of a capital: the real city (the layout the campaign uses) stands in the north of the field,
        /// and the siege is fought at its southern gate.</summary>
        public static bool BuildCapital(CustomBattle b, Map map, Faction owner, string side)
        {
            try
            {
                var layoutType = AccessTools.TypeByName("KCSG.StructureLayoutDef");
                var layout = layoutType == null ? null : GenDefDatabase.GetDefSilentFail(layoutType, $"LR_{side}_Capital", false);
                if (layout == null) { Log.Warning("[Age of Migrations] capital layout not found: " + side); return false; }
                var sizes = Traverse.Create(layout).Field("sizes").GetValue<IntVec2>();
                int W = map.Size.x, H = map.Size.z;
                if (sizes.x > W - 4 || sizes.z > H - 70) { Log.Warning("[Age of Migrations] the map is too small for the capital"); return false; }
                var rect = CellRect.CenteredOn(new IntVec3(W / 2, 0, H - 3 - sizes.z / 2), sizes.x, sizes.z).ClipInsideMap(map);
                foreach (var c in rect.ExpandedBy(4).ClipInsideMap(map)) Clear(c, map);
                var before = new HashSet<Pawn>(map.mapPawns.AllPawnsSpawned);
                AccessTools.Method(AccessTools.TypeByName("KCSG.LayoutUtils"), "CleanRect", new[] { layoutType, typeof(Map), typeof(CellRect), typeof(bool) })
                    ?.Invoke(null, new object[] { layout, map, rect, false });
                AccessTools.Method(AccessTools.TypeByName("KCSG.LayoutUtils"), "Generate", new[] { layoutType, typeof(CellRect), typeof(Map), typeof(Faction), typeof(bool) })
                    ?.Invoke(null, new object[] { layout, rect, map, owner, false });
                // the layout's townsfolk and guards: the battle brings its own garrison
                foreach (var p in map.mapPawns.AllPawnsSpawned.ToList())
                    if (!before.Contains(p) && p.RaceProps.Humanlike) p.Destroy();

                // the southern gate, and the wall it stands in
                var gate = rect.Cells.SelectMany(c => c.GetThingList(map)).OfType<Building_RomanGate>().Distinct()
                    .OrderBy(g => g.Position.z).ThenBy(g => Math.Abs(g.Position.x - W / 2)).FirstOrDefault();
                if (gate == null) { Log.Warning("[Age of Migrations] the capital has no gate to the south"); return false; }
                b.gate = gate; b.gateX = gate.Position.x; b.wallZ = gate.Position.z;
                b.townX0 = rect.minX; b.townX1 = rect.maxX; b.townZ1 = rect.maxZ; b.persianTown = side == "Persian";
                bool Wall(int x) { var c = new IntVec3(x, 0, b.wallZ); return c.InBounds(map) && c.GetEdifice(map) is Building w && IsFortification(w) && !(w is Building_RomanGate); }
                var breaches = Enumerable.Range(14, 10).SelectMany(d => new[] { b.gateX + d, b.gateX - d }).Where(x => Wall(x) && Wall(x - 1) && Wall(x + 1)).ToList();
                b.breachX = breaches.Count > 0 ? breaches.RandomElement() : b.gateX + 16;
                // clear the field before the gate
                for (int z = 0; z < b.wallZ; z++)
                    for (int x = b.gateX - 6; x <= b.gateX + 6; x++)
                    {
                        var c = new IntVec3(x, 0, z);
                        if (!c.InBounds(map)) continue;
                        foreach (var t in c.GetThingList(map).ToList()) if (t.def.category == ThingCategory.Plant || (t.def.category == ThingCategory.Building && !rect.Contains(c))) { if (t.def.destroyable) t.Destroy(DestroyMode.Vanish); }
                    }
                LongEventHandler.ExecuteWhenFinished(() => { try { map.mapDrawer?.RegenerateEverythingNow(); } catch (Exception e) { Log.Warning("[Age of Migrations] redraw: " + e.Message); } });
                Log.Message($"[Age of Migrations] siege of the capital ({side}): gate at {b.gateX},{b.wallZ}.");
                return true;
            }
            catch (Exception e) { Log.Warning("[Age of Migrations] building the capital failed: " + e); return false; }
        }

        /// <summary>The siege is fought in the town itself: the map is the one you walk when you visit it (same layout,
        /// same streets, same walls). This finds its circuit and its southern gate, sends the townsfolk indoors (off the
        /// map: the battle brings the garrison), and clears the road before the gate.</summary>
        public static bool AdoptTown(CustomBattle b, Map map, bool persian)
        {
            try
            {
                bool Circuit(Thing t) => t is Building_Rampart || t is Building_RomanGate
                    || (t.def.defName is string n && (n == "LR_Palisade" || n == "LR_GateTower" || n == "LR_WallTower" || n == "LR_PersianWallTower" || n == "LR_CampWatchtower"));
                var walls = map.listerThings.AllThings.Where(t => t.Spawned && t.def.category == ThingCategory.Building && Circuit(t)).ToList();
                var gates = walls.OfType<Building_RomanGate>().ToList();
                if (walls.Count < 20 || gates.Count == 0) { Log.Message("[Age of Migrations] the town has no circuit of walls to besiege: a field is laid out instead."); return false; }
                int W = map.Size.x;
                var rect = CellRect.FromLimits(walls.Min(t => t.Position.x), walls.Min(t => t.Position.z), walls.Max(t => t.Position.x), walls.Max(t => t.Position.z));
                // the gate in the southern stretch of the wall, the one nearest the middle
                var gate = gates.OrderBy(g => g.Position.z).ThenBy(g => Math.Abs(g.Position.x - rect.CenterCell.x)).First();
                if (gate.Position.z > rect.minZ + 6) { Log.Message("[Age of Migrations] the town has no gate to the south: a field is laid out instead."); return false; }
                b.gate = gate; b.gateX = gate.Position.x; b.wallZ = gate.Position.z;
                b.townX0 = rect.minX; b.townX1 = rect.maxX; b.townZ1 = rect.maxZ; b.persianTown = persian;
                bool Wall(int x) { var c = new IntVec3(x, 0, b.wallZ); return c.InBounds(map) && c.GetEdifice(map) is Building w && IsFortification(w) && !(w is Building_RomanGate); }
                var breaches = Enumerable.Range(10, 12).SelectMany(d => new[] { b.gateX + d, b.gateX - d }).Where(x => Wall(x) && Wall(x - 1) && Wall(x + 1)).ToList();
                b.breachX = breaches.Count > 0 ? breaches.RandomElement() : b.gateX + 14;
                // the townsfolk and the layout's watchmen leave the field to the battle's own garrison
                foreach (var p in map.mapPawns.AllPawnsSpawned.ToList())
                    if (p.RaceProps.Humanlike && !p.Destroyed) p.Destroy(DestroyMode.Vanish);
                foreach (var l in map.lordManager.lords.ToList()) map.lordManager.RemoveLord(l);
                // the road before the gate: no trees or sheds in the way of the rams
                for (int z = 0; z < b.wallZ; z++)
                    for (int x = b.gateX - 6; x <= b.gateX + 6; x++)
                    {
                        var c = new IntVec3(x, 0, z);
                        if (!c.InBounds(map)) continue;
                        foreach (var t in c.GetThingList(map).ToList())
                            if (t.def.category == ThingCategory.Plant || (t.def.category == ThingCategory.Building && !rect.Contains(c))) { if (t.def.destroyable) t.Destroy(DestroyMode.Vanish); }
                        if (!c.Walkable(map) && c.GetTerrain(map).passability == Traversability.Impassable) map.terrainGrid.SetTerrain(c, TerrainDefOf.Soil);
                    }
                Log.Message($"[Age of Migrations] siege fought in the town itself: walls {rect}, gate at {b.gateX},{b.wallZ}.");
                return true;
            }
            catch (Exception e) { Log.Warning("[Age of Migrations] fighting in the town failed: " + e); return false; }
        }

        public static void Build(CustomBattle b, Map map, Faction owner, bool persian, bool camp = false)
        {
            int W = map.Size.x, H = map.Size.z;
            int x0 = Mathf.RoundToInt(W * 0.12f), x1 = W - 1 - x0;
            int z0 = Mathf.RoundToInt(H * 0.6f), z1 = H - 6;
            b.wallZ = z0; b.gateX = W / 2; b.townX0 = x0; b.townX1 = x1; b.townZ1 = z1; b.persianTown = persian;
            b.breachX = b.gateX + (Rand.Bool ? 1 : -1) * Rand.RangeInclusive(14, 20);
            int mid = (z0 + z1) / 2;

            var wallDef = Def(persian ? "LR_PersianCityWall" : "LR_CityWall", "LR_CityWall");
            var gateDef = Def(persian ? "LR_PersianGate" : "LR_RomanGate", "LR_RomanGate");
            var towerDef = Def("LR_GateTower");
            var wallStone = Def(persian ? "BlocksSandstone" : "BlocksGranite") ?? ThingDefOf.BlocksGranite;
            var houseStone = Def(persian ? "BlocksSandstone" : "BlocksLimestone", "BlocksGranite") ?? ThingDefOf.BlocksGranite;
            var templeStone = Def(persian ? "BlocksSandstone" : "BlocksMarble", "BlocksLimestone") ?? houseStone;
            var walk = Floor("LR_WallWalk");
            var road = Floor(persian ? "FlagstoneSandstone" : "FlagstoneGranite", "FlagstoneGranite");
            var forumFloor = Floor(persian ? "TileSandstone" : "TileMarble", "TileGranite") ?? road;
            var houseFloor = Floor(persian ? "TileSandstone" : "TileLimestone", "WoodPlankFloor");
            var templeFloor = Floor(persian ? "TileSandstone" : "TileMarble", "TileGranite");
            var column = Def("Column");
            var door = ThingDefOf.Door;
            var wood = ThingDefOf.WoodLog;
            if (camp)
            {
                // a camp of the migrating peoples: a palisade with a timber gate, log huts, beaten earth
                wallDef = Def("LR_Palisade", "LR_CityWall"); gateDef = Def("LR_CampGate", "LR_RomanGate"); towerDef = null;
                wallStone = houseStone = templeStone = wood;
                walk = road = forumFloor = houseFloor = templeFloor = null; column = null;
            }

            // clear the ground of the town and the field before its gate
            for (int x = x0 - 4; x <= x1 + 4; x++)
                for (int z = z0 - 4; z <= Mathf.Min(H - 1, z1 + 4); z++)
                    Clear(new IntVec3(x, 0, z), map);
            for (int z = 0; z < z0; z++)
                for (int x = b.gateX - 6; x <= b.gateX + 6; x++)
                {
                    var c = new IntVec3(x, 0, z);
                    if (!c.InBounds(map)) continue;
                    foreach (var t in c.GetThingList(map).ToList()) if (t.def.category == ThingCategory.Plant || t.def.category == ThingCategory.Building) { if (t.def.destroyable) t.Destroy(DestroyMode.Vanish); }
                }

            var reserved = new bool[W, H];
            void Reserve(int ax, int az, int bx, int bz) { for (int x = ax; x <= bx; x++) for (int z = az; z <= bz; z++) if (x >= 0 && z >= 0 && x < W && z < H) reserved[x, z] = true; }
            void Pave(int ax, int az, int bx, int bz, TerrainDef t) { if (t == null) return; for (int x = ax; x <= bx; x++) for (int z = az; z <= bz; z++) { var c = new IntVec3(x, 0, z); if (c.InBounds(map)) map.terrainGrid.SetTerrain(c, t); } }
            Thing Put(ThingDef d, ThingDef stuff, IntVec3 c, Rot4 rot)
            {
                if (d == null || !c.InBounds(map)) return null;
                var t = ThingMaker.MakeThing(d, d.MadeFromStuff ? (stuff ?? GenStuff.DefaultStuffFor(d)) : null);
                if (t.def.CanHaveFaction) t.SetFaction(owner);
                return GenSpawn.Spawn(t, c, map, rot, WipeMode.Vanish);
            }

            // the circuit of the walls
            Reserve(x0, z0, x1, z0 + 3); Reserve(x0, z1 - 3, x1, z1); Reserve(x0, z0, x0 + 3, z1); Reserve(x1 - 3, z0, x1, z1);
            for (int x = x0; x <= x1; x++)
                for (int z = z0; z <= z1; z++)
                {
                    bool edge = x == x0 || x == x1 || z == z0 || z == z1;
                    if (!edge) continue;
                    int off = x - b.gateX;
                    if (z == z0 && Math.Abs(off) <= 1) continue;
                    bool corner = (x == x0 || x == x1) && (z == z0 || z == z1);
                    bool tower = (z == z0 && Math.Abs(off) <= 3) || corner;
                    Put(tower && towerDef != null ? towerDef : wallDef, wallStone, new IntVec3(x, 0, z), Rot4.North);
                }
            // a tower at every corner of the circuit, with archers in it
            var cornerTower = camp ? Def("LR_CampWatchtower") : Def(persian ? "LR_PersianWallTower" : "LR_WallTower");
            if (cornerTower != null)
            {
                // stone towers stand astride the corner of the wall; a camp's timber watchtowers stand just inside the palisade
                int k = camp ? 2 : 0;
                foreach (var cc in new[] { new IntVec3(x0 + k, 0, z0 + k), new IntVec3(x1 - k, 0, z0 + k), new IntVec3(x0 + k, 0, z1 - k), new IntVec3(x1 - k, 0, z1 - k) })
                {
                    if (camp) foreach (var t in GenAdj.OccupiedRect(cc, Rot4.North, cornerTower.size).Cells.Where(x => x.InBounds(map)).SelectMany(x => x.GetThingList(map)).ToList())
                        if (t.def.category == ThingCategory.Building || t.def.category == ThingCategory.Plant) { if (t.def.destroyable) t.Destroy(DestroyMode.Vanish); }
                    Put(cornerTower, wallStone, cc, Rot4.North);
                }
            }
            for (int x = x0 + 1; x < x1; x++) Pave(x, z0 + 1, x, z0 + 2, walk);
            if (gateDef != null) b.gate = Put(gateDef, wallStone, new IntVec3(b.gateX, 0, z0), Rot4.North) as Building;

            // streets: from the gate to the forum (cardo) and across the town (decumanus)
            Pave(b.gateX - 2, z0 - 3, b.gateX + 2, z1 - 1, road); Reserve(b.gateX - 3, z0, b.gateX + 3, z1);
            Pave(x0 + 1, mid - 2, x1 - 1, mid + 1, road); Reserve(x0, mid - 3, x1, mid + 2);
            // the forum / bazaar
            int fw = persian ? 11 : 13, fh = persian ? 7 : 8;
            Pave(b.gateX - fw, mid - fh, b.gateX + fw, mid + fh, forumFloor); Reserve(b.gateX - fw - 1, mid - fh - 1, b.gateX + fw + 1, mid + fh + 1);
            if (column != null)
                for (int x = b.gateX - fw; x <= b.gateX + fw; x += 4)
                    foreach (int z in new[] { mid - fh, mid + fh })
                        if (Math.Abs(x - b.gateX) > 3) Put(column, templeStone, new IntVec3(x, 0, z), Rot4.North);

            // the temple on the north side of the forum
            int tw = persian ? 6 : 7, tz0 = mid + fh + 3, tz1 = Mathf.Min(z1 - 5, tz0 + (persian ? 10 : 12));
            if (tz1 - tz0 >= 6)
            {
                House(map, owner, b.gateX - tw, tz0 + 3, b.gateX + tw, tz1, templeStone, templeFloor, door, wood, Rot4.South, Put);
                if (column != null) for (int x = b.gateX - tw; x <= b.gateX + tw; x += 2) Put(column, templeStone, new IntVec3(x, 0, tz0 + 1), Rot4.North);
                Pave(b.gateX - tw, tz0, b.gateX + tw, tz0 + 2, templeFloor);
                Reserve(b.gateX - tw - 2, tz0 - 1, b.gateX + tw + 2, tz1 + 1);
            }

            // houses in the blocks between the streets, with lanes between them
            for (int bz = z0 + 5; bz < z1 - 4;)
            {
                int depth = Rand.RangeInclusive(6, 9);
                if (bz + depth >= z1 - 4) break;
                for (int bx = x0 + 5; bx < x1 - 4;)
                {
                    int width = Rand.RangeInclusive(7, 11);
                    int ex = bx + width - 1, ez = bz + depth - 1;
                    if (ex >= x1 - 4) break;
                    bool free = true;
                    for (int x = bx - 1; x <= ex + 1 && free; x++) for (int z = bz - 1; z <= ez + 1 && free; z++) if (reserved[x, z]) free = false;
                    if (free && Rand.Chance(0.88f))
                    {
                        // the door faces the street running east-west through the town, or the cardo when that is nearer
                        Rot4 face = Math.Abs((bz + ez) / 2 - mid) < Math.Abs((bx + ex) / 2 - b.gateX) ? ((bz + ez) / 2 < mid ? Rot4.North : Rot4.South)
                            : ((bx + ex) / 2 < b.gateX ? Rot4.East : Rot4.West);
                        House(map, owner, bx, bz, ex, ez, houseStone, houseFloor, door, wood, face, Put);
                        Reserve(bx, bz, ex, ez);
                    }
                    bx = ex + 3;
                }
                bz += depth + 2;
            }
            // redraw on the main thread: built during the loading of the battle (another thread), new materials cannot be made
            // and the towers would stay invisible
            LongEventHandler.ExecuteWhenFinished(() => { try { if (map.mapDrawer != null) map.mapDrawer.RegenerateEverythingNow(); } catch (Exception e) { Log.Warning("[Age of Migrations] redraw: " + e.Message); } });
        }

        private static void House(Map map, Faction owner, int ax, int az, int bx, int bz, ThingDef stone, TerrainDef floor, ThingDef door, ThingDef wood, Rot4 face,
            Func<ThingDef, ThingDef, IntVec3, Rot4, Thing> put)
        {
            int dx = (ax + bx) / 2, dz = (az + bz) / 2;
            IntVec3 doorCell = face == Rot4.North ? new IntVec3(dx, 0, bz) : face == Rot4.South ? new IntVec3(dx, 0, az) : face == Rot4.East ? new IntVec3(bx, 0, dz) : new IntVec3(ax, 0, dz);
            for (int x = ax; x <= bx; x++)
                for (int z = az; z <= bz; z++)
                {
                    var c = new IntVec3(x, 0, z);
                    if (!c.InBounds(map)) continue;
                    bool edge = x == ax || x == bx || z == az || z == bz;
                    if (!edge)
                    {
                        if (floor != null) map.terrainGrid.SetTerrain(c, floor);
                        map.roofGrid.SetRoof(c, RoofDefOf.RoofConstructed);
                        continue;
                    }
                    if (c == doorCell) put(door, wood, c, Rot4.North);
                    else put(ThingDefOf.Wall, stone, c, Rot4.North);
                    map.roofGrid.SetRoof(c, RoofDefOf.RoofConstructed);
                }
        }

        private static void Clear(IntVec3 c, Map map)
        {
            if (!c.InBounds(map)) return;
            foreach (var t in c.GetThingList(map).ToList())
                if (!(t is Pawn) && !t.Destroyed) { if (t.def.destroyable) t.Destroy(DestroyMode.Vanish); }
            var terr = c.GetTerrain(map);
            if (terr.passability == Traversability.Impassable || terr.IsWater || !terr.affordances.Contains(TerrainAffordanceDefOf.Heavy))
                map.terrainGrid.SetTerrain(c, TerrainDefOf.Soil);
            map.roofGrid.SetRoof(c, null);
        }

        // ------------------------------------------------------------------------------------------------ the gate and the wall
        public static bool GateStands(CustomBattle b) => b.gate != null && !b.gate.Destroyed && b.gate.Spawned;

        /// <summary>The spot before the gate, on the side the unit stands.</summary>
        public static IntVec3 GateFront(CustomBattle b, Vector3 from) =>
            new IntVec3(b.gateX, 0, from.z < b.wallZ ? b.wallZ - 3 : b.wallZ + 3);

        /// <summary>Where a ram stands when its head is against the gate.</summary>
        public static Vector3 RamAtGate(CustomBattle b) => new Vector3(b.gateX + 0.5f, 0f, b.wallZ - RamLength / 2f);

        public static bool Walled(CustomBattle b, Map map)
        {
            if (!b.siege || !GateStands(b)) return false;
            for (int dx = -1; dx <= 1; dx++)
            {
                var c = new IntVec3(b.breachX + dx, 0, b.wallZ);
                if (c.InBounds(map) && c.GetEdifice(map) == null) return false;
            }
            return true;
        }

        public static bool IsFortification(Thing t) =>
            t is Building_Rampart || t is Building_RomanGate || t?.def.defName == "LR_Palisade" || t?.def.defName == "LR_GateTower" || t?.def.defName == "LR_WallTower" || t?.def.defName == "LR_PersianWallTower" || t?.def == ThingDefOf.Wall || t is Building_Door;

        // ------------------------------------------------------------------------------------------------ rams
        public static SiegeRam RamOf(CustomBattle b, BattleUnit u) => b.rams.FirstOrDefault(r => r.crew == u.id);
        public static SiegeRam RamAt(CustomBattle b, IntVec3 c) =>
            b.rams.Where(r => (r.pos - c.ToVector3Shifted()).magnitude < RamLength / 2f + 0.5f).OrderBy(r => (r.pos - c.ToVector3Shifted()).sqrMagnitude).FirstOrDefault();

        public static void Assign(CustomBattle b, SiegeRam r, BattleUnit u)
        {
            foreach (var o in b.rams) if (o.crew == u.id) o.crew = -1;
            r.crew = u.id;
            u.Halt();
        }

        /// <summary>The crew pushes their ram where they are ordered; at the gate they swing it.</summary>
        public static void DriveRam(CustomBattle b, BattleUnit u, SiegeRam r, Map map, List<Pawn> alive)
        {
            if (!GateStands(b)) { r.crew = -1; r.moving = false; return; }
            Vector3? goal = null;
            if (u.order == 2) goal = RamAtGate(b);
            else if (u.order == 1) goal = u.dest.ToVector3Shifted();
            if (goal != null)
            {
                var g = goal.Value;
                // the wall stops it
                if (g.x > b.townX0 - 3 && g.x < b.townX1 + 3) g.z = Mathf.Min(g.z, b.wallZ - RamLength / 2f);
                r.goal = g;
                r.moving = (g - r.pos).magnitude > 0.4f;
                if (!r.moving && u.order == 1) u.order = 0;
            }
            else r.moving = false;
            // the crew walks beside it, in two files along its sides
            var fwd = new Vector3(Mathf.Sin(r.angle * Mathf.Deg2Rad), 0f, Mathf.Cos(r.angle * Mathf.Deg2Rad));
            var right = new Vector3(fwd.z, 0f, -fwd.x);
            for (int i = 0; i < alive.Count; i++)
            {
                int row = i / 2; float side = i % 2 == 0 ? -1f : 1f;
                Vector3 at = row < 6
                    ? r.pos + fwd * (RamLength / 2f - 1f - row * 1.1f) + right * side * (RamWidth / 2f + 0.6f)
                    : r.pos - fwd * (RamLength / 2f + 1f + (row - 6) * 0.8f) + right * side * 0.8f * ((row - 6) % 3);
                var cell = at.ToIntVec3().ClampInsideMap(map);
                if (!cell.Standable(map)) continue;
                if (alive[i].Position.DistanceTo(cell) > 1.1f) u.Go(alive[i], cell, LocomotionUrgency.Jog);
                else u.Wait(alive[i]);
            }
            if (r.moving || (r.pos - RamAtGate(b)).magnitude < 1f) u.lastEngaged = b.Tick;
        }

        private static int CrewNear(CustomBattle b, Vector3 pos, BattleUnit u, float radius) =>
            u == null ? 0 : u.Alive.Count(p => (p.DrawPos - pos).MagnitudeHorizontal() < radius);

        // ------------------------------------------------------------------------------------------------ onagers
        public static Onager OnagerOf(CustomBattle b, BattleUnit u) => b.onagers.FirstOrDefault(o => o.unit == u.id);

        public static void DriveEngine(CustomBattle b, BattleUnit u, Map map, List<Pawn> alive)
        {
            var o = OnagerOf(b, u);
            if (o == null) return;
            Vector3? aim = null;
            if (u.order == 2) { var t = b.UnitById(u.target); if (t == null || t.Gone || t.Broken) { u.order = 0; u.target = -1; } else aim = t.Center; }
            if (u.order == 3)
            {
                var ed = o.fireCell.IsValid ? o.fireCell.GetEdifice(map) : null;
                if (ed == null) { u.order = 0; o.fireCell = IntVec3.Invalid; } else aim = o.fireCell.ToVector3Shifted();
            }
            o.moving = false;
            if (u.order == 1)
            {
                o.goal = u.dest.ToVector3Shifted();
                o.moving = (o.goal - o.pos).magnitude > 0.5f;
                if (!o.moving) u.order = 0;
                else Turn(ref o.angle, o.goal - o.pos);
            }
            else if (aim != null)
            {
                var to = aim.Value - o.pos;
                Turn(ref o.angle, to);
                if (to.magnitude > OnagerRange * 0.95f) { o.goal = aim.Value - to.normalized * OnagerRange * 0.85f; o.moving = true; }
            }
            // the crew stands behind the engine
            var fwd = new Vector3(Mathf.Sin(o.angle * Mathf.Deg2Rad), 0f, Mathf.Cos(o.angle * Mathf.Deg2Rad));
            var right = new Vector3(fwd.z, 0f, -fwd.x);
            for (int i = 0; i < alive.Count; i++)
            {
                var at = o.pos - fwd * 2.8f + right * (i - (alive.Count - 1) / 2f) * 1.4f;
                var cell = at.ToIntVec3().ClampInsideMap(map);
                if (!cell.Standable(map)) continue;
                if (alive[i].Position.DistanceTo(cell) > 1.1f) u.Go(alive[i], cell, LocomotionUrgency.Jog);
                else u.Wait(alive[i]);
            }
        }

        private static void Turn(ref float angle, Vector3 to)
        {
            if (to.MagnitudeHorizontal() < 0.1f) return;
            float want = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
            angle = Mathf.MoveTowardsAngle(angle, want, 6f);
        }

        // ------------------------------------------------------------------------------------------------ every tick
        public static void Tick(CustomBattle b, Map map)
        {
            int t = b.Tick;
            // rams roll, slowly, and only with enough hands on them
            foreach (var r in b.rams)
            {
                var crew = r.crew >= 0 ? b.UnitById(r.crew) : null;
                if (crew != null && (crew.Broken || crew.Gone)) { r.crew = -1; crew = null; }
                int hands = CrewNear(b, r.pos, crew, RamLength / 2f + 2.5f);
                if (r.moving && hands >= Mathf.Min(4, crew?.AliveCount ?? 99))
                {
                    var to = r.goal - r.pos;
                    float want = Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg;
                    r.angle = Mathf.MoveTowardsAngle(r.angle, want, 0.6f);
                    float step = 0.022f * Mathf.Clamp01(hands / 6f + 0.3f);
                    if (Mathf.Abs(Mathf.DeltaAngle(r.angle, want)) < 25f) r.pos = Vector3.MoveTowards(r.pos, r.goal, step);
                    if ((r.goal - r.pos).magnitude < 0.05f) r.moving = false;
                }
                // at the gate: swing
                if (crew != null && GateStands(b) && (r.pos - RamAtGate(b)).magnitude < 1.2f && hands >= 3 && t >= r.next)
                {
                    r.next = t + 70;
                    b.gate.TakeDamage(new DamageInfo(DamageDefOf.Blunt, 60 + 12 * Mathf.Min(hands, 14), 1f, -1f, crew.Alive.FirstOrDefault()));
                    FleckMaker.ThrowDustPuff(new Vector3(b.gateX + 0.5f + Rand.Range(-1f, 1f), 0f, b.wallZ - 0.4f), map, 1.6f);
                    Find.CameraDriver?.shaker?.DoShake(0.3f);
                }
            }
            // the AI puts men to rams nobody pushes
            if (t % 300 == 150)
                foreach (var r in b.rams.Where(x => x.ai && x.crew < 0 && GateStands(b)))
                {
                    var taken = new HashSet<int>(b.rams.Select(x => x.crew));
                    var u = b.units.Where(x => x.side == r.side && !x.player && x.IsInfantry && !x.IsEngine && !x.general && !x.Broken && x.AliveCount >= 4 && !taken.Contains(x.id))
                        .OrderBy(x => (x.Center - r.pos).sqrMagnitude).FirstOrDefault();
                    if (u != null) { r.crew = u.id; u.OrderAttackNearest(b); }
                }

            // onagers roll and shoot
            foreach (var o in b.onagers)
            {
                var crew = b.UnitById(o.unit);
                if (crew == null || crew.Gone || crew.routing) continue;
                int hands = CrewNear(b, o.pos, crew, 4.5f);
                if (o.moving && hands > 0)
                {
                    o.pos = Vector3.MoveTowards(o.pos, o.goal, 0.018f * hands / 3f);
                    continue;
                }
                if (hands == 0 || t < o.next || o.stones <= 0) continue;
                if (!Target(b, map, o, crew, out var at)) continue;
                o.stones--;
                Turn(ref o.angle, at - o.pos);
                o.next = t + Mathf.RoundToInt(OnagerReload * 3f / hands) + Rand.Range(-40, 40);
                var fwd = new Vector3(Mathf.Sin(o.angle * Mathf.Deg2Rad), 0f, Mathf.Cos(o.angle * Mathf.Deg2Rad));
                var from = o.pos + fwd * 1.5f;
                float dist = (at - from).magnitude;
                at += new Vector3(Rand.Gaussian() * (0.4f + dist * 0.018f), 0f, Rand.Gaussian() * (0.4f + dist * 0.018f));
                b.shots.Add(new Shot { from = from, to = at, start = t, dur = Mathf.RoundToInt(40 + dist * 1.6f), side = o.side });
                FleckMaker.ThrowDustPuff(o.pos, map, 1.8f);
            }
            for (int i = b.shots.Count - 1; i >= 0; i--)
            {
                var s = b.shots[i];
                if (t - s.start < s.dur) continue;
                b.shots.RemoveAt(i);
                Impact(b, map, s);
            }
        }

        private static bool Target(CustomBattle b, Map map, Onager o, BattleUnit crew, out Vector3 at)
        {
            at = Vector3.zero;
            // what the commander ordered
            if (crew.order == 3 && o.fireCell.IsValid && o.fireCell.GetEdifice(map) != null)
            {
                at = o.fireCell.ToVector3Shifted();
                return (at - o.pos).magnitude <= OnagerRange;
            }
            if (crew.order == 2)
            {
                var t = b.UnitById(crew.target);
                if (t != null && !t.Gone) { at = t.Center; return (at - o.pos).magnitude <= OnagerRange; }
            }
            // at will: the wall first, as long as it keeps the attackers out
            if (o.side == 0 && Walled(b, map))
            {
                var cells = new List<IntVec3>();
                for (int dx = -1; dx <= 1; dx++)
                {
                    var c = new IntVec3(b.breachX + dx, 0, b.wallZ);
                    if (c.InBounds(map) && c.GetEdifice(map) != null) cells.Add(c);
                }
                if (cells.Count > 0 && (cells[0].ToVector3Shifted() - o.pos).magnitude <= OnagerRange)
                {
                    at = cells.RandomElement().ToVector3Shifted();
                    return true;
                }
            }
            // then the enemy, where he stands thickest, but not into a melee where our own men are
            foreach (var prey in b.units.Where(u => u.side != o.side && !u.Broken && u.AliveCount > 0 && (u.Center - o.pos).magnitude <= OnagerRange)
                .OrderByDescending(u => u.AliveCount))
            {
                var pc = prey.Center;
                if (b.units.Any(u => u.side == o.side && !u.Gone && (u.Center - pc).magnitude < 6f)) continue;
                at = pc;
                return true;
            }
            return false;
        }

        private static void Impact(CustomBattle b, Map map, Shot s)
        {
            var cell = s.to.ToIntVec3();
            if (!cell.InBounds(map)) return;
            var instigator = b.units.Where(u => u.side == s.side).SelectMany(u => u.Alive).FirstOrDefault();
            var ed = cell.GetEdifice(map);
            if (ed != null && !ed.Destroyed) ed.TakeDamage(new DamageInfo(DamageDefOf.Blunt, 480, 1f, -1f, instigator));
            try { GenExplosion.DoExplosion(cell, map, 1.9f, DamageDefOf.Bomb, instigator, damAmount: 34, armorPenetration: 0.45f); }
            catch (Exception e) { Log.ErrorOnce("[Age of Migrations] onager impact: " + e.Message, 77341); }
            foreach (var u in b.units)
                if (u.side != s.side && !u.Gone && u.Alive.Any(p => p.Position.DistanceTo(cell) < 3.5f)) u.morale -= 7f;
            Find.CameraDriver?.shaker?.DoShake(0.6f);
        }

        // ------------------------------------------------------------------------------------------------ drawing
        public static void Draw(CustomBattle b, Map map)
        {
            if (!b.siege) return;
            foreach (var o in b.onagers)
            {
                var pos = o.pos; pos.y = AltitudeLayer.ItemImportant.AltitudeFor();
                Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(pos, Quaternion.AngleAxis(o.angle, Vector3.up), new Vector3(3.6f, 1f, 4.8f)), OnagerMat, 0);
            }
            foreach (var r in b.rams)
            {
                var pos = r.pos; pos.y = AltitudeLayer.ItemImportant.AltitudeFor() + 0.01f;
                Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(pos, Quaternion.AngleAxis(r.angle, Vector3.up), new Vector3(RamWidth + 0.5f, 1f, RamLength + 0.4f)), RamMat, 0);
            }
            int t = b.Tick;
            foreach (var s in b.shots)
            {
                float f = Mathf.Clamp01((t - s.start) / (float)s.dur);
                var p = Vector3.Lerp(s.from, s.to, f);
                float h = Mathf.Sin(f * Mathf.PI) * (s.to - s.from).magnitude * 0.22f;
                p.z += h;
                p.y = AltitudeLayer.MoteOverhead.AltitudeFor();
                float size = 0.7f + h * 0.03f;
                Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(p, Quaternion.AngleAxis(f * 720f, Vector3.up), new Vector3(size, 1f, size)), StoneMat, 0);
            }
            // the selected engines: their reach and their mark
            foreach (var u in BattleUI.Selected(b))
            {
                if (u.IsEngine)
                {
                    var o = OnagerOf(b, u);
                    if (o == null) continue;
                    GenDraw.DrawRadiusRing(o.pos.ToIntVec3(), Mathf.Min(OnagerRange, GenRadial.MaxRadialPatternRadius - 1f), new Color(1f, 0.6f, 0.25f));
                    if (u.order == 3 && o.fireCell.IsValid) GenDraw.DrawLineBetween(o.pos, o.fireCell.ToVector3Shifted(), SimpleColor.Red);
                    // what a right-click here would aim at
                    var aim = FortNear(b, UI.MouseCell(), map);
                    if (aim != null && aim.Faction != Faction.OfPlayer && o.stones > 0)
                        GenDraw.DrawTargetHighlightWithLayer(aim.Position.ToVector3Shifted(), AltitudeLayer.MetaOverlays);
                }
                var r = RamOf(b, u);
                if (r != null) GenDraw.DrawLineBetween(u.Center, r.pos, SimpleColor.Yellow);
            }
        }

        /// <summary>The state of the wall, gate or house under the mouse.</summary>
        public static void HoverInfo(CustomBattle b, Map map)
        {
            if (!b.siege || map == null || Event.current.type != EventType.Repaint) return;
            var c = UI.MouseCell();
            string title = null; float hp = 0f, max = 1f;
            var ram = RamAt(b, c);
            if (ram != null)
            {
                var crew = ram.crew >= 0 ? b.UnitById(ram.crew) : null;
                title = "Battering ram";
                var line = crew != null ? "Pushed by " + crew.ShortLabel : ram.side == b.PlayerSide ? "No crew: select an infantry unit and right-click the ram" : "No crew";
                Box(title, line, -1f);
                return;
            }
            var ed = c.InBounds(map) ? c.GetEdifice(map) : null;
            if (ed == null || !ed.def.useHitPoints || !IsFortification(ed)) return;
            hp = ed.HitPoints; max = Mathf.Max(1, ed.MaxHitPoints);
            float pct = hp / max;
            string state = pct >= 0.99f ? "Intact" : pct > 0.66f ? "Scarred" : pct > 0.33f ? "Damaged" : "Crumbling";
            Box(ed.LabelCap, $"{state}  ·  {Mathf.RoundToInt(hp)} / {Mathf.RoundToInt(max)}", pct);
        }

        private static void Box(string title, string line, float pct)
        {
            var m = Event.current.mousePosition;
            var r = new Rect(m.x + 18f, m.y + 14f, 240f, pct >= 0f ? 62f : 46f);
            if (r.xMax > UI.screenWidth) r.x = m.x - r.width - 10f;
            Widgets.DrawBoxSolid(r, new Color(0.08f, 0.07f, 0.06f, 0.9f));
            GUI.color = UIStyle.Hair; Widgets.DrawBox(r, 1); GUI.color = Color.white;
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(r.x + 8f, r.y + 4f, r.width - 16f, 22f), title);
            Text.Font = GameFont.Tiny; GUI.color = new Color(0.85f, 0.8f, 0.7f);
            Widgets.Label(new Rect(r.x + 8f, r.y + 24f, r.width - 16f, 18f), line);
            GUI.color = Color.white; Text.Font = GameFont.Small;
            if (pct >= 0f)
            {
                var bar = new Rect(r.x + 8f, r.y + 44f, r.width - 16f, 10f);
                Widgets.DrawBoxSolid(bar, new Color(0f, 0f, 0f, 0.6f));
                GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(pct), bar.height), pct < 0.34f ? BarLow : BarFill);
            }
        }
    }
}
