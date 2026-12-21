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
            { "LR_Saxons", new[] { new[] { "Britannia" }, new[] { "Gallia" }, new[] { "Gallia", "Raetia" } } },
            { "LR_Franks", new[] { new[] { "Gallia" }, new[] { "Gallia", "Raetia" }, new[] { "Aquitania" } } },
            { "LR_Visigoths", new[] { new[] { "Moesia", "Thracia" }, new[] { "Macedonia", "Achaea" }, new[] { "Italia" }, new[] { "Aquitania" }, new[] { "Hispania" } } },
            { "LR_Ostrogoths", new[] { new[] { "Pannonia" }, new[] { "Dalmatia", "Moesia" }, new[] { "Italia" } } },
            { "LR_Vandals", new[] { new[] { "Pannonia", "Dalmatia" }, new[] { "Moesia", "Macedonia", "Thracia" }, new[] { "Africa" }, new[] { "Mauretania" } } },
            { "LR_Huns", new[] { new[] { "Pannonia", "Dacia" }, new[] { "Moesia", "Thracia" }, new[] { "Gallia", "Italia" } } },
            { "LR_Sassanids", new[] { new[] { "Armenia" }, new[] { "Mesopotamia", "Syria" }, new[] { "Cappadocia", "Syria" }, new[] { "Palaestina", "Aegyptus" } } },
            { "LR_EasternEmpire", new[] { new[] { "Thracia", "Moesia" }, new[] { "Armenia" }, new[] { "Africa" }, new[] { "Italia" } } },
            { "LR_WesternEmpire", new[] { new[] { "Italia" }, new[] { "Gallia", "Raetia" }, new[] { "Hispania", "Britannia" }, new[] { "Africa" } } },
        };

        public static bool IsRoman(Faction f) => f?.def.defName == "LR_WesternEmpire" || f?.def.defName == "LR_EasternEmpire";

        /// <summary>Whether f may make war on g at all: already at war, or free to declare it. The two empires never fight
        /// each other, allies do not turn on each other, and a treaty with the player holds.</summary>
        public static bool CanFight(Faction f, Faction g)
        {
            if (f == null || g == null || f == g) return false;
            if (f.HostileTo(g)) return true;
            if (IsRoman(f) && IsRoman(g)) return false;
            if (f.RelationKindWith(g) == FactionRelationKind.Ally) return false;
            var c = WorldComponent_Campaign.Get;
            if (c != null && g == c.ruled) { var t = Diplomacy.T(f); if (t.alliance || t.pact) return false; }
            if (c != null && f == c.ruled) { var t = Diplomacy.T(g); if (t.alliance || t.pact) return false; }
            return true;
        }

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
            int from = Origin(st.faction);
            foreach (var g in st.goals)
            {
                var towns = In(g).ToList();
                if (towns.Count == 0) continue;
                if (from >= 0 && !towns.Any(s => Pathing.SameLand(from, s.Tile.tileId))) continue;   // over the sea: out of reach for now
                if (towns.Count(s => s.Faction == st.faction) >= towns.Count * 0.6f) continue;
                // held by friends it will not fight (for the East: the West's lands): not a goal while that lasts
                if (!towns.Any(s => s.Faction != st.faction && CanFight(st.faction, s.Faction))) continue;
                return g;
            }
            return Frontier(st.faction, from);
        }

        /// <summary>Where a people stands: its first town, or its first army.</summary>
        private static int Origin(Faction f)
        {
            var t = Find.WorldObjects.Settlements.FirstOrDefault(s => s.Faction == f && !s.Destroyed);
            if (t != null) return t.Tile.tileId;
            var a = CampaignAI.AllArmies.FirstOrDefault(x => x.Faction == f);
            return a != null ? a.At : -1;
        }

        private static readonly Dictionary<int, (int turn, string region)> frontier = new Dictionary<int, (int, string)>();

        /// <summary>With its aims achieved (or out of reach), a people turns on the nearest foreign land it can walk to:
        /// Rome on the barbarians at its borders, the barbarians on whatever lies next to them.</summary>
        private static string Frontier(Faction f, int from)
        {
            if (f == null || from < 0) return null;
            int turn = WorldComponent_Campaign.Get?.turn ?? 0;
            if (frontier.TryGetValue(f.loadID, out var cached) && cached.turn == turn) return cached.region;
            var mine = Find.WorldObjects.Settlements.Where(s => s.Faction == f && !s.Destroyed).Select(s => s.Tile.tileId).ToList();
            if (mine.Count == 0) mine.Add(from);
            var layer = Find.WorldGrid.Surface;
            string best = null; float bd = float.MaxValue;
            foreach (var s in Find.WorldObjects.Settlements)
            {
                if (s.Destroyed || s.Faction == null || s.Faction == f || s.Faction.IsPlayer || s.Faction.Hidden) continue;
                if (!CanFight(f, s.Faction)) continue;
                int t = s.Tile.tileId;
                if (!Pathing.SameLand(from, t)) continue;
                var p = layer.GetTileCenter(t);
                float d = mine.Min(m => (layer.GetTileCenter(m) - p).sqrMagnitude);
                if (d < bd) { var r = RegionOf(s); if (r != null) { bd = d; best = r; } }
            }
            frontier[f.loadID] = (turn, best);
            return best;
        }

        /// <summary>Once a turn: go to war with whoever holds the goal, if not at war already.</summary>
        public static void Pursue(WorldComponent_Campaign c, AIState st, List<string> report)
        {
            var f = st.faction;
            var goal = Current(st);
            if (goal == null) return;
            var holders = In(goal).Where(s => s.Faction != f && CanFight(f, s.Faction)).GroupBy(s => s.Faction).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
            if (holders.Count == 0 || holders.Any(h => h.HostileTo(f))) return;
            var target = holders[0];
            if (IsRoman(f) && IsRoman(target)) return;          // the two empires do not fight each other
            if (!CampaignAI.AllArmies.Any(a => a.Faction == f)) return;
            if (!Rand.Chance(0.3f)) return;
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
