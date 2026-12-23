using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace AgeOfMigrations
{
    /// <summary>What the campaign remembers about one of the other peoples.</summary>
    public class AIState : IExposable
    {
        public Faction faction;
        public int gold = 800;
        public int lastRecruit = -99;
        public List<string> goals;          // the regions this people wants, in order (see AIGoals)
        public List<CampaignTechDef> known = new List<CampaignTechDef>();   // its research (see Techs)
        public CampaignTechDef researching;
        public int researchProgress;
        public void ExposeData()
        {
            Scribe_Collections.Look(ref known, "known", LookMode.Def);
            Scribe_Defs.Look(ref researching, "researching");
            Scribe_Values.Look(ref researchProgress, "researchProgress");
            if (Scribe.mode == LoadSaveMode.PostLoadInit && known == null) known = new List<CampaignTechDef>();
            Scribe_Collections.Look(ref goals, "goals", LookMode.Value);
            Scribe_References.Look(ref faction, "faction");
            Scribe_Values.Look(ref gold, "gold", 800);
            Scribe_Values.Look(ref lastRecruit, "lastRecruit", -99);
        }
    }

    /// <summary>
    /// The other peoples on the campaign map. At the end of each of your turns every one of them collects its gold,
    /// raises armies in its cities, and sends them out: against the enemy city it can most likely take, against enemy
    /// armies that come into its lands, or home to refill when they have bled too much. Armies that meet an enemy on the
    /// road fight a battle; cities are stormed or hold. Peoples make war on one another and peace again.
    /// </summary>
    public static class CampaignAI
    {
        public static IEnumerable<WorldObject_Army> AllArmies =>
            Find.WorldObjects.AllWorldObjects.OfType<WorldObject_Army>().Where(a => !a.Destroyed && a.Faction != null);

        public static IEnumerable<Settlement> SettlementsOf(Faction f) => Find.WorldObjects.Settlements.Where(s => s.Faction == f && !s.Destroyed);

        internal static AIState State(WorldComponent_Campaign c, Faction f)
        {
            var st = c.ai.FirstOrDefault(x => x.faction == f);
            if (st == null) { st = new AIState { faction = f }; c.ai.Add(st); }
            return st;
        }

        private static float Dist(int a, int b)
        {
            var l = Find.WorldGrid.Surface;
            return (l.GetTileCenter(a) - l.GetTileCenter(b)).magnitude / l.AverageTileSize;
        }

        /// <summary>The strength that holds a settlement: its walls, and for your own towns your garrison too.</summary>
        public static float Defence(WorldComponent_Campaign c, Settlement s)
        {
            float d = WorldComponent_Campaign.DefenseOf(s);
            var h = s.Faction == c.ruled ? c.HoldingOf(s) : null;
            if (h != null) d += h.Defense * 60f + h.garrison.Sum(u => u.Strength);
            else d += (AITowns.Of(c, s)?.Defense ?? 0) * 60f;      // the walls and barracks the AI has built
            return d * Siege.Hunger(c, s);      // a starving town has fewer men to man its walls
        }

        // ---------------------------------------------------------------- at the start of a campaign
        public static void Init(WorldComponent_Campaign c)
        {
            foreach (var f in Diplomacy.Others(c).ToList())
            {
                var st = State(c, f);
                var towns = SettlementsOf(f).ToList();
                int armies = towns.Count >= 30 ? 3 : towns.Count >= 10 ? 2 : towns.Count >= 3 ? 1 : 0;
                for (int i = 0; i < armies; i++)
                {
                    var home = towns.OrderByDescending(s => GameComponent_RomanCapitals.IsCapital(s, out _) ? 1 : 0).Skip(i * Mathf.Max(1, towns.Count / armies)).FirstOrDefault() ?? towns[0];
                    Raise(c, f, home, 6 + i % 3);
                }
                st.gold = 600 + towns.Count * 20;
            }
        }

        internal static WorldObject_Army Raise(WorldComponent_Campaign c, Faction f, Settlement home, int battalions)
        {
            var pool = c.UnitsFor(f).Where(u => u.requiresTech.NullOrEmpty() || u.barracksTier <= 1).ToList();
            if (pool.Count == 0) pool = c.UnitsFor(f).ToList();
            if (pool.Count == 0) return null;
            var def = DefDatabase<WorldObjectDef>.GetNamed("LR_Army");
            var a = (WorldObject_Army)WorldObjectMaker.MakeWorldObject(def);
            a.SetFaction(f);
            a.Tile = home.Tile; a.at = home.Tile.tileId;
            a.name = $"Army of {home.Name}";
            // a balanced host: mostly line infantry, some missiles, some horse
            for (int i = 0; i < Mathf.Min(battalions, WorldObject_Army.MaxUnits); i++)
            {
                int role = i % 5 == 3 ? 1 : i % 5 == 4 ? 3 : i == 0 ? 4 : 2;
                var u = pool.FirstOrDefault(x => ArmyPanel.Role(x) == role) ?? pool.RandomElement();
                a.units.Add(new ArmyUnit { def = u, men = u.men });
            }
            Find.WorldObjects.Add(a);
            return a;
        }

        // ---------------------------------------------------------------- every turn
        public static void Turn(WorldComponent_Campaign c, List<string> report)
        {
            if (Admin.On && Admin.freezeAI) return;   // admin: the others stand still
            foreach (var f in TurnBegin(c, report)) FactionMoves(c, f);
        }

        /// <summary>The start of the others' turns: gold, new armies, aims and wars. Returns the peoples in the order they move.</summary>
        public static List<Faction> TurnBegin(WorldComponent_Campaign c, List<string> report)
        {
            if (c.ai.Count == 0) Init(c);     // a campaign begun before the AI existed
            var others = Diplomacy.Others(c).ToList();
            c.ai.RemoveAll(x => x.faction == null || x.faction.defeated);
            // gold and new armies
            foreach (var f in others)
            {
                var st = State(c, f);
                var towns = SettlementsOf(f).ToList();
                NomadHordes.AITurn(c, f, st);                  // a people on the move: its hordes fill and grow
                try { Techs.AITurn(c, st, Mathf.Max(1, towns.Count), f.HostileTo(c.ruled) || others.Any(o => o != f && o.HostileTo(f))); }
                catch (Exception e) { Log.ErrorOnce("[Age of Migrations] AI research: " + e.Message, 77604); }
                if (towns.Count == 0) continue;
                var mine = AllArmies.Where(a => a.Faction == f).ToList();
                // its research works for it as yours does for you: more gold, cheaper armies
                st.gold += Mathf.RoundToInt((80 + towns.Count * 45 + (towns.Any(s => GameComponent_RomanCapitals.IsCapital(s, out _)) ? 100 : 0)
                         + AITowns.GoldOf(c, f) * 0.6f) * (1f + Techs.Gold(f)))              // markets, workshops, farms
                         - Mathf.RoundToInt(mine.Sum(a => a.units.Count) * 3 * Mathf.Max(0.5f, 1f + Techs.Upkeep(f)));
                int barracks = AITowns.BarracksOf(c, f);
                // how many armies a people can keep in the field: more with more towns and barracks, more in war
                bool atWar = others.Any(o => o != f && o.HostileTo(f)) || f.HostileTo(c.ruled);
                bool warlike = !(f.def.defName == "LR_WesternEmpire" || f.def.defName == "LR_EasternEmpire" || f.def.defName == "LR_Sassanids");
                // no limit on armies: gold and upkeep are the only bounds. 'want' is how many it aims to keep in peacetime,
                // so that it spends on its towns rather than on ever more armies when all is quiet
                int want = 3 + towns.Count / 3 + barracks / 3;
                // first, the armies already in the field are brought up to strength: new battalions join those near home
                foreach (var a in mine.Where(x => x.units.Count < WorldObject_Army.MaxUnits && x.siegeOf == null).OrderBy(x => x.units.Count))
                {
                    if (st.gold < 350) break;
                    if (!towns.Any(t => Dist(t.Tile.tileId, a.At) < 8f)) continue;     // only within reach of its own towns
                    int add = Mathf.Min(WorldObject_Army.MaxUnits - a.units.Count, Mathf.Max(1, (st.gold - 250) / 110), 3);
                    var pool = c.UnitsFor(f).Where(u => u.requiresTech.NullOrEmpty() || u.barracksTier <= 1 + barracks / 4).ToList();
                    if (pool.Count == 0) break;
                    for (int i = 0; i < add; i++)
                    {
                        int role = a.units.Count(u => ArmyPanel.Role(u.def) == 2) < a.units.Count / 2 ? 2 : Rand.Element(1, 2, 3);
                        var u = pool.Where(x => ArmyPanel.Role(x) == role).RandomElementWithFallback(pool.RandomElement());
                        a.units.Add(new ArmyUnit { def = u, men = u.men });
                        st.gold -= 100;
                    }
                }
                if (st.gold >= 400 && c.turn - st.lastRecruit >= 1 && (atWar || mine.Count < want || (warlike && st.gold >= 900)))
                {
                    // raise it where it is needed: the town nearest an enemy
                    var goal = AIGoals.Current(st);
                    var enemies = goal != null ? AIGoals.In(goal).Where(s => s.Faction != f).ToList() : new List<Settlement>();
                    if (enemies.Count == 0) enemies = Find.WorldObjects.Settlements.Where(s => s.Faction != null && s.Faction != f && s.Faction.HostileTo(f)).ToList();
                    var home = enemies.Count > 0 ? towns.OrderBy(t => enemies.Min(e => Dist(t.Tile.tileId, e.Tile.tileId))).First() : towns.RandomElement();
                    int n = Mathf.Clamp(st.gold / 110, 4, WorldObject_Army.MaxUnits);
                    var raised = Raise(c, f, home, n);
                    if (raised != null)
                    {
                        st.gold -= n * 90; st.lastRecruit = c.turn;
                        if (c.spectator || f.HostileTo(c.ruled))
                            Messages.Message($"The {f.Name} raise a new army at {home.Name}.", raised, MessageTypeDefOf.NeutralEvent, false);
                    }
                }
                try { AITowns.Turn(c, f, st, towns, atWar, AllArmies.Count(a => a.Faction == f), atWar ? int.MaxValue : want); }
                catch (Exception e) { Log.ErrorOnce("[Age of Migrations] AI building: " + e, 77603); }
                if (st.gold < -500) { var weakest = mine.OrderBy(a => a.Strength).FirstOrDefault(); if (weakest != null) { weakest.Destroy(); st.gold += 300; } }
            }
            // each people pursues its aims: war on whoever holds what it wants
            foreach (var f in others)
                try { AIGoals.Pursue(c, State(c, f), report); } catch (Exception e) { Log.ErrorOnce("[Age of Migrations] AI goals: " + e, 77602); }
            Wars(c, others, report);
            // the great powers move first, then the others
            return others.OrderByDescending(f => SettlementsOf(f).Count()).ToList();
        }

        /// <summary>One people's turn: its armies refill, then each chooses where to go.</summary>
        public static void FactionMoves(WorldComponent_Campaign c, Faction f)
        {
            if (Admin.On && Admin.freezeAI) return;
            foreach (var a in AllArmies.Where(x => x.Faction == f).ToList())
            {
                if (a.Destroyed) continue;          // merged into another army this turn
                a.movesLeft = a.Speed;
                float refill = a.stance == ArmyStance.Encamped ? 0.25f : Territory.OwnerOf(a.AtTile) == a.Faction ? 0.15f : 0f;
                if (refill > 0f)
                    foreach (var u in a.units) if (u.men < u.def.men) u.men = Mathf.Min(u.def.men, u.men + Mathf.Max(1, Mathf.CeilToInt(u.def.men * refill)));
                try { Decide(c, a); } catch (Exception e) { Log.ErrorOnce("[Age of Migrations] AI army: " + e, 77601); }
            }
        }

        private static void Decide(WorldComponent_Campaign c, WorldObject_Army a)
        {
            var f = a.Faction;
            int here = a.At;
            // laying a siege: build what is needed, assault when the odds are good, give up when hopeless
            if (a.siegeOf != null)
            {
                float odds = Siege.Power(c, a) / Siege.Defence(c, a);
                if (Siege.CanAnnex(c, a)) { Siege.Annex(c, a); return; }
                // a relieving army close by and stronger than the besiegers: give up the siege and meet it or fall back
                var relief = AllArmies.Where(o => o.Faction != f && o.Faction.HostileTo(f) && o.siegeOf == null && Dist(here, o.At) < 6f).OrderBy(o => Dist(here, o.At)).FirstOrDefault();
                if (relief != null && relief.Strength > a.Strength * 1.2f) { Siege.Lift(a); }
                else
                {
                    if (a.rams + a.buildRams < Siege.MaxRams) a.buildRams = Siege.MaxRams - a.rams;
                    else if (a.onagers + a.buildOnagers < Siege.MaxOnagers && a.siegeTurns >= 1) a.buildOnagers++;
                    // storm when the odds are good; otherwise let hunger do the work
                    if (Siege.CanAssault(c, a, out _) && (odds >= 1.25f || (Siege.SuppliesLeft(c, a) <= 0 && odds >= 0.9f))) { Siege.Assault(c, a); return; }
                    return;
                }
            }
            float full = a.units.Sum(u => u.def.men * u.def.strength * 10f);
            bool bled = a.Strength < full * 0.45f;
            var home = SettlementsOf(f).OrderBy(s => Dist(here, s.Tile.tileId)).FirstOrDefault();
            bool foesNear = AllArmies.Any(o => o.Faction != f && o.Faction.HostileTo(f) && Dist(here, o.At) < 8f);
            // in camp: stay until the battalions are filled again, unless the enemy comes near
            if (a.stance == ArmyStance.Encamped)
            {
                if (a.Strength < full * 0.85f && !foesNear) return;
                a.SetStance(ArmyStance.Normal); a.movesLeft = a.Speed;
            }
            if (bled)
            {
                // far from home, make camp; near home, go back
                if (home == null || Dist(here, home.Tile.tileId) > 8f) { if (!foesNear) { a.SetStance(ArmyStance.Encamped); return; } }
                else { if (home.Tile.tileId != here) Go(a, home.Tile.tileId); return; }
            }
            if (a.stance == ArmyStance.ForcedMarch) a.SetStance(ArmyStance.Normal);   // chosen again below, for a long road
            // enemy armies in or near its lands, that it can beat
            if (a.lostTurn >= c.turn - 1)
            {
                // beaten: it falls back to gather itself, but not past the enemy that beat it; with no safe road it makes camp
                if (home != null && home.Tile.tileId != here && Go(a, home.Tile.tileId)
                    && !a.path.Any(t => AllArmies.Any(o => o.Faction != f && o.Faction.HostileTo(f) && Dist(t, o.At) < 2.5f))) return;
                a.path.Clear(); a.destination = -1;
                if (!foesNear || Dist(here, AllArmies.Where(o => o.Faction != f && o.Faction.HostileTo(f)).Select(o => o.At).DefaultIfEmpty(here).OrderBy(t => Dist(here, t)).First()) > 2.5f)
                    a.SetStance(ArmyStance.Encamped);
                return;
            }
            // two weak armies of the people close together join into one
            if (a.units.Count < WorldObject_Army.MaxUnits)
            {
                var mate = AllArmies.FirstOrDefault(o => o != a && o.Faction == f && !o.Destroyed && o.siegeOf == null && Dist(here, o.At) < 1.6f
                                                        && a.units.Count + o.units.Count <= WorldObject_Army.MaxUnits && o.foughtTurn < c.turn);
                if (mate != null)
                {
                    a.units.AddRange(mate.units); mate.units.Clear(); mate.Destroy();
                    return;
                }
            }
            // a town of the people under siege nearby: march to raise the siege, if strong enough
            var besieger = AllArmies.Where(o => o.siegeOf != null && o.siegeOf.Faction == f && o.Faction.HostileTo(f) && Dist(here, o.At) < 30f
                                                && a.Strength >= o.Strength * 0.8f)
                                    .OrderBy(o => Dist(here, o.At)).FirstOrDefault();
            if (besieger != null && Go(a, besieger.At)) { a.SetStance(Dist(here, besieger.At) > 12f && !foesNear ? ArmyStance.ForcedMarch : ArmyStance.Normal); return; }
            // the nearest thing worth striking: an enemy army it can stand up to, or an enemy town it can take.
            // Whichever is closer it goes for; a town in the people's goal counts as a little closer than it is.
            var hunt = AllArmies.Where(o => o.Faction != f && o.Faction.HostileTo(f) && o.foughtTurn < c.turn && Dist(here, o.At) < 16f
                                            && a.Strength >= o.Strength * (o.siegeOf != null ? 0.75f : 0.9f))
                                .OrderBy(o => Dist(here, o.At)).FirstOrDefault();
            var st = State(c, f);
            var goal = AIGoals.Current(st);
            var targets = Find.WorldObjects.Settlements.Where(s => s.Faction != null && s.Faction != f && s.Faction.HostileTo(f) && !s.Destroyed)
                .Select(s => (s, d: Dist(here, s.Tile.tileId), inGoal: goal != null && AIGoals.RegionOf(s) == goal)).Where(x => x.d < (x.inGoal ? 70f : 28f))
                .Select(x => (x.s, x.d, x.inGoal, odds: a.Strength / Mathf.Max(1f, Defence(c, x.s)
                        + AllArmies.Where(o => o.Faction == x.s.Faction && Dist(x.s.Tile.tileId, o.At) < 4f).Sum(o => o.Strength) * 0.8f)))
                .Where(x => x.odds > (x.inGoal ? 0.45f : 0.8f))
                .OrderBy(x => x.d * (x.inGoal ? 0.75f : 1f)).Take(3).ToList();
            float armyD = hunt != null ? Dist(here, hunt.At) : float.MaxValue;
            float townD = targets.Count > 0 ? targets[0].d * (targets[0].inGoal ? 0.75f : 1f) : float.MaxValue;
            if (hunt != null && armyD <= townD && Go(a, hunt.At))
            {
                a.SetStance(armyD > 14f && !foesNear ? ArmyStance.ForcedMarch : ArmyStance.Normal);
                return;
            }
            foreach (var t in targets)
                if (Go(a, t.s.Tile.tileId))
                {
                    // a long road with no enemy near: forced march; close to the target: normal, to be able to attack
                    a.SetStance(t.d > 14f && !foesNear ? ArmyStance.ForcedMarch : ArmyStance.Normal);
                    return;
                }
            if (hunt != null && Go(a, hunt.At)) return;
            if (a.stance == ArmyStance.ForcedMarch) a.SetStance(ArmyStance.Normal);
            // the frontier with an enemy in arms: one army in two stands guard in the town nearest the threat
            // before any go off after far aims, so a border is never left bare
            var threats = AllArmies.Where(o => o.Faction != f && o.Faction.HostileTo(f) && o.siegeOf == null).ToList();
            var mineTowns = SettlementsOf(f).ToList();
            if (threats.Count > 0 && mineTowns.Count > 0)
            {
                var exposed = mineTowns.Select(s => (s, d: threats.Min(o => Dist(s.Tile.tileId, o.At)))).Where(x => x.d < 18f).OrderBy(x => x.d).Take(3).ToList();
                if (exposed.Count > 0)
                {
                    var mineArmies = AllArmies.Where(o => o.Faction == f).OrderBy(o => o.ID).ToList();
                    int idx = mineArmies.IndexOf(a);
                    if (idx % 2 == 0)
                    {
                        var post = exposed[(idx / 2) % exposed.Count].s;
                        if (Dist(here, post.Tile.tileId) > 1.5f) Go(a, post.Tile.tileId);
                        return;
                    }
                }
            }
            // nothing to strike yet: march towards what the people wants, and wait a little short of it
            if (goal != null)
            {
                var aim = AIGoals.In(goal).Where(s => s.Faction != f && AIGoals.CanFight(f, s.Faction)).OrderBy(s => Dist(here, s.Tile.tileId)).FirstOrDefault();
                if (aim != null && aim.Faction.HostileTo(f) && Dist(here, aim.Tile.tileId) <= 4f
                    && a.Strength / Mathf.Max(1f, Defence(c, aim)) >= 0.3f && Go(a, aim.Tile.tileId)) return;
                if (aim != null && Dist(here, aim.Tile.tileId) > 4f)
                {
                    var p = Pathing.FindPath(a.At, aim.Tile.tileId);
                    if (p != null && p.Count > 3)
                    {
                        a.path = p.Take(p.Count - 3).ToList(); a.destination = a.path.Last();
                        if (p.Count > 20 && !foesNear) a.SetStance(ArmyStance.ForcedMarch);
                        return;
                    }
                }
            }
            // nothing to do: stand in the nearest own town
            if (home != null && Dist(here, home.Tile.tileId) > 1.5f) Go(a, home.Tile.tileId);
        }

        private static bool Go(WorldObject_Army a, int tile)
        {
            if (a.destination == tile && a.path.Count > 0) return true;
            var p = Pathing.FindPath(a.At, tile);
            if (p == null || p.Count == 0) return false;
            a.path = p; a.destination = tile;
            return true;
        }

        // ---------------------------------------------------------------- war and peace among the others
        private static void Wars(WorldComponent_Campaign c, List<Faction> others, List<string> report)
        {
            foreach (var f in others)
                foreach (var g in others)
                {
                    if (f.loadID >= g.loadID) continue;
                    bool war = f.HostileTo(g);
                    if (!war && !AIGoals.CanFight(f, g)) continue;       // the two empires, and allies, keep the peace
                    bool near = SettlementsOf(f).Any(s => SettlementsOf(g).Any(t => Dist(s.Tile.tileId, t.Tile.tileId) < 12f));
                    if (!war && near && f.GoodwillWith(g) < -30 && Rand.Chance(0.04f))
                    {
                        SetBetween(f, g, FactionRelationKind.Hostile);
                        report.Add($"The {f.Name} and the {g.Name} are at war.");
                    }
                    else if (war && Rand.Chance(near ? 0.03f : 0.12f))
                    {
                        SetBetween(f, g, FactionRelationKind.Neutral);
                        report.Add($"The {f.Name} and the {g.Name} have made peace.");
                    }
                }
        }

        private static void SetBetween(Faction f, Faction g, FactionRelationKind k)
        {
            int target = k == FactionRelationKind.Hostile ? -80 : -20;
            int d = target - f.GoodwillWith(g);
            if (d != 0) f.TryAffectGoodwillWith(g, d, false, false);
            f.SetRelationDirect(g, k, false);
        }

        /// <summary>An army with no men left is gone; a people on the move that has lost its last warriors is scattered, and gone for good too.</summary>
        /// <summary>The beaten army falls back a few tiles, away from the victor and towards its own lands.</summary>
        public static void Retreat(WorldComponent_Campaign c, WorldObject_Army lose, WorldObject_Army win)
        {
            if (lose == null || lose.Destroyed) return;
            lose.lostTurn = c.turn;
            lose.path.Clear(); lose.destination = -1; lose.movesLeft = 0;
            if (lose.stance == ArmyStance.Encamped) lose.SetStance(ArmyStance.Normal);
            // inside its own town: the walls shelter it
            if (Find.WorldObjects.Settlements.Any(s => s.Tile.tileId == lose.At && s.Faction == lose.Faction)) return;
            var layer = Find.WorldGrid.Surface;
            var from = win != null && !win.Destroyed ? layer.GetTileCenter(win.At) : layer.GetTileCenter(lose.At);
            int cur = lose.At;
            var nb = new List<PlanetTile>();
            var visited = new HashSet<int> { cur };
            for (int step = 0; step < 3; step++)
            {
                layer.GetTileNeighbors(cur, nb);
                int best = -1; float bestScore = float.MinValue;
                foreach (var n in nb)
                {
                    int id = n.tileId;
                    if (visited.Contains(id) || !Pathing.Passable(layer, id)) continue;
                    if (AllArmies.Any(o => o != lose && o.At == id && o.Faction != lose.Faction)) continue;
                    if (Find.WorldObjects.Settlements.Any(s => s.Tile.tileId == id && s.Faction != lose.Faction)) continue;
                    float score = (layer.GetTileCenter(id) - from).magnitude / layer.AverageTileSize;
                    if (Territory.OwnerOf(new PlanetTile(id, layer)) == lose.Faction) score += 1.5f;
                    if (score > bestScore) { bestScore = score; best = id; }
                }
                if (best < 0) break;
                visited.Add(best); cur = best;
            }
            if (cur == lose.At) return;
            lose.at = cur; lose.Tile = new PlanetTile(cur, layer);
            lose.animFrom = lose.animTo = -1; lose.animT = 0f;
        }

        public static void Scatter(WorldComponent_Campaign c, WorldObject_Army a)
        {
            if (a == null || a.Destroyed) return;
            if (a.IsHorde)
            {
                string who = a.Label;
                if (a.Faction == c.ruled)
                    Find.LetterStack.ReceiveLetter("Your people scattered", $"{who} has lost its last warriors. The wagons are taken, the families scattered: your people on the move is no more.", LetterDefOf.ThreatBig);
                else Messages.Message($"{who} of the {a.Faction?.Name} has been destroyed and its people scattered.", MessageTypeDefOf.NeutralEvent, false);
            }
            a.Destroy();
        }

        // ---------------------------------------------------------------- battles in the field
        /// <summary>Two armies meet: the stronger (with luck) wins; the loser bleeds and falls back, or is destroyed.</summary>
        public static void Battle(WorldComponent_Campaign c, WorldObject_Army att, WorldObject_Army def, Approach? aa = null, Approach? ad = null,
                                  List<WorldObject_Army> attHelp = null, List<WorldObject_Army> defHelp = null)
        {
            if (aa == null && ad == null && CampaignBattle.InterceptField(c, att, def)) return;   // the player chooses: fight it or auto-resolve
            // every army close enough joins in, on its own side
            if (attHelp == null) attHelp = AutoResolve.Helpers(att.At, att.Faction, def.Faction, new[] { att, def });
            if (defHelp == null) defHelp = AutoResolve.Helpers(def.At, def.Faction, att.Faction, new[] { att, def }.Concat(attHelp));
            var atts = new List<WorldObject_Army> { att }; atts.AddRange(attHelp.Where(x => !x.Destroyed && x.units.Count > 0));
            var defs = new List<WorldObject_Army> { def }; defs.AddRange(defHelp.Where(x => !x.Destroyed && x.units.Count > 0 && !atts.Contains(x)));
            var before = atts.Concat(defs).ToDictionary(x => x, x => x.units.Sum(u => u.men));
            // the sides, weighed by what they field; the AI picks its approach from the balance
            AutoResolve.Field(atts, defs, Approach.Balanced, Approach.Balanced, out _, out _, out float pa0, out float pd0);
            var appA = aa ?? AutoResolve.AIChoice(pa0, pd0, true);
            var appD = ad ?? AutoResolve.AIChoice(pd0, pa0, false);
            AutoResolve.Field(atts, defs, appA, appD, out var A, out var D, out float pa, out float pd);
            var o = AutoResolve.Roll(pa, pd, appA, appD);
            AutoResolve.Losses(o, appA, appD, out float la, out float ld);
            bool attWon = AutoResolve.Won(o);
            foreach (var x in atts) AutoResolve.Bleed(x.units, la * x.LossFactor, attWon, D);
            foreach (var x in defs) AutoResolve.Bleed(x.units, ld * x.LossFactor, !attWon, A);
            foreach (var x in atts.Concat(defs)) foreach (var u in x.units) u.Blooded();      // every survivor is a battle wiser
            var winners = attWon ? atts : defs; var losers = attWon ? defs : atts;
            var oWin = attWon ? o : AutoResolve.Mirror(o);
            var oLose = AutoResolve.Mirror(oWin);
            var win = winners[0];
            foreach (var w in winners.Where(x => x.units.Count > 0))
            {
                w.General.Victory(w.Faction, w.Faction == c.ruled);
                if (w.Faction == c.ruled)
                {
                    float k = oWin == Outcome.TotalVictory ? 1.5f : oWin == Outcome.PyrrhicVictory ? 0.5f : 1f;
                    int loot = Mathf.RoundToInt(w.General.Plunder * k);
                    c.treasury += loot; c.Book(loot, "Plunder after the battle");
                }
            }
            att.path.Clear(); att.destination = -1; att.movesLeft = 0;
            foreach (var x in atts.Concat(defs)) x.foughtTurn = c.turn;
            int gone = 0;
            foreach (var l in losers)
            {
                if (l.siegeOf != null) Siege.Lift(l);
                l.path.Clear(); l.destination = -1; l.movesLeft = 0;
                // routed, or too few left to hold together: the army is gone
                if (oLose == Outcome.TotalDefeat || l.units.Sum(u => u.men) < before[l] * 0.3f) l.units.Clear();
                if (l.units.Count == 0) { gone++; Scatter(c, l); }
                else Retreat(c, l, win);
            }
            foreach (var w in winners.Where(x => x.units.Count == 0 && !x.Destroyed).ToList()) Scatter(c, w);
            int lostA = atts.Sum(x => before[x] - x.units.Sum(u => u.men)), lostD = defs.Sum(x => before[x] - x.units.Sum(u => u.men));
            bool mine = atts.Concat(defs).Any(x => x.Faction == c.ruled);
            bool youAtt = atts.Any(x => x.Faction == c.ruled);
            var mineO = youAtt ? o : AutoResolve.Mirror(o);
            string Names(List<WorldObject_Army> l) => string.Join(", ", l.Select(x => x.Label)) + $" ({l[0].Faction.Name})";
            var lose = losers[0];
            string text = $"{AutoResolve.Label(mineO)}. {Names(winners)} defeated {Names(losers)}"
                + (gone == losers.Count ? (losers.Count > 1 ? ", which were destroyed." : ", which was destroyed.") : gone > 0 ? $"; {gone} of their armies were destroyed, the rest fell back." : ", which fell back.")
                + $"\n\nThe attackers lost {lostA} men; the defenders lost {lostD}."
                + (atts.Count + defs.Count > 2 ? $"\n\n{atts.Count} {(atts.Count == 1 ? "army" : "armies")} attacked, {defs.Count} defended." : "");
            if (mine)
                Find.LetterStack.ReceiveLetter(AutoResolve.Label(mineO), text, AutoResolve.Won(mineO) ? LetterDefOf.PositiveEvent : LetterDefOf.NegativeEvent, new GlobalTargetInfo(win));
            else Messages.Message(text.Replace("\n\n", " "), MessageTypeDefOf.NeutralEvent, false);
        }

        /// <summary>An army of one of the others storms a city.</summary>
        public static void Assault(WorldComponent_Campaign c, WorldObject_Army a, Settlement s)
        {
            float def = Defence(c, s), atk = a.Strength;
            float roll = atk / Mathf.Max(1f, def) * Rand.Range(0.8f, 1.25f);
            var old = s.Faction;
            bool mine = old == c.ruled;
            a.path.Clear(); a.destination = -1; a.movesLeft = 0;
            if (roll >= 1f)
            {
                WorldComponent_Campaign.Bleed(a, Mathf.Clamp(0.35f / roll, 0.05f, 0.5f));
                if (mine) { var h = c.HoldingOf(s); if (h != null) h.garrison.Clear(); }
                s.SetFaction(a.Faction);
                Siege.Evict(c, s, old, a);
                a.Tile = s.Tile; a.at = s.Tile.tileId;
                Territory.Invalidate();
                if (mine)
                {
                    c.SyncHoldings();
                    Find.LetterStack.ReceiveLetter("Fall of " + s.Name, $"The {a.Faction.Name} have stormed {s.Name}. The town is lost.", LetterDefOf.ThreatBig, s);
                }
                else Messages.Message($"The {a.Faction.Name} have taken {s.Name} from the {old?.Name}.", MessageTypeDefOf.NeutralEvent, false);
            }
            else
            {
                WorldComponent_Campaign.Bleed(a, Rand.Range(0.4f, 0.7f));
                if (mine)
                {
                    var h = c.HoldingOf(s);
                    if (h != null) foreach (var u in h.garrison) u.men = Mathf.Max(1, u.men - Mathf.CeilToInt(u.men * 0.2f));
                    Find.LetterStack.ReceiveLetter("Siege of " + s.Name + " broken", $"{a.Label} of the {a.Faction.Name} attacked {s.Name} and was thrown back from the walls.", LetterDefOf.PositiveEvent, s);
                }
                if (a.units.Count == 0) a.Destroy();
            }
        }
    }
}
