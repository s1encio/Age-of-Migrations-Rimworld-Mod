using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace AgeOfMigrations
{
    // =====================================================================================================================
    // Custom battle: the siege. The defenders hold a walled town in the north of the field, the attackers come from the
    // south with battering rams and onagers. Rams break the gate; onagers batter a stretch of wall until it falls, then
    // throw stones into the enemy ranks.
    // =====================================================================================================================

    public class Onager : IExposable
    {
        public IntVec3 pos;
        public int side, next;
        public void ExposeData()
        {
            Scribe_Values.Look(ref pos, "pos"); Scribe_Values.Look(ref side, "side"); Scribe_Values.Look(ref next, "next");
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
        public const int OnagerRange = 80, OnagerReload = 420;
        private static readonly Material RamMat = MaterialPool.MatFrom("Things/LR/Siege/LR_Ram", ShaderDatabase.Cutout);
        private static readonly Material OnagerMat = MaterialPool.MatFrom("Things/LR/Siege/LR_Onager", ShaderDatabase.Cutout);
        private static readonly Material StoneMat = MaterialPool.MatFrom("Things/LR/Siege/LR_Stone", ShaderDatabase.Cutout);

        /// <summary>Builds the town wall across the whole field with a gatehouse in the middle.</summary>
        public static void Build(CustomBattle b, Map map, Faction owner, bool persian)
        {
            int W = map.Size.x, H = map.Size.z;
            b.wallZ = Mathf.RoundToInt(H * 0.68f);
            b.gateX = W / 2;
            b.breachX = b.gateX + (Rand.Bool ? 14 : -14);
            var wallDef = DefDatabase<ThingDef>.GetNamedSilentFail(persian ? "LR_PersianCityWall" : "LR_CityWall") ?? DefDatabase<ThingDef>.GetNamedSilentFail("LR_CityWall");
            var gateDef = DefDatabase<ThingDef>.GetNamedSilentFail(persian ? "LR_PersianGate" : "LR_RomanGate") ?? DefDatabase<ThingDef>.GetNamedSilentFail("LR_RomanGate");
            var towerDef = DefDatabase<ThingDef>.GetNamedSilentFail("LR_GateTower");
            var stone = DefDatabase<ThingDef>.GetNamedSilentFail(persian ? "BlocksSandstone" : "BlocksGranite") ?? ThingDefOf.BlocksGranite;
            var walk = DefDatabase<TerrainDef>.GetNamedSilentFail("LR_WallWalk");
            var road = DefDatabase<TerrainDef>.GetNamedSilentFail(persian ? "FlagstoneSandstone" : "FlagstoneGranite");

            // clear a strip for the wall, the walk behind it and the ground before it
            for (int x = 0; x < W; x++)
                for (int z = b.wallZ - 3; z <= b.wallZ + 3; z++)
                    Clear(new IntVec3(x, 0, z), map);
            // and the road from the gate into the town
            for (int z = b.wallZ - 3; z < Mathf.Min(H - 2, b.wallZ + 30); z++)
                for (int x = b.gateX - 2; x <= b.gateX + 2; x++)
                {
                    var c = new IntVec3(x, 0, z);
                    Clear(c, map);
                    if (road != null && z > b.wallZ) map.terrainGrid.SetTerrain(c, road);
                }

            for (int x = 0; x < W; x++)
            {
                var c = new IntVec3(x, 0, b.wallZ);
                int off = x - b.gateX;
                if (Math.Abs(off) <= 1) continue;
                if (walk != null) for (int z = 1; z <= 2; z++) map.terrainGrid.SetTerrain(new IntVec3(x, 0, b.wallZ + z), walk);
                ThingDef def = Math.Abs(off) <= 3 && towerDef != null ? towerDef : wallDef;
                if (def == null) continue;
                var t = ThingMaker.MakeThing(def, def.MadeFromStuff ? stone : null);
                t.SetFaction(owner);
                GenSpawn.Spawn(t, c, map, Rot4.North, WipeMode.Vanish);
            }
            if (gateDef != null)
            {
                var g = ThingMaker.MakeThing(gateDef, gateDef.MadeFromStuff ? stone : null);
                g.SetFaction(owner);
                GenSpawn.Spawn(g, new IntVec3(b.gateX, 0, b.wallZ), map, Rot4.North, WipeMode.Vanish);
                b.gate = g as Building;
            }
        }

        private static void Clear(IntVec3 c, Map map)
        {
            if (!c.InBounds(map)) return;
            foreach (var t in c.GetThingList(map).ToList())
                if (!(t is Pawn) && !t.Destroyed) t.Destroy(DestroyMode.Vanish);
            var terr = c.GetTerrain(map);
            if (terr.passability == Traversability.Impassable || terr.IsWater || !terr.affordances.Contains(TerrainAffordanceDefOf.Heavy))
                map.terrainGrid.SetTerrain(c, TerrainDefOf.Soil);
            map.roofGrid.SetRoof(c, null);
        }

        public static bool GateStands(CustomBattle b) => b.gate != null && !b.gate.Destroyed && b.gate.Spawned;

        /// <summary>The spot before the gate, on the side the unit stands.</summary>
        public static IntVec3 GateFront(CustomBattle b, Vector3 from) =>
            new IntVec3(b.gateX, 0, from.z < b.wallZ ? b.wallZ - 3 : b.wallZ + 3);

        public static float DistToGate(CustomBattle b, IntVec3 c)
        {
            if (!GateStands(b)) return 999f;
            return b.gate.OccupiedRect().ClosestCellTo(c).DistanceTo(c);
        }

        /// <summary>The onagers: reload, choose a mark, loose.</summary>
        public static void Tick(CustomBattle b, Map map)
        {
            int t = b.Tick;
            if (b.onagers != null)
                foreach (var o in b.onagers)
                {
                    if (t < o.next) continue;
                    o.next = t + OnagerReload + Rand.Range(-60, 60);
                    if (!Target(b, map, o, out var at)) continue;
                    var from = o.pos.ToVector3Shifted() + new Vector3(0f, 0f, o.side == 0 ? 1.2f : -1.2f);
                    float dist = (at - from).magnitude;
                    b.shots.Add(new Shot { from = from, to = at, start = t, dur = Mathf.RoundToInt(40 + dist * 1.6f), side = o.side });
                    FleckMaker.ThrowDustPuff(o.pos.ToVector3Shifted(), map, 1.6f);
                }
            for (int i = b.shots.Count - 1; i >= 0; i--)
            {
                var s = b.shots[i];
                if (t - s.start < s.dur) continue;
                b.shots.RemoveAt(i);
                Impact(b, map, s);
            }
        }

        private static bool Target(CustomBattle b, Map map, Onager o, out Vector3 at)
        {
            at = Vector3.zero;
            // the wall first, as long as it keeps the attackers out
            if (o.side == 0 && Walled(b, map))
            {
                var cells = new List<IntVec3>();
                for (int dx = -2; dx <= 2; dx++)
                {
                    var c = new IntVec3(b.breachX + dx, 0, b.wallZ);
                    if (c.InBounds(map) && c.GetEdifice(map) != null) cells.Add(c);
                }
                if (cells.Count > 0 && cells[0].DistanceTo(o.pos) <= OnagerRange)
                {
                    at = cells.RandomElement().ToVector3Shifted() + new Vector3(Rand.Range(-0.8f, 0.8f), 0f, Rand.Range(-0.6f, 0.6f));
                    return true;
                }
            }
            // then the enemy, where he stands thickest
            var prey = b.units.Where(u => u.side != o.side && !u.Broken && u.AliveCount > 0 && (u.Center - o.pos.ToVector3Shifted()).magnitude <= OnagerRange)
                .OrderByDescending(u => u.AliveCount).FirstOrDefault();
            if (prey == null) return false;
            // not into a melee where our own men are
            var pc = prey.Center;
            if (b.units.Any(u => u.side == o.side && !u.Gone && (u.Center - pc).magnitude < 6f)) return false;
            at = pc + new Vector3(Rand.Range(-2.5f, 2.5f), 0f, Rand.Range(-2.5f, 2.5f));
            return true;
        }

        /// <summary>The wall still stands between the armies: neither the gate nor the battered stretch has fallen.</summary>
        public static bool Walled(CustomBattle b, Map map)
        {
            if (!b.siege) return false;
            if (!GateStands(b)) return false;
            for (int dx = -1; dx <= 1; dx++)
            {
                var c = new IntVec3(b.breachX + dx, 0, b.wallZ);
                if (c.InBounds(map) && c.GetEdifice(map) == null) return false;
            }
            return true;
        }

        private static void Impact(CustomBattle b, Map map, Shot s)
        {
            var cell = s.to.ToIntVec3();
            if (!cell.InBounds(map)) return;
            var instigator = b.units.Where(u => u.side == s.side).SelectMany(u => u.Alive).FirstOrDefault();
            var ed = cell.GetEdifice(map);
            if (ed != null && !ed.Destroyed) ed.TakeDamage(new DamageInfo(DamageDefOf.Blunt, 240, 1f, -1f, instigator));
            try { GenExplosion.DoExplosion(cell, map, 1.6f, DamageDefOf.Bomb, instigator, damAmount: 20, armorPenetration: 0.3f); }
            catch (Exception e) { Log.ErrorOnce("[Age of Migrations] onager impact: " + e.Message, 77341); }
            foreach (var u in b.units)
                if (u.side != s.side && !u.Gone && u.Alive.Any(p => p.Position.DistanceTo(cell) < 3.5f)) u.morale -= 4f;
            Find.CameraDriver?.shaker?.DoShake(0.6f);
        }

        /// <summary>Rams batter the gate once a second while their unit stands at it.</summary>
        public static void Batter(CustomBattle b, BattleUnit u, Map map)
        {
            if (!u.ram || !GateStands(b)) return;
            var alive = u.Alive;
            if (alive.Count == 0 || !alive.Any(p => DistToGate(b, p.Position) <= 2.5f)) return;
            b.gate.TakeDamage(new DamageInfo(DamageDefOf.Blunt, 130, 1f, -1f, alive[0]));
            FleckMaker.ThrowDustPuff(b.gate.Position.ToVector3Shifted() + new Vector3(Rand.Range(-1f, 1f), 0f, -0.6f), map, 1.4f);
            Find.CameraDriver?.shaker?.DoShake(0.25f);
        }

        public static void Draw(CustomBattle b, Map map)
        {
            if (!b.siege) return;
            float alt = AltitudeLayer.ItemImportant.AltitudeFor();
            if (b.onagers != null)
                foreach (var o in b.onagers)
                {
                    var pos = o.pos.ToVector3Shifted(); pos.y = alt;
                    var rot = Quaternion.AngleAxis(o.side == 0 ? 0f : 180f, Vector3.up);
                    Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(pos, rot, new Vector3(3.2f, 1f, 4f)), OnagerMat, 0);
                }
            if (GateStands(b))
                foreach (var u in b.units)
                {
                    if (!u.ram || u.Gone || u.AliveCount == 0) continue;
                    var c = u.Center;
                    var front = GateFront(b, c).ToVector3Shifted();
                    Vector3 pos; float ang;
                    if ((c - front).magnitude < 6f) { pos = new Vector3(b.gateX + 0.5f, 0f, c.z < b.wallZ ? b.wallZ - 1.6f : b.wallZ + 2.6f); ang = c.z < b.wallZ ? 0f : 180f; }
                    else { pos = c; ang = Mathf.Atan2(u.dirX, u.dirZ) * Mathf.Rad2Deg; }
                    pos.y = AltitudeLayer.Item.AltitudeFor();
                    Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(pos, Quaternion.AngleAxis(ang, Vector3.up), new Vector3(2.4f, 1f, 3.6f)), RamMat, 0);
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
        }
    }
}
