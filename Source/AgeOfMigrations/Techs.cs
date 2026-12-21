using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace AgeOfMigrations
{
    /// <summary>What each people knows, and what that does for it. The player's knowledge is the research tree; the other
    /// peoples study the same trees of their culture at their own pace, so a Roman army in turn 40 is not the army of turn 1
    /// whoever leads it. Every bonus is applied the same way for them as for you.</summary>
    public static class Techs
    {
        private static readonly List<CampaignTechDef> none = new List<CampaignTechDef>();

        public static List<CampaignTechDef> Known(Faction f)
        {
            var c = WorldComponent_Campaign.Get;
            if (c == null || f == null) return none;
            if (f == c.ruled) return c.known ?? none;
            var st = c.ai?.FirstOrDefault(x => x.faction == f);
            return st?.known ?? none;
        }

        public static float Strength(Faction f) => Known(f).Sum(t => t.strengthPct);
        public static float Siege(Faction f) => Known(f).Sum(t => t.siegePct);
        public static float Losses(Faction f) => Known(f).Sum(t => t.lossesPct);
        public static float Upkeep(Faction f) => Known(f).Sum(t => t.upkeepPct);
        public static float Gold(Faction f) => Known(f).Sum(t => t.goldPct);
        public static int Move(Faction f) => Known(f).Sum(t => t.moveBonus);
        /// <summary>How many of the fallen come back thanks to marching camps and physicians: at most half.</summary>
        public static float Saved(Faction f) => Mathf.Clamp(-Losses(f), 0f, 0.5f);

        /// <summary>One turn of study for a people of the AI: roots known from the start, then one technology at a time,
        /// as many turns as the player would need with the same number of towns. At war it favours the military band.</summary>
        public static void AITurn(WorldComponent_Campaign c, AIState st, int towns, bool atWar)
        {
            var f = st.faction;
            if (f == null) return;
            if (st.known == null) st.known = new List<CampaignTechDef>();
            string cu = WorldComponent_Campaign.CultureOf(f.def);
            var tree = DefDatabase<CampaignTechDef>.AllDefsListForReading.Where(t => t.culture == cu).ToList();
            foreach (var t in tree) if (t.tier == 0 && !st.known.Contains(t)) st.known.Add(t);
            if (st.researching == null || st.known.Contains(st.researching))
            {
                var open = tree.Where(t => !st.known.Contains(t) && t.prerequisites.All(st.known.Contains)).ToList();
                if (open.Count == 0) { st.researching = null; return; }
                st.researching = open.OrderBy(t => t.cost * (atWar == (t.branch == "Military") ? 0.6f : 1f) * Rand.Range(0.8f, 1.25f)).First();
                st.researchProgress = 0;
            }
            st.researchProgress++;
            int points = 4 + Mathf.RoundToInt(towns * 1.5f) + Mathf.RoundToInt(st.known.Sum(t => t.researchPct) * 10f);
            int baseTurns = Mathf.Clamp(Mathf.CeilToInt(st.researching.cost / 30f), 1, 10);
            int need = Mathf.Max(1, Mathf.CeilToInt(baseTurns * Mathf.Clamp(8f / (4f + points), 0.4f, 1f)));
            if (st.researchProgress >= need)
            {
                st.known.Add(st.researching);
                st.researching = null; st.researchProgress = 0;
            }
        }
    }
}
