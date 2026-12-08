using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace AgeOfMigrations
{
    /// <summary>
    /// What each people wants, after the history of the age: the Saxons cross to Britannia, the Franks push into Gallia,
    /// the Visigoths wander from the Balkans through Italia to Aquitania and Hispania, the Vandals strike into the Balkans
    /// and then reach for Africa, the Ostrogoths make for Italia, the Huns raid the Danube lands, Persia presses on Armenia
    /// and Mesopotamia. Each campaign draws its own version: at every step one of a few regions is chosen, and now and
    /// then two steps change places. A people works on its first goal it does not yet hold, and goes to war for it.
    /// </summary>
    public static class AIGoals
    {
        // every step: the regions one of which is chosen for this campaign
        private static readonly Dictionary<string, string[][]> Plans = new Dictionary<string, string[][]>
        {
            { "LR_Saxons", new[] { new[] { "Britannia" }, new[] { "Gallia" }, new[] { "Britannia" } } },
            { "LR_Franks", new[] { new[] { "Gallia" }, new[] { "Gallia", "Raetia" }, new[] { "Aquitania" } } },
            { "LR_Visigoths", new[] { new[] { "Moesia", "Thracia" }, new[] { "Macedonia", "Achaea" }, new[] { "Italia" }, new[] { "Aquitania" }, new[] { "Hispania" } } },
            { "LR_Ostrogoths", new[] { new[] { "Pannonia" }, new[] { "Dalmatia", "Moesia" }, new[] { "Italia" } } },
            { "LR_Vandals", new[] { new[] { "Pannonia", "Dalmatia" }, new[] { "Moesia", "Macedonia", "Thracia" }, new[] { "Africa" }, new[] { "Mauretania" } } },
            { "LR_Huns", new[] { new[] { "Pannonia", "Dacia" }, new[] { "Moesia", "Thracia" }, new[] { "Gallia", "Italia" } } },
            { "LR_Sassanids", new[] { new[] { "Armenia" }, new[] { "Mesopotamia", "Syria" }, new[] { "Cappadocia", "Syria" }, new[] { "Palaestina", "Aegyptus" } } },
            { "LR_EasternEmpire", new[] { new[] { "Thracia", "Moesia" }, new[] { "Armenia" }, new[] { "Africa" }, new[] { "Italia" } } },
            { "LR_WesternEmpire", new[] { new[] { "Italia" }, new[] { "Gallia", "Raetia" }, new[] { "Hispania", "Britannia" }, new[] { "Africa" } } },
        };

        private static bool IsRoman(Faction f) => f?.def.defName == "LR_WesternEmpire" || f?.def.defName == "LR_EasternEmpire";

        public static void Ensure(AIState st)
        {
            if (st.goals != null && st.goals.Count > 0) return;
            st.goals = new List<string>();
            if (st.faction == null || !Plans.TryGetValue(st.faction.def.defName, out var plan)) return;
            foreach (var step in plan) st.goals.Add(step.RandomElement());
            // the order is not fixed: sometimes two later steps change places
            for (int i = 1; i + 1 < st.goals.Count; i++)
                if (Rand.Chance(0.25f)) { var t = st.goals[i]; st.goals[i] = st.goals[i + 1]; st.goals[i + 1] = t; i++; }
        }

        public static string RegionOf(Settlement s) => Provinces.RegionOf(Provinces.Of(s));

        public static IEnumerable<Settlement> In(string region) =>
            Find.WorldObjects.Settlements.Where(s => !s.Destroyed && s.Faction != null && RegionOf(s) == region);

        /// <summary>The goal this people works on now: the first region on its list it does not yet mostly hold.</summary>
        public static string Current(AIState st)
        {
            Ensure(st);
            if (st.goals == null) return null;
            foreach (var g in st.goals)
            {
                var towns = In(g).ToList();
                if (towns.Count == 0) continue;
                if (towns.Count(s => s.Faction == st.faction) < towns.Count * 0.6f) return g;
            }
            return null;
        }

        /// <summary>Once a turn: go to war with whoever holds the goal, if not at war already.</summary>
        public static void Pursue(WorldComponent_Campaign c, AIState st, List<string> report)
        {
            var f = st.faction;
            var goal = Current(st);
            if (goal == null) return;
            var holders = In(goal).Where(s => s.Faction != f).GroupBy(s => s.Faction).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
            if (holders.Count == 0 || holders.Any(h => h.HostileTo(f))) return;
            var target = holders[0];
            if (IsRoman(f) && IsRoman(target)) return;          // the two empires do not fight each other
            if (!CampaignAI.AllArmies.Any(a => a.Faction == f)) return;
            if (!Rand.Chance(0.12f)) return;
            if (target == c.ruled)
            {
                var t = Diplomacy.T(f);
                if (t.alliance || t.pact) return;               // a treaty holds them back
                t.trade = false; t.tributeToThem = t.tributeToUs = 0; t.warSince = c.turn;
                WorldComponent_Campaign.DeclareWar(f, target);
                Find.LetterStack.ReceiveLetter("War: the " + f.Name, $"The {f.Name} want {goal} and declare war on you.", LetterDefOf.ThreatBig);
            }
            else
            {
                WorldComponent_Campaign.DeclareWar(f, target);
                report.Add($"The {f.Name} march on {goal} and declare war on the {target.Name}.");
            }
        }

        /// <summary>How much more a city is worth to this people because it lies in its goal.</summary>
        public static float Pull(AIState st, Settlement s)
        {
            var goal = Current(st);
            return goal != null && RegionOf(s) == goal ? 0.3f : 1f;
        }
    }
}
