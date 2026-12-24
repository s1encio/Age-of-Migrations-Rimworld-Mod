using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace AgeOfMigrations
{
    /// <summary>The buildings of a town held by a people of the AI: the same buildings your provinces have, built over the
    /// turns from that people's gold.</summary>
    public class AITown : IExposable
    {
        public Settlement settlement;
        public int level = 3;
        public List<ProvinceBuildingDef> slots = new List<ProvinceBuildingDef>();
        public ProvinceBuildingDef building;       // under construction
        public int buildSlot = -1, turnsLeft;
        public float damage;                       // wrecked in a sack: the buildings give less, repaired a tenth a turn
        private float Whole => 1f - Mathf.Clamp01(damage);

        public int SlotCount => Mathf.Clamp(level, 1, Holding.MaxLevel);
        public IEnumerable<ProvinceBuildingDef> Built => slots.Take(SlotCount).Where(b => b != null);
        public int Defense => Mathf.RoundToInt(Built.Sum(b => b.defense) * Whole);
        public int Gold => Mathf.RoundToInt(Built.Sum(b => b.gold) * Whole);
        public int Granaries => Built.Count(b => b.chain == "Granary");
        public int BarracksTier => Built.Where(b => b.chain == "Barracks").Select(b => b.tier).DefaultIfEmpty(0).Max();
        public bool HasWalls => Built.Any(b => b.chain == "Walls");

        public void EnsureSlots() { while (slots.Count < SlotCount) slots.Add(null); }

        public void ExposeData()
        {
            Scribe_References.Look(ref settlement, "settlement");
            Scribe_Values.Look(ref level, "level", 3);
            Scribe_Collections.Look(ref slots, "slots", LookMode.Def);
            Scribe_Defs.Look(ref building, "building");
            Scribe_Values.Look(ref buildSlot, "buildSlot", -1);
            Scribe_Values.Look(ref turnsLeft, "turnsLeft");
            Scribe_Values.Look(ref damage, "damage");
            if (Scribe.mode == LoadSaveMode.PostLoadInit && slots == null) slots = new List<ProvinceBuildingDef>();
        }
    }

    /// <summary>
    /// How the AI builds. Every turn, after its armies are seen to, a people spends part of what is left on its towns:
    /// never so much that it could not raise an army when it needs one. What it builds depends on the town:
    /// on the border walls, barracks and granaries; deep in its lands markets, workshops and farms; the capital a bit of
    /// everything; a camp barracks and farms. Better buildings come as the age goes on.
    /// </summary>
    public static class AITowns
    {
        public static AITown Of(WorldComponent_Campaign c, Settlement s, bool create = true)
        {
            if (c == null || s == null || s.Destroyed || s.Faction == null || (s.Faction == c.ruled && !c.spectator)) return null;
            var t = c.aiTowns.FirstOrDefault(x => x.settlement == s);
            if (t != null || !create) return t;
            t = Start(s);
            c.aiTowns.Add(t);
            return t;
        }

        /// <summary>A town as it stands when first looked at: built up like the towns you start with.</summary>
        private static AITown Start(Settlement s)
        {
            bool capital = GameComponent_RomanCapitals.IsCapital(s, out _);
            bool camp = !capital && SettlementKinds.TryGet(s, out bool cp, out _) && cp;
            uint hash = unchecked((uint)s.ID * 2654435761u);
            int level = capital ? 5 : camp ? 2 : ((hash >> 7) % 4 == 0 ? 4 : 3);
            var h = new Holding { settlement = s, level = level };
            h.EnsureSlots();
            if (!camp && Provinces.Civilised(s)) WorldComponent_Campaign.StarterBuildings(h, capital, hash);
            var t = new AITown { settlement = s, level = level, slots = h.slots.ToList() };
            t.EnsureSlots();
            return t;
        }

        /// <summary>One of your provinces lost to the AI keeps what you built in it.</summary>
        public static void FromHolding(WorldComponent_Campaign c, Holding h)
        {
            if (h?.settlement == null || h.settlement.Destroyed) return;
            c.aiTowns.RemoveAll(x => x.settlement == h.settlement);
            var t = new AITown { settlement = h.settlement, level = Mathf.Max(1, h.level), slots = h.slots.ToList() };
            t.EnsureSlots();
            c.aiTowns.Add(t);
        }

        public static int GoldOf(WorldComponent_Campaign c, Faction f) =>
            CampaignAI.SettlementsOf(f).Sum(s => Of(c, s)?.Gold ?? 0);

        public static int BarracksOf(WorldComponent_Campaign c, Faction f) =>
            CampaignAI.SettlementsOf(f).Sum(s => Of(c, s)?.BarracksTier ?? 0);

        /// <summary>Building in progress goes on; then, with the gold to spare, new buildings are begun.</summary>
        public static void Turn(WorldComponent_Campaign c, Faction f, AIState st, List<Settlement> towns, bool atWar, int armies, int cap)
        {
            c.aiTowns.RemoveAll(x => x.settlement == null || x.settlement.Destroyed);
            var mine = towns.Select(s => Of(c, s)).Where(t => t != null).ToList();
            foreach (var t in mine) if (t.damage > 0f) t.damage = Mathf.Max(0f, t.damage - 0.1f);
            // 1. the builders work
            foreach (var t in mine.Where(x => x.building != null))
            {
                if (--t.turnsLeft > 0) continue;
                t.EnsureSlots();
                if (t.buildSlot >= 0 && t.buildSlot < t.slots.Count) t.slots[t.buildSlot] = t.building;
                t.building = null; t.buildSlot = -1;
            }

            // 2. what can be spent: an army comes first when the people needs one
            bool needArmy = armies < cap;
            int reserve = needArmy ? (atWar ? 1100 : 700) : atWar ? 500 : 300;
            int spend = st.gold - reserve;
            if (spend <= 0) return;
            spend = Mathf.Min(spend, Mathf.RoundToInt(st.gold * (atWar ? 0.35f : 0.55f)));
            int works = Mathf.Clamp(1 + towns.Count / 8, 1, 3) - mine.Count(x => x.building != null) / 2;
            int turn = c.turn;
            var foes = Find.WorldObjects.Settlements.Where(s => s.Faction != null && s.Faction != f && s.Faction.HostileTo(f)).Select(s => s.Tile.tileId).ToList();
            var foeArmies = CampaignAI.AllArmies.Where(a => a.Faction != f && a.Faction.HostileTo(f)).Select(a => a.At).ToList();
            bool barbarian = WorldComponent_Campaign.CultureOf(f.def) == "Barbarian";

            for (int k = 0; k < works && spend > 0; k++)
            {
                AITown bestTown = null; ProvinceBuildingDef bestDef = null; int bestSlot = -1; float bestScore = 0f;
                foreach (var t in mine)
                {
                    if (t.building != null) continue;
                    t.EnsureSlots();
                    int here = t.settlement.Tile.tileId;
                    bool border = foes.Any(x => Find.WorldGrid.ApproxDistanceInTiles(t.settlement.Tile, new PlanetTile(x, t.settlement.Tile.Layer)) < 14f)
                               || foeArmies.Any(x => Find.WorldGrid.ApproxDistanceInTiles(t.settlement.Tile, new PlanetTile(x, t.settlement.Tile.Layer)) < 10f);
                    bool capital = GameComponent_RomanCapitals.IsCapital(t.settlement, out _);
                    bool camp = !capital && SettlementKinds.TryGet(t.settlement, out bool cp, out _) && cp;
                    foreach (var (def, slot) in Options(t, turn))
                    {
                        if (def.cost > spend) continue;
                        float w = Weight(def.chain, border, capital, camp, barbarian, atWar);
                        if (w <= 0f) continue;
                        if (def.tier > 1) w *= 0.85f;                          // something new is worth a little more than a better one
                        float score = w / Mathf.Max(0.5f, def.cost / 500f);
                        if (score > bestScore) { bestScore = score; bestTown = t; bestDef = def; bestSlot = slot; }
                    }
                }
                if (bestTown == null) break;
                bestTown.building = bestDef; bestTown.buildSlot = bestSlot; bestTown.turnsLeft = Mathf.Max(1, bestDef.turns);
                st.gold -= bestDef.cost; spend -= bestDef.cost;
            }
        }

        /// <summary>What a town could build next: a new building in a free slot, or the next tier of one it has.</summary>
        private static IEnumerable<(ProvinceBuildingDef, int)> Options(AITown t, int turn)
        {
            int maxTier = turn >= 25 ? 3 : turn >= 10 ? 2 : 1;           // the AI's learning grows with the age
            var all = DefDatabase<ProvinceBuildingDef>.AllDefsListForReading;
            int free = t.slots.Take(t.SlotCount).ToList().FindIndex(x => x == null);
            if (free >= 0)
                foreach (var d in all.Where(d => d.tier == 1 && d.minLevel <= t.level && d.chain != "Library" && !t.Built.Any(b => b.chain == d.chain)))
                    yield return (d, free);
            for (int i = 0; i < t.SlotCount && i < t.slots.Count; i++)
            {
                var next = t.slots[i]?.Next;
                if (next != null && next.tier <= maxTier && next.minLevel <= t.level) yield return (next, i);
            }
        }

        private static float Weight(string chain, bool border, bool capital, bool camp, bool barbarian, bool atWar)
        {
            switch (chain)
            {
                case "Walls": return border ? (atWar ? 3.2f : 2.4f) : capital ? 1.6f : camp ? 1.2f : 0.4f;
                case "Barracks": return border ? 2.0f : capital ? 1.8f : camp ? 2.2f : barbarian ? 1.2f : 0.7f;
                case "Granary": return border ? 1.6f : 0.6f;
                case "Market": return border ? 0.9f : capital ? 2.6f : camp ? 0.5f : 2.4f;
                case "Workshops": return border ? 0.7f : capital ? 1.9f : camp ? 0.4f : 2.0f;
                case "Farms": return camp ? 1.6f : border ? 0.8f : 1.7f;
                case "Temple": return border ? 0.4f : 1.0f;
                default: return 0f;
            }
        }
    }
}
