using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace AgeOfMigrations
{
    /// <summary>
    /// Camp watchtowers: the sentries in them loose arrows at any enemy in range (not very accurately: the shots fall
    /// around the mark more often than on it). The enemy, for his part, tries to burn them down: raiders near a tower turn
    /// aside to it, and whoever stands close to it puts a torch to its timbers.
    /// </summary>
    public class MapComponent_Watchtowers : MapComponent
    {
        public const float Range = 26f;
        private readonly Dictionary<Thing, int> nextShot = new Dictionary<Thing, int>();
        // gates taken from the inside, as in Total War: they no longer shoot, and open for those who took them
        private List<Thing> captured = new List<Thing>();
        private List<Faction> capturedFrom = new List<Faction>();
        private readonly Dictionary<Thing, int> progress = new Dictionary<Thing, int>();
        public const int CaptureTicks = 300;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Collections.Look(ref captured, "capturedGates", LookMode.Reference);
            Scribe_Collections.Look(ref capturedFrom, "capturedFrom", LookMode.Reference);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (captured == null) captured = new List<Thing>();
                if (capturedFrom == null) capturedFrom = new List<Faction>();
            }
        }

        public bool IsCaptured(Thing gate) => captured.Contains(gate);
        private static ThingDef towerDef, arrow;
        private static SoundDef shotSound;

        public MapComponent_Watchtowers(Map map) : base(map) { }

        private static ThingDef TowerDef => towerDef ?? (towerDef = DefDatabase<ThingDef>.GetNamedSilentFail("LR_CampWatchtower"));
        // the great gatehouses of the cities have archers in their towers too
        private static List<ThingDef> shooters;
        private static List<ThingDef> Shooters => shooters ?? (shooters = new[] { "LR_CampWatchtower", "LR_RomanGate", "LR_PersianGate", "LR_WallTower", "LR_PersianWallTower" }
            .Select(n => DefDatabase<ThingDef>.GetNamedSilentFail(n)).Where(d => d != null).ToList());
        private static ThingDef Arrow => arrow ?? (arrow = DefDatabase<ThingDef>.GetNamedSilentFail("Arrow_Recurve") ?? DefDatabase<ThingDef>.GetNamedSilentFail("Arrow_Short")
                                                       ?? DefDatabase<ThingDef>.GetNamedSilentFail("Arrow_Great"));

        public override void MapComponentTick()
        {
            int t = Find.TickManager.TicksGame;
            if (t % 30 != 0 || Shooters.Count == 0) return;
            foreach (var def in Shooters)
            foreach (var tower in map.listerThings.ThingsOfDef(def).ToList())
            {
                if (tower.Destroyed || !tower.Spawned || tower.Faction == null) continue;
                try
                {
                    if (tower is Building_RomanGate) { Capture(tower); if (!captured.Contains(tower)) Shoot(tower, t); continue; }   // stone gates do not burn
                    if (def != TowerDef) { Shoot(tower, t); continue; }                                                           // nor stone towers
                    Shoot(tower, t);
                    if (t % 120 == 0) Torch(tower);
                    if (t % 600 == 300) SendBurners(tower);
                }
                catch (System.Exception e) { Log.ErrorOnce("[Age of Migrations] watchtower: " + e.Message, 77701); }
            }
        }

        private bool Hostile(Pawn p, Thing tower) =>
            p.Spawned && !p.Dead && !p.Downed && p.RaceProps.Humanlike && p.Faction != null && p.Faction.HostileTo(tower.Faction);

        private void Shoot(Thing tower, int t)
        {
            if (Arrow == null) return;
            if (nextShot.TryGetValue(tower, out int ready) && t < ready) return;
            if (tower.IsBurning()) return;                     // the sentries have fled the flames
            var centre = tower.TrueCenter();
            var rect = tower.OccupiedRect();
            Pawn target = null; float best = float.MaxValue;
            foreach (var p in map.mapPawns.AllPawnsSpawned)
            {
                if (!Hostile(p, tower)) continue;
                float d = (p.DrawPos - centre).MagnitudeHorizontal();
                if (d > Range || d >= best) continue;
                var from = rect.ClosestCellTo(p.Position);
                if (!GenSight.LineOfSight(from, p.Position, map, true)) continue;
                target = p; best = d;
            }
            if (target == null) return;
            nextShot[tower] = t + Rand.Range(285, 316);          // an arrow every five seconds
            // not very accurate: one shot in three goes where it is aimed, the rest fall about the mark
            LocalTargetInfo used = target;
            if (!Rand.Chance(0.33f))
            {
                var miss = target.Position + GenRadial.RadialPattern[Rand.Range(1, GenRadial.NumCellsInRadius(2.9f))];
                if (miss.InBounds(map)) used = miss;
            }
            var origin = centre + new Vector3(0f, 0f, 1.2f);
            var proj = (Projectile)GenSpawn.Spawn(Arrow, rect.ClosestCellTo(target.Position), map);
            proj.Launch(tower, origin, used, target, ProjectileHitFlags.All, false, null);
            if (shotSound == null) shotSound = DefDatabase<SoundDef>.GetNamedSilentFail("Bow_Recurve") ?? DefDatabase<SoundDef>.GetNamedSilentFail("Bow_Short");
            shotSound?.PlayOneShot(new TargetInfo(tower.Position, map));
        }

        /// <summary>The square just inside a gate, where it is held from.</summary>
        private static CellRect Inside(Thing gate)
        {
            var r = gate.OccupiedRect();
            var f = gate.Rotation.FacingCell;          // a gate points into the town
            var a = r.CenterCell + f * 3;
            return CellRect.CenteredOn(a, Mathf.Max(r.Width, r.Height) / 2 + 1).ClipInsideMap(gate.Map);
        }

        /// <summary>Whoever stands just inside the gate with none of the other side to stop him takes it, in five seconds.</summary>
        private void Capture(Thing gate)
        {
            int i = captured.IndexOf(gate);
            var holder = gate.Faction;
            var owner = i >= 0 ? capturedFrom[i] : holder;              // the town's own people
            var zone = Inside(gate);
            var near = zone.ExpandedBy(2);
            var inZone = map.mapPawns.AllPawnsSpawned.Where(p => !p.Dead && !p.Downed && p.RaceProps.Humanlike && p.Faction != null && zone.Contains(p.Position)).ToList();
            bool holderNear = map.mapPawns.AllPawnsSpawned.Any(p => !p.Dead && !p.Downed && p.RaceProps.Humanlike && p.Faction == holder && near.Contains(p.Position));
            var taker = inZone.FirstOrDefault(p => p.Faction.HostileTo(holder));
            if (taker == null || holderNear)
            {
                if (progress.ContainsKey(gate)) progress.Remove(gate);
                return;
            }
            progress.TryGetValue(gate, out int got);
            got += 30;
            progress[gate] = got;
            bool retaking = taker.Faction == owner;
            if (got % 90 == 0 && got < CaptureTicks)
                MoteMaker.ThrowText(gate.DrawPos + new Vector3(0f, 0f, 1f), map, (retaking ? "Retaking the gate " : "Taking the gate ") + Mathf.RoundToInt(100f * got / CaptureTicks) + "%", Color.yellow, 2f);
            if (got < CaptureTicks) return;
            progress.Remove(gate);
            gate.SetFaction(taker.Faction);
            if (retaking) { captured.RemoveAt(i); capturedFrom.RemoveAt(i); }
            else if (i < 0) { captured.Add(gate); capturedFrom.Add(owner); }
            MoteMaker.ThrowText(gate.DrawPos + new Vector3(0f, 0f, 1f), map, retaking ? "Gate retaken!" : "Gate captured!", retaking ? Color.cyan : Color.yellow, 3.5f);
            bool you = taker.Faction == Faction.OfPlayer || holder == Faction.OfPlayer;
            if (you)
                Messages.Message(retaking ? "The defenders have taken back the gate: its towers shoot again."
                                          : $"The gate has been taken from the inside by the {taker.Faction.Name}: its towers fall silent, and it opens for them.",
                    new TargetInfo(gate.Position, map), taker.Faction == Faction.OfPlayer ? MessageTypeDefOf.PositiveEvent : MessageTypeDefOf.NegativeEvent, false);
        }

        /// <summary>Whoever of the enemy stands close to a tower sets its timbers alight.</summary>
        private void Torch(Thing tower)
        {
            var rect = tower.OccupiedRect().ExpandedBy(2);
            foreach (var p in map.mapPawns.AllPawnsSpawned.ToList())
            {
                if (!Hostile(p, tower) || !rect.Contains(p.Position) || p.InMentalState && p.MentalStateDef == MentalStateDefOf.PanicFlee) continue;
                if (!Rand.Chance(0.15f)) continue;
                var cell = tower.OccupiedRect().Cells.Where(c => c.AdjacentTo8WayOrInside(p.Position) || c.DistanceTo(p.Position) < 2.5f).DefaultIfEmpty(tower.Position).RandomElement();
                if (FireUtility.TryStartFireIn(cell, map, Rand.Range(0.4f, 0.8f), p))
                {
                    FleckMaker.ThrowMicroSparks(cell.ToVector3Shifted(), map);
                    if (tower.Faction == Faction.OfPlayer || p.Faction == Faction.OfPlayer)
                        Messages.Message($"{p.LabelShort} sets fire to the watchtower.", new TargetInfo(tower.Position, map), MessageTypeDefOf.NegativeEvent, false);
                }
                break;
            }
        }

        /// <summary>The enemy's men near a standing tower turn aside to burn it.</summary>
        private void SendBurners(Thing tower)
        {
            if (tower.IsBurning()) return;
            var centre = tower.TrueCenter();
            var burner = map.mapPawns.AllPawnsSpawned.Where(p => Hostile(p, tower) && p.Faction != Faction.OfPlayer && !p.InMentalState
                    && (p.DrawPos - centre).MagnitudeHorizontal() < 34f && p.CurJobDef != JobDefOf.AttackMelee)
                .OrderBy(p => (p.DrawPos - centre).sqrMagnitude).FirstOrDefault();
            if (burner == null) return;
            var spot = tower.OccupiedRect().ExpandedBy(1).EdgeCells.Where(c => c.Standable(map) && burner.CanReach(c, PathEndMode.OnCell, Danger.Deadly))
                .OrderBy(c => c.DistanceToSquared(burner.Position)).FirstOrDefault();
            if (!spot.IsValid || spot == IntVec3.Zero) return;
            var job = JobMaker.MakeJob(JobDefOf.Goto, spot);
            job.locomotionUrgency = LocomotionUrgency.Jog;
            job.expiryInterval = 900;
            burner.jobs.StartJob(job, JobCondition.InterruptForced, null, false, true);
        }
    }
}
