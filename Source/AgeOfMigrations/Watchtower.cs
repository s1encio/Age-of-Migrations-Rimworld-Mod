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
        private static ThingDef towerDef, arrow;
        private static SoundDef shotSound;

        public MapComponent_Watchtowers(Map map) : base(map) { }

        private static ThingDef TowerDef => towerDef ?? (towerDef = DefDatabase<ThingDef>.GetNamedSilentFail("LR_CampWatchtower"));
        // the great gatehouses of the cities have archers in their towers too
        private static List<ThingDef> shooters;
        private static List<ThingDef> Shooters => shooters ?? (shooters = new[] { "LR_CampWatchtower", "LR_RomanGate", "LR_PersianGate" }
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
                    Shoot(tower, t);
                    if (def != TowerDef) continue;                     // stone gates do not burn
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
