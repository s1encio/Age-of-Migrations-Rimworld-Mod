using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace AgeOfMigrations
{
    // The people of a town go about the whole town, from building to building, instead of all standing about its middle
    // (the vanilla "defend base" duty keeps them within twelve cells of the map's centre). Whoever comes at them with
    // weapons, they fight wherever they are.

    [HarmonyPatch(typeof(LordToil_DefendBase), nameof(LordToil_DefendBase.UpdateAllDuties))]
    public static class Patch_TownLife
    {
        private static DutyDef duty;

        public static void Postfix(LordToil_DefendBase __instance)
        {
            var lord = __instance.lord;
            var map = lord?.Map;
            if (map == null || !(map.Parent is Settlement) || lord.faction == null || lord.faction.IsPlayer) return;
            if (CustomBattle.Get?.active == true) return;            // a battle commands its own men
            duty = duty ?? DefDatabase<DutyDef>.GetNamedSilentFail("LR_TownLife");
            if (duty == null) return;
            foreach (var p in lord.ownedPawns)
                if (p.RaceProps.Humanlike) p.mindState.duty = new PawnDuty(duty, __instance.baseCenter);
        }
    }

    public class JobGiver_TownStroll : ThinkNode_JobGiver
    {
        protected override Job TryGiveJob(Pawn pawn)
        {
            var map = pawn.Map;
            if (map == null) return null;
            // a while in one place, talking or looking on
            if (Rand.Chance(0.4f))
            {
                var w = JobMaker.MakeJob(JobDefOf.Wait_Wander);
                w.expiryInterval = Rand.Range(400, 1500);
                return w;
            }
            // then on to some other building of the town: a house, the forum, the baths, the walls
            var mine = map.listerBuildings.allBuildingsNonColonist.Where(b => b.Faction == pawn.Faction && b.def.size.x * b.def.size.z <= 9).ToList();
            for (int i = 0; i < 10 && mine.Count > 0; i++)
            {
                var near = mine.RandomElement().Position;
                if (!CellFinder.TryFindRandomCellNear(near, map, 5, c => c.Standable(map) && !c.IsForbidden(pawn) && c.GetFirstPawn(map) == null, out IntVec3 cell)) continue;
                if (!pawn.CanReach(cell, PathEndMode.OnCell, Danger.Some)) continue;
                var j = JobMaker.MakeJob(JobDefOf.GotoWander, cell);
                j.locomotionUrgency = LocomotionUrgency.Walk;
                j.expiryInterval = 4000;
                return j;
            }
            return null;
        }
    }
}
