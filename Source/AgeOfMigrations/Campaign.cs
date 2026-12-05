using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace AgeOfMigrations
{
    // =====================================================================================================================
    // Grand campaign, Total War style: the player rules a whole faction from the world map. No colonists, no colony map.
    // Each of the faction's settlements is a province with a level, building slots and an economy; End Turn moves a season.
    // =====================================================================================================================

    /// <summary>A province building: one tier of a chain (farmland 1-2-3, market 1-2-3, ...). Names differ per culture.</summary>
    public class ProvinceBuildingDef : Def
    {
        public string chain;
        public int tier = 1;
        public string labelRoman, labelBarbarian, labelPersian;
        public int cost = 300, turns = 2, upkeep;
        public int gold, food, manpower, order, defense, growth, research;
        public int minLevel = 1;
        public string requiresTech;
        public string iconPath;
        [Unsaved] private Texture2D icon;

        public Texture2D Icon => icon ?? (icon = ContentFinder<Texture2D>.Get(iconPath ?? "UI/Province/LR_Prov_" + chain, false) ?? BaseContent.BadTex);

        public string LabelFor(string culture)
        {
            string s = culture == "Roman" ? labelRoman : culture == "Persian" ? labelPersian : labelBarbarian;
            return (s.NullOrEmpty() ? label : s).CapitalizeFirst();
        }

        public ProvinceBuildingDef Next => DefDatabase<ProvinceBuildingDef>.AllDefsListForReading.FirstOrDefault(d => d.chain == chain && d.tier == tier + 1);

        public string Effects()
        {
            var p = new List<string>();
            if (gold != 0) p.Add($"{gold:+#;-#} gold");
            if (food != 0) p.Add($"{food:+#;-#} food");
            if (manpower != 0) p.Add($"{manpower:+#;-#} manpower");
            if (order != 0) p.Add($"{order:+#;-#} public order");
            if (defense != 0) p.Add($"{defense:+#;-#} defence");
            if (growth != 0) p.Add($"{growth:+#;-#} growth");
            if (research != 0) p.Add($"{research:+#;-#} research");
            if (upkeep != 0) p.Add($"-{upkeep} upkeep");
            return string.Join(", ", p);
        }
    }

    /// <summary>One settlement of the ruled faction, as a province.</summary>
    public class Holding : IExposable
    {
        public Settlement settlement;
        public int level = 1;
        public float growth;
        public List<ProvinceBuildingDef> slots = new List<ProvinceBuildingDef>();
        public int buildSlot = -1, turnsLeft;
        public ProvinceBuildingDef building;
        public List<ArmyUnit> garrison = new List<ArmyUnit>();
        public List<RecruitOrder> recruiting = new List<RecruitOrder>();

        public int SlotCount => Mathf.Clamp(level + 1, 2, 6);

        public void ExposeData()
        {
            Scribe_References.Look(ref settlement, "settlement");
            Scribe_Values.Look(ref level, "level", 1);
            Scribe_Values.Look(ref growth, "growth");
            Scribe_Collections.Look(ref slots, "slots", LookMode.Def);
            Scribe_Values.Look(ref buildSlot, "buildSlot", -1);
            Scribe_Values.Look(ref turnsLeft, "turnsLeft");
            Scribe_Defs.Look(ref building, "building");
            Scribe_Collections.Look(ref garrison, "garrison", LookMode.Deep);
            Scribe_Collections.Look(ref recruiting, "recruiting", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (slots == null) slots = new List<ProvinceBuildingDef>();
                if (garrison == null) garrison = new List<ArmyUnit>();
                if (recruiting == null) recruiting = new List<RecruitOrder>();
            }
        }

        public void EnsureSlots()
        {
            while (slots.Count < SlotCount) slots.Add(null);
        }

        public IEnumerable<ProvinceBuildingDef> Built => slots.Where(b => b != null);

        // per-turn yields of this province
        public int Gold => 20 * level + Built.Sum(b => b.gold - b.upkeep);
        public int Research => Built.Sum(b => b.research);
        public int Food => 2 - 2 * level + Built.Sum(b => b.food);
        public int Manpower => 2 + Built.Sum(b => b.manpower);
        public int Order => 2 - level + Built.Sum(b => b.order) + (WorldComponent_Campaign.Get?.TechOrder ?? 0);
        public int Defense => level + Built.Sum(b => b.defense);
        public int Growth => 1 + Built.Sum(b => b.growth);
        public float GrowthNeeded => 3f + level * 2f;
    }

    public class RecruitOrder : IExposable
    {
        public CampaignUnitDef def;
        public int turns;
        public void ExposeData()
        {
            Scribe_Defs.Look(ref def, "def");
            Scribe_Values.Look(ref turns, "turns");
        }
    }

    public class WorldComponent_Campaign : WorldComponent
    {
        public List<CampaignTechDef> known = new List<CampaignTechDef>();
        public CampaignTechDef researching;
        public int researchProgress;
        public Faction ruled;
        public int turn;
        public int treasury = 2000;
        public int manpower = 40;
        public List<Holding> holdings = new List<Holding>();
        public int lastIncome, lastFood;

        public WorldComponent_Campaign(World world) : base(world) { }

        public static WorldComponent_Campaign Get => Find.World?.GetComponent<WorldComponent_Campaign>();
        public static bool Active => Current.ProgramState == ProgramState.Playing && Get?.ruled != null;

        public string Culture => CultureOf(ruled?.def);

        public static string CultureOf(FactionDef d)
        {
            if (d == null) return "Barbarian";
            if (d.defName == "LR_WesternEmpire" || d.defName == "LR_EasternEmpire") return "Roman";
            if (d.defName == "LR_Sassanids") return "Persian";
            return "Barbarian";
        }

        public static readonly string[] Seasons = { "Spring", "Summer", "Autumn", "Winter" };
        public int Year => 395 + turn / 4;
        public string Season => Seasons[turn % 4];

        public override void ExposeData()
        {
            Scribe_References.Look(ref ruled, "ruled");
            Scribe_Values.Look(ref turn, "turn");
            Scribe_Values.Look(ref treasury, "treasury", 2000);
            Scribe_Values.Look(ref manpower, "manpower", 40);
            Scribe_Values.Look(ref lastIncome, "lastIncome");
            Scribe_Values.Look(ref lastFood, "lastFood");
            Scribe_Collections.Look(ref holdings, "holdings", LookMode.Deep);
            Scribe_Collections.Look(ref known, "known", LookMode.Def);
            Scribe_Defs.Look(ref researching, "researching");
            Scribe_Values.Look(ref researchProgress, "researchProgress");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (known == null) known = new List<CampaignTechDef>();
                if (holdings == null) holdings = new List<Holding>();
                holdings.RemoveAll(h => h?.settlement == null);
                known.RemoveAll(t => t == null);
                GrantRoots();
            }
        }

        /// <summary>Takes charge of a faction: every settlement it holds becomes a province.</summary>
        public void Begin(Faction f)
        {
            ruled = f;
            turn = 0;
            treasury = 2000;
            manpower = 40;
            holdings.Clear();
            known.Clear(); researching = null; researchProgress = 0;
            GrantRoots();
            SyncHoldings(true);
            var me = Faction.OfPlayer;
            if (me != null && f != me)
            {
                me.TryAffectGoodwillWith(f, 200, false, false);
                foreach (var other in Find.FactionManager.AllFactions)
                {
                    if (other == me || other == f || other.Hidden || other.def.permanentEnemy) continue;
                    int delta = f.GoodwillWith(other) - me.GoodwillWith(other);
                    if (delta != 0) me.TryAffectGoodwillWith(other, delta, false, false);
                }
            }
        }

        /// <summary>Settlements gained or lost since the last turn.</summary>
        public void SyncHoldings(bool initial = false)
        {
            if (ruled == null) return;
            holdings.RemoveAll(h => h.settlement == null || h.settlement.Destroyed || h.settlement.Faction != ruled);
            foreach (var s in Find.WorldObjects.Settlements)
            {
                if (s.Faction != ruled || holdings.Any(h => h.settlement == s)) continue;
                int level = GameComponent_RomanCapitals.IsCapital(s, out _) ? 4
                    : SettlementKinds.TryGet(s, out bool camp, out _) && camp ? 1 : 3;
                var h = new Holding { settlement = s, level = level };
                h.EnsureSlots();
                if (initial && level >= 3)
                {
                    var units = UnitsFor(ruled).Where(u => u.barracksTier == 1 && u.requiresTech.NullOrEmpty()).ToList();
                    var inf = units.FirstOrDefault(u => u.kind == "Infantry");
                    var mis = units.FirstOrDefault(u => u.kind == "Missile") ?? units.FirstOrDefault(u => u.kind == "Cavalry");
                    for (int i = 0; i < (level >= 4 ? 4 : 2); i++) if (inf != null) h.garrison.Add(new ArmyUnit(inf));
                    for (int i = 0; i < (level >= 4 ? 2 : 1); i++) if (mis != null) h.garrison.Add(new ArmyUnit(mis));
                }
                holdings.Add(h);
            }
        }

        public Holding HoldingOf(Settlement s) => holdings.FirstOrDefault(h => h.settlement == s);

        public IEnumerable<WorldObject_Army> Armies =>
            Find.WorldObjects.AllWorldObjects.OfType<WorldObject_Army>().Where(a => a.Faction == ruled && !a.Destroyed);
        public IEnumerable<Holding> Hordes => Armies.Where(a => a.IsHorde).Select(a => a.horde);

        public float TechGoldPct => known.Sum(t => t.goldPct);
        public float TechFoodPct => known.Sum(t => t.foodPct);
        public float TechManpowerPct => known.Sum(t => t.manpowerPct);
        public float TechStrengthPct => known.Sum(t => t.strengthPct);
        public int TechOrder => known.Sum(t => t.order);
        public int TechGrowth => known.Sum(t => t.growth);
        public int TechMove => known.Sum(t => t.moveBonus);
        public float TechUpkeepPct => known.Sum(t => t.upkeepPct);
        public float TechSiegePct => known.Sum(t => t.siegePct);
        public float TechLossesPct => known.Sum(t => t.lossesPct);
        public float TechResearchPct => known.Sum(t => t.researchPct);

        public int Upkeep => Mathf.RoundToInt((holdings.Sum(h => h.garrison.Sum(u => u.def.upkeep)) + Armies.Sum(a => a.Upkeep)) * Mathf.Max(0.2f, 1f + TechUpkeepPct));
        public int Income => Mathf.RoundToInt((holdings.Sum(h => h.Gold) + Hordes.Sum(h => h.Gold) / 2) * (1f + TechGoldPct)) - Upkeep;
        public int FoodSurplus => holdings.Sum(h => h.Food) + Mathf.RoundToInt(holdings.Sum(h => h.Built.Sum(b => b.food)) * TechFoodPct);
        public int ManpowerPerTurn => Mathf.RoundToInt((holdings.Sum(h => h.Manpower) + Hordes.Sum(h => h.Manpower)) * (1f + TechManpowerPct));
        public int ResearchPerTurn => Mathf.RoundToInt((4 + holdings.Sum(h => h.Research) + holdings.Count(h => h.level >= 4) * 2) * (1f + TechResearchPct));

        // ------------------------------------------------------------- research
        /// <summary>The first node of each band is known from the start, as in Attila.</summary>
        public void GrantRoots()
        {
            if (ruled == null) return;
            string cu = Culture;
            foreach (var t in DefDatabase<CampaignTechDef>.AllDefsListForReading)
                if (t.culture == cu && t.tier == 0 && !known.Contains(t)) known.Add(t);
        }

        public bool CanResearch(CampaignTechDef t) => !known.Contains(t) && t.prerequisites.All(known.Contains);
        public bool Knows(string key) => key.NullOrEmpty() || known.Any(t => t.unlocks.Contains(key));

        // ------------------------------------------------------------- recruitment and armies
        public static readonly HashSet<string> Nomads = new HashSet<string> { "LR_Huns", "LR_Visigoths", "LR_Ostrogoths", "LR_Vandals" };
        public bool CanMigrate => ruled != null && Nomads.Contains(ruled.def.defName);

        public IEnumerable<CampaignUnitDef> UnitsFor(Faction f) =>
            DefDatabase<CampaignUnitDef>.AllDefsListForReading.Where(u => u.culture == CultureOf(f?.def) && (u.factions.NullOrEmpty() || u.factions.Contains(f.def)))
                .OrderBy(u => u.barracksTier).ThenBy(u => u.cost);

        public string CanRecruit(Holding h, CampaignUnitDef u)
        {
            var b = h.Built.FirstOrDefault(x => x.chain == "Barracks");
            if (b == null) return "Needs barracks in this settlement.";
            if (b.tier < u.barracksTier) return $"Needs barracks of tier {u.barracksTier}.";
            if (!Knows(u.requiresTech)) return "Not yet researched.";
            if (h.recruiting.Count >= 3) return "Already training three battalions here.";
            if (treasury < u.cost) return $"Needs {u.cost} gold.";
            if (manpower < u.men) return $"Needs {u.men} manpower.";
            return null;
        }

        public void Recruit(Holding h, CampaignUnitDef u)
        {
            treasury -= u.cost; manpower -= u.men;
            h.recruiting.Add(new RecruitOrder { def = u, turns = u.turns });
            SoundDefOf.Tick_High.PlayOneShotOnCamera();
        }

        public void CancelRecruit(Holding h, int i)
        {
            var o = h.recruiting[i];
            treasury += o.def.cost; manpower += o.def.men;
            h.recruiting.RemoveAt(i);
        }

        private WorldObject_Army NewArmy(PlanetTile tile, string name, bool horde)
        {
            var def = DefDatabase<WorldObjectDef>.GetNamed(horde ? "LR_Horde" : "LR_Army");
            var a = (WorldObject_Army)WorldObjectMaker.MakeWorldObject(def);
            a.SetFaction(ruled);
            a.Tile = tile;
            a.name = name;
            Find.WorldObjects.Add(a);
            return a;
        }

        public WorldObject_Army RaiseArmy(Holding h)
        {
            if (h.garrison.Count == 0) return null;
            int n = Mathf.Min(h.garrison.Count, WorldObject_Army.MaxUnits);
            var a = NewArmy(h.settlement.Tile, "Army of " + h.settlement.Name, false);
            a.units.AddRange(h.garrison.Take(n));
            h.garrison.RemoveRange(0, n);
            return a;
        }

        public void Migrate(Holding h)
        {
            var s = h.settlement;
            var a = NewArmy(s.Tile, "Horde of " + s.Name, true);
            a.units.AddRange(h.garrison.Take(WorldObject_Army.MaxUnits));
            h.garrison.Clear();
            h.recruiting.Clear();
            h.building = null; h.buildSlot = -1;
            h.settlement = null;
            a.horde = h;
            holdings.Remove(h);
            s.Destroy();
            Territory.Invalidate();
            CameraJumper.TryJumpAndSelect(a);
            Messages.Message($"The people of {s.Name} pack their wagons. Right-click on the map to lead them to new lands, then settle.", MessageTypeDefOf.NeutralEvent, false);
        }

        public void SettleHorde(WorldObject_Army a)
        {
            if (!TileFinder.IsValidTileForNewSettlement(a.Tile))
            {
                Messages.Message("You cannot settle here: too close to another settlement, or bad ground.", MessageTypeDefOf.RejectInput, false);
                return;
            }
            var s = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
            s.SetFaction(ruled);
            s.Tile = a.Tile;
            s.Name = SettlementNameGenerator.GenerateSettlementName(s, ruled.def.settlementNameMaker);
            Find.WorldObjects.Add(s);
            var h = a.horde;
            h.settlement = s;
            h.garrison.AddRange(a.units);
            holdings.Add(h);
            a.units.Clear(); a.horde = null;
            a.Destroy();
            Territory.Invalidate();
            CameraJumper.TryJumpAndSelect(s);
            Messages.Message($"Your people settle and found {s.Name}.", MessageTypeDefOf.PositiveEvent, false);
        }

        public static float DefenseOf(Settlement s)
        {
            float b = GameComponent_RomanCapitals.IsCapital(s, out _) ? 1500f : SettlementKinds.TryGet(s, out bool camp, out _) && camp ? 450f : 800f;
            return b * (0.85f + 0.3f * ((s.Tile.tileId * 7919) % 100) / 100f);
        }

        public static void DeclareWar(Faction a, Faction b)
        {
            if (a == null || b == null || a == b || a.HostileTo(b)) return;
            a.TryAffectGoodwillWith(b, -200, false, false);
            var me = Faction.OfPlayer;
            if (me != a && me != b && !me.HostileTo(b)) me.TryAffectGoodwillWith(b, -200, false, false);
            Messages.Message($"The {a.Name} declare war on the {b.Name}.", MessageTypeDefOf.ThreatBig, false);
        }

        public void Assault(WorldObject_Army a, Settlement s)
        {
            var report = new List<string>();
            DeclareWar(ruled, s.Faction);
            float def = DefenseOf(s), atk = a.Strength * (1f + TechSiegePct);
            float roll = atk / def * Rand.Range(0.8f, 1.25f);
            if (roll >= 1f)
            {
                float loss = Mathf.Clamp(0.35f / roll, 0.05f, 0.5f) * Mathf.Max(0.3f, 1f + TechLossesPct);
                Bleed(a, loss);
                string old = s.Faction.Name;
                s.SetFaction(ruled);
                Territory.Invalidate();
                a.path.Clear(); a.destination = -1;
                a.Tile = s.Tile;
                SyncHoldings();
                Find.LetterStack.ReceiveLetter("Victory at " + s.Name, $"{a.Label} has stormed {s.Name} and taken it from the {old}. Losses: {Mathf.RoundToInt(loss * 100)}% of the men.", LetterDefOf.PositiveEvent, s);
            }
            else
            {
                Bleed(a, Rand.Range(0.45f, 0.75f) * Mathf.Max(0.3f, 1f + TechLossesPct));
                a.path.Clear(); a.destination = -1;
                Find.LetterStack.ReceiveLetter("Defeat at " + s.Name, $"{a.Label} was thrown back from the walls of {s.Name} with heavy losses. The town's defence was about {Mathf.RoundToInt(def)}, your army's strength {Mathf.RoundToInt(atk)}.", LetterDefOf.NegativeEvent, s);
                if (a.units.Count == 0 && !a.IsHorde) a.Destroy();
            }
        }

        private static void Bleed(WorldObject_Army a, float frac)
        {
            foreach (var u in a.units) u.men = Mathf.Max(0, u.men - Mathf.CeilToInt(u.men * frac * Rand.Range(0.7f, 1.3f)));
            a.units.RemoveAll(u => u.men <= 0);
        }

        private void RefreshArmies()
        {
            foreach (var a in Armies.ToList())
            {
                a.movesLeft = a.Speed;
                // battalions refill in their own lands
                if (Territory.OwnerOf(a.Tile) == ruled) Replenish(a.units);
            }
            foreach (var h in holdings) Replenish(h.garrison);
        }

        private static void Replenish(List<ArmyUnit> units)
        {
            foreach (var u in units)
                if (u.men < u.def.men) u.men = Mathf.Min(u.def.men, u.men + Mathf.Max(1, Mathf.CeilToInt(u.def.men * 0.15f)));
        }

        public WorldObject_Army SplitArmy(WorldObject_Army a, List<ArmyUnit> take)
        {
            if (take.Count == 0 || take.Count >= a.units.Count) return null;
            var na = NewArmy(a.Tile, a.Label + " (detachment)", false);
            na.units.AddRange(take);
            a.units.RemoveAll(take.Contains);
            na.movesLeft = a.MovesLeft;
            return na;
        }

        public bool CanBuild(Holding h, int slot, ProvinceBuildingDef d, out string reason)
        {
            reason = null;
            if (h.building != null) { reason = "Already building something here."; return false; }
            if (!Knows(d.requiresTech)) { reason = "Not yet researched."; return false; }
            if (d.minLevel > h.level) { reason = $"Needs a settlement of level {d.minLevel}."; return false; }
            if (treasury < d.cost) { reason = $"Needs {d.cost} gold."; return false; }
            var current = slot >= 0 && slot < h.slots.Count ? h.slots[slot] : null;
            if (current == null && h.Built.Any(b => b.chain == d.chain)) { reason = "This settlement already has one."; return false; }
            return true;
        }

        public void StartBuilding(Holding h, int slot, ProvinceBuildingDef d)
        {
            treasury -= d.cost;
            h.building = d; h.buildSlot = slot; h.turnsLeft = d.turns;
            SoundDefOf.Tick_High.PlayOneShotOnCamera();
        }

        public void CancelBuilding(Holding h)
        {
            if (h.building == null) return;
            treasury += h.building.cost;
            h.building = null; h.buildSlot = -1; h.turnsLeft = 0;
        }

        /// <summary>A season passes: taxes, food, recruits, building work and growth.</summary>
        public void EndTurn()
        {
            SyncHoldings();
            var report = new List<string>();
            RefreshArmies();
            lastIncome = Income;
            lastFood = FoodSurplus;
            treasury += lastIncome;
            manpower += ManpowerPerTurn;
            if (researching != null)
            {
                researchProgress += ResearchPerTurn;
                if (researchProgress >= researching.cost)
                {
                    known.Add(researching);
                    report.Add($"Research complete: {researching.LabelCap}. {researching.Effects()}");
                    researching = null; researchProgress = 0;
                }
            }
            else report.Add("Nothing is being researched: open Research on the bottom bar.");
            foreach (var h in holdings)
            {
                for (int i = h.recruiting.Count - 1; i >= 0; i--)
                {
                    if (--h.recruiting[i].turns > 0) continue;
                    h.garrison.Add(new ArmyUnit(h.recruiting[i].def));
                    report.Add($"{h.settlement.Name}: {h.recruiting[i].def.label} ready.");
                    h.recruiting.RemoveAt(i);
                }
                if (h.building != null && --h.turnsLeft <= 0)
                {
                    h.EnsureSlots();
                    if (h.buildSlot >= 0 && h.buildSlot < h.slots.Count) h.slots[h.buildSlot] = h.building;
                    report.Add($"{h.settlement.Name}: {h.building.LabelFor(Culture)} completed.");
                    h.building = null; h.buildSlot = -1;
                }
                // growth needs food; a starving realm does not grow
                if (lastFood >= 0) h.growth += h.Growth + TechGrowth;
                if (h.growth >= h.GrowthNeeded && h.level < 5)
                {
                    h.growth -= h.GrowthNeeded;
                    h.level++;
                    h.EnsureSlots();
                    report.Add($"{h.settlement.Name} has grown to level {h.level}: a new building slot.");
                }
            }
            turn++;
            string head = $"{Season} {Year} AD. Income {lastIncome:+#;-#;0} gold, food {lastFood:+#;-#;0}, {ManpowerPerTurn} recruits.";
            if (lastFood < 0) head += " Food shortage: your settlements do not grow.";
            Messages.Message(head, MessageTypeDefOf.NeutralEvent, false);
            foreach (var r in report) Messages.Message(r, MessageTypeDefOf.PositiveEvent, false);
            SoundDefOf.Tick_Tiny.PlayOneShotOnCamera();
        }

        // ------------------------------------------------------------- start: drop the colony, keep the world
        public static string pendingFaction;
        public bool cleaned = true;

        public override void WorldComponentUpdate()
        {
            if (ruled != null && CampaignUI.visiting == null)
                foreach (var a in Armies.ToList()) a.UpdateMarch(this);
            if (cleaned || Current.ProgramState != ProgramState.Playing || LongEventHandler.AnyEventNowOrWaiting) return;
            cleaned = true;
            string def = pendingFaction;
            pendingFaction = null;
            try
            {
                var f = Find.FactionManager.AllFactions.FirstOrDefault(x => x.def.defName == def && !x.defeated);
                if (f == null) { Log.Error("[Age of Migrations] campaign faction not found: " + def); return; }
                ruled = f;
                Find.GameEnder.gameEnding = false;
                // the colony the game always starts with is not part of a campaign
                foreach (var map in Find.Maps.Where(m => m.IsPlayerHome).ToList())
                {
                    foreach (var p in map.mapPawns.AllPawns.Where(p => p.Faction == Faction.OfPlayer).ToList())
                        if (!p.Destroyed) p.Destroy(DestroyMode.Vanish);
                    var parent = map.Parent;
                    Current.Game.DeinitAndRemoveMap(map, false);
                    if (parent != null && !parent.Destroyed) parent.Destroy();
                }
                Begin(f);
                Find.LetterStack.ReceiveLetter(f.Name, $"You rule the {f.def.label}: {holdings.Count} settlements look to you. " +
                    "Select one of them on the map to see its buildings and build more. Press End Turn (bottom right) to let a season pass: " +
                    "taxes are gathered, buildings are finished and your settlements grow.", LetterDefOf.PositiveEvent);
                var capital = holdings.OrderByDescending(h => h.level).FirstOrDefault()?.settlement;
                CameraJumper.TryShowWorld();
                if (capital != null) CameraJumper.TryJumpAndSelect(capital);
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            }
            catch (Exception e) { Log.Error("[Age of Migrations] starting the campaign failed: " + e); }
        }

        public override void WorldComponentTick()
        {
            // in a campaign the world clock does not run on its own: time moves with End Turn
            if (ruled != null && CampaignUI.visiting == null && Find.TickManager.CurTimeSpeed != TimeSpeed.Paused)
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        }
    }

    /// <summary>Marks a freshly started campaign game, so the world component can clear away the starting colony.</summary>
    public class GameComponent_CampaignStart : GameComponent
    {
        public GameComponent_CampaignStart(Game game) { }

        public override void StartedNewGame()
        {
            if (WorldComponent_Campaign.pendingFaction != null && WorldComponent_Campaign.Get != null)
                WorldComponent_Campaign.Get.cleaned = false;
        }
    }

    // =====================================================================================================================
    // Interface: province panel, End Turn, visiting a town
    // =====================================================================================================================

    [StaticConstructorOnStartup]
    public static class CampaignUI
    {
        public static Map visiting;
        private static readonly Texture2D EndTurnTex = ContentFinder<Texture2D>.Get("UI/LR_EndTurn", false);
        private static readonly Texture2D SlotTex = ContentFinder<Texture2D>.Get("UI/LR_ProvSlot", false);
        private static readonly Texture2D PanelTex = ContentFinder<Texture2D>.Get("UI/LR_ProvPanel", false);
        private static readonly Color Bronze = new Color(0.82f, 0.64f, 0.32f);
        private static readonly Texture2D GrowthTex = SolidColorMaterials.NewSolidColorTexture(new Color(0.45f, 0.7f, 0.35f));

        public static void OnGUI()
        {
            var c = WorldComponent_Campaign.Get;
            if (c?.ruled == null) return;
            if (visiting != null)
            {
                if (visiting.Disposed || !Find.Maps.Contains(visiting)) { visiting = null; return; }
                var r = new Rect((UI.screenWidth - 300f) / 2f, 60f, 300f, 40f);
                if (Widgets.ButtonText(r, "Return to the campaign map")) LeaveTown();
                return;
            }
            if (!WorldRendererUtility.WorldRendered) return;
            // End Turn, above the minimap
            var et = new Rect(UI.screenWidth - 260f - 12f, UI.screenHeight - 196f - 12f - 52f, 260f, 48f);
            if (EndTurnTex != null) GUI.DrawTexture(et, EndTurnTex);
            else Widgets.DrawBoxSolid(et, new Color(0.25f, 0.2f, 0.14f));
            Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = Mouse.IsOver(et) ? Color.white : new Color(0.95f, 0.86f, 0.62f);
            Widgets.Label(et, "End Turn");
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
            TooltipHandler.TipRegion(et, $"Let the season pass.\nIncome next turn: {c.Income:+#;-#;0} gold, food {c.FoodSurplus:+#;-#;0}, {c.ManpowerPerTurn} recruits.");
            if (Widgets.ButtonInvisible(et)) c.EndTurn();

            // the selected army
            if (Find.WorldSelector.SingleSelectedObject is WorldObject_Army sa && sa.Faction == c.ruled)
            {
                ArmyPanel.Draw(c, sa);
                return;
            }

            // the selected province
            if (Find.WorldSelector.SingleSelectedObject is Settlement s && s.Faction == c.ruled)
            {
                var h = c.HoldingOf(s);
                if (h == null) { c.SyncHoldings(); h = c.HoldingOf(s); }
                if (h != null) ProvincePanel(c, h);
            }
        }

        private static void ProvincePanel(WorldComponent_Campaign c, Holding h)
        {
            h.EnsureSlots();
            const float W = 760f, H = 236f;
            var r = new Rect((UI.screenWidth - W) / 2f, UI.screenHeight - 96f - H, W, H);
            if (PanelTex != null) GUI.DrawTexture(r, PanelTex);
            else { Widgets.DrawBoxSolid(r, new Color(0.1f, 0.09f, 0.08f, 0.92f)); GUI.color = Bronze; Widgets.DrawBox(r, 2); GUI.color = Color.white; }
            var inner = r.ContractedBy(16f);
            string culture = c.Culture;

            // header: name, level, growth
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(inner.x, inner.y, 360f, 32f), h.settlement.Name);
            Text.Font = GameFont.Small;
            GUI.color = Bronze;
            Widgets.Label(new Rect(inner.x, inner.y + 30f, 360f, 22f), $"{LevelName(h, culture)}  ·  level {h.level}");
            GUI.color = Color.white;
            var gr = new Rect(inner.x + 220f, inner.y + 34f, 140f, 12f);
            Widgets.FillableBar(gr, Mathf.Clamp01(h.growth / h.GrowthNeeded), GrowthTex);
            TooltipHandler.TipRegion(gr, h.level >= 5 ? "This settlement is as large as it can grow." : $"Growth {h.growth:0}/{h.GrowthNeeded:0}: +{h.Growth} a turn while the realm has food.");

            // yields
            string[] labels = { "Gold", "Food", "Manpower", "Order", "Defence" };
            int[] vals = { h.Gold, h.Food, h.Manpower, h.Order, h.Defense };
            float sx = inner.x + 380f;
            for (int i = 0; i < labels.Length; i++)
            {
                var vr = new Rect(sx + i * 68f, inner.y, 66f, 52f);
                Widgets.DrawBoxSolid(vr, new Color(0f, 0f, 0f, 0.3f));
                Text.Anchor = TextAnchor.UpperCenter;
                GUI.color = Bronze; Widgets.Label(new Rect(vr.x, vr.y + 4f, vr.width, 20f), labels[i]);
                int v = vals[i];
                GUI.color = i >= 4 ? Color.white : v > 0 ? new Color(0.6f, 0.9f, 0.5f) : v < 0 ? new Color(0.95f, 0.45f, 0.35f) : Color.white;
                Widgets.Label(new Rect(vr.x, vr.y + 26f, vr.width, 22f), i >= 4 ? v.ToString() : v.ToString("+#;-#;0"));
                GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
            }

            // building slots
            float sy = inner.y + 64f, size = 104f;
            for (int i = 0; i < 6; i++)
            {
                var sr = new Rect(inner.x + i * (size + 10f), sy, size, size + 24f);
                bool open = i < h.SlotCount;
                var b = open ? h.slots[i] : null;
                if (SlotTex != null) GUI.DrawTexture(new Rect(sr.x, sr.y, size, size), SlotTex);
                else Widgets.DrawBoxSolid(new Rect(sr.x, sr.y, size, size), new Color(0f, 0f, 0f, 0.4f));
                var ir = new Rect(sr.x + 14f, sr.y + 14f, size - 28f, size - 28f);
                if (!open)
                {
                    GUI.color = new Color(1f, 1f, 1f, 0.35f);
                    Text.Anchor = TextAnchor.MiddleCenter;
                    Widgets.Label(ir, "Locked");
                    Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
                    TooltipHandler.TipRegion(sr, "The settlement must grow to open this slot.");
                    continue;
                }
                bool underWork = h.building != null && h.buildSlot == i;
                var show = underWork ? h.building : b;
                if (show != null)
                {
                    GUI.color = underWork ? new Color(1f, 1f, 1f, 0.45f) : Color.white;
                    GUI.DrawTexture(ir, show.Icon, ScaleMode.ScaleToFit);
                    GUI.color = Color.white;
                    Text.Anchor = TextAnchor.UpperCenter; Text.Font = GameFont.Tiny;
                    Widgets.Label(new Rect(sr.x - 4f, sr.y + size + 2f, size + 8f, 22f), show.LabelFor(culture));
                    Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft;
                    for (int t = 0; t < show.tier; t++)
                        Widgets.DrawBoxSolid(new Rect(sr.x + 10f + t * 10f, sr.y + size - 16f, 7f, 7f), Bronze);
                    if (underWork)
                    {
                        Text.Anchor = TextAnchor.MiddleCenter;
                        Widgets.Label(ir, $"{h.turnsLeft} turn{(h.turnsLeft == 1 ? "" : "s")}");
                        Text.Anchor = TextAnchor.UpperLeft;
                    }
                    TooltipHandler.TipRegion(sr, $"{show.LabelFor(culture)}\n{show.description}\n\n{show.Effects()}" +
                                                 (underWork ? $"\n\nUnder construction: {h.turnsLeft} more turn(s). Click to cancel and get the gold back." : ""));
                }
                else
                {
                    Text.Anchor = TextAnchor.MiddleCenter; GUI.color = new Color(0.9f, 0.82f, 0.6f, 0.8f);
                    Widgets.Label(ir, "+ Build");
                    GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
                    TooltipHandler.TipRegion(sr, "An empty building slot. Click to build.");
                }
                if (Mouse.IsOver(new Rect(sr.x, sr.y, size, size))) Widgets.DrawHighlight(new Rect(sr.x, sr.y, size, size));
                if (Widgets.ButtonInvisible(new Rect(sr.x, sr.y, size, size)))
                {
                    if (underWork) c.CancelBuilding(h);
                    else Find.WindowStack.Add(new FloatMenu(BuildOptions(c, h, i, b)));
                }
            }

            // visit
            var vb = new Rect(inner.xMax - 150f, inner.yMax - 30f, 150f, 30f);
            if (Widgets.ButtonText(vb, "Visit the town")) VisitTown(h.settlement);
            var rb = new Rect(inner.xMax - 150f - 160f, inner.yMax - 30f, 150f, 30f);
            int g = h.garrison.Count;
            if (Widgets.ButtonText(rb, g > 0 ? $"Troops ({g})" : "Troops")) Find.WindowStack.Add(new Dialog_Military(h));
            if (c.CanMigrate && c.holdings.Count > 1)
            {
                var mb = new Rect(inner.xMax - 150f - 320f, inner.yMax - 30f, 150f, 30f);
                if (Widgets.ButtonText(mb, "Migrate"))
                    Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                        $"Pack up {h.settlement.Name} and move? The settlement leaves the map and its people travel as a horde, " +
                        "carrying their buildings with them, until you settle again.", () => c.Migrate(h)));
            }
            GameComponent_TopBar.BlockClicks(r);
        }

        private static string LevelName(Holding h, string culture)
        {
            string[] roman = { "Village", "Town", "City", "Great city", "Capital" };
            string[] barb = { "Hamlet", "Village", "Stronghold", "Great hall", "Royal seat" };
            string[] pers = { "Village", "Town", "City", "Great city", "Royal city" };
            var arr = culture == "Roman" ? roman : culture == "Persian" ? pers : barb;
            return arr[Mathf.Clamp(h.level - 1, 0, 4)];
        }

        private static List<FloatMenuOption> BuildOptions(WorldComponent_Campaign c, Holding h, int slot, ProvinceBuildingDef current)
        {
            var opts = new List<FloatMenuOption>();
            string culture = c.Culture;
            IEnumerable<ProvinceBuildingDef> choices = current != null
                ? new[] { current.Next }.Where(d => d != null)
                : DefDatabase<ProvinceBuildingDef>.AllDefsListForReading.Where(d => d.tier == 1);
            foreach (var d in choices)
            {
                string label = $"{(current != null ? "Upgrade to " : "")}{d.LabelFor(culture)}: {d.cost} gold, {d.turns} turn{(d.turns == 1 ? "" : "s")}  ({d.Effects()})";
                if (c.CanBuild(h, slot, d, out string reason))
                    opts.Add(new FloatMenuOption(label, () => c.StartBuilding(h, slot, d), d.Icon, Color.white));
                else
                    opts.Add(new FloatMenuOption(label + "  — " + reason, null, d.Icon, Color.white));
            }
            if (current != null)
                opts.Add(new FloatMenuOption($"Demolish {current.LabelFor(culture)}", () => h.slots[slot] = null));
            if (opts.Count == 0) opts.Add(new FloatMenuOption("Nothing more can be built here.", null));
            return opts;
        }

        public static void VisitTown(Settlement s)
        {
            try
            {
                LongEventHandler.QueueLongEvent(delegate
                {
                    var map = GetOrGenerateMapUtility.GetOrGenerateMap(s.Tile, new IntVec3(250, 1, 250), null);
                    LongEventHandler.ExecuteWhenFinished(delegate
                    {
                        visiting = map;
                        RevealAll(map);
                        Current.Game.CurrentMap = map;
                        CameraJumper.TryHideWorld();
                        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                    });
                }, "GeneratingMap", true, null);
            }
            catch (Exception e) { Log.Error("[Age of Migrations] visiting the town failed: " + e); }
        }

        /// <summary>You rule this town: nothing in it is hidden from you.</summary>
        internal static void RevealAll(Map map)
        {
            try
            {
                var clear = AccessTools.Method(typeof(FogGrid), "ClearAllFog");
                if (clear != null) { clear.Invoke(map.fogGrid, null); return; }
                var unfog = AccessTools.Method(typeof(FogGrid), "Unfog", new[] { typeof(IntVec3) });
                if (unfog != null) foreach (var c in map.AllCells) unfog.Invoke(map.fogGrid, new object[] { c });
            }
            catch (Exception e) { Log.Warning("[Age of Migrations] could not clear the fog: " + e.Message); }
        }

        public static void LeaveTown()
        {
            var map = visiting;
            visiting = null;
            var parent = map?.Parent;
            if (map != null && Find.Maps.Contains(map)) Current.Game.DeinitAndRemoveMap(map, false);
            CameraJumper.TryShowWorld();
            if (parent != null && !parent.Destroyed) CameraJumper.TryJumpAndSelect(parent);
        }
    }

    // =====================================================================================================================
    // Patches
    // =====================================================================================================================

    /// <summary>A campaign has no colonists: the game does not end for want of them.</summary>
    [HarmonyPatch(typeof(GameEnder), nameof(GameEnder.CheckOrUpdateGameOver))]
    public static class Patch_CampaignNoGameOver
    {
        public static bool Prefix(GameEnder __instance)
        {
            if (!WorldComponent_Campaign.Active) return true;
            __instance.gameEnding = false;
            return false;
        }
    }

    [HarmonyPatch(typeof(GameEnder), nameof(GameEnder.GameEndTick))]
    public static class Patch_CampaignNoGameEndTick
    {
        public static bool Prefix(GameEnder __instance)
        {
            if (!WorldComponent_Campaign.Active) return true;
            __instance.gameEnding = false;
            return false;
        }
    }

    /// <summary>No tab bar along the bottom in a campaign: the faction bar and End Turn take its place. Shortcuts (Escape) still work.</summary>
    [HarmonyPatch(typeof(MainButtonsRoot), nameof(MainButtonsRoot.MainButtonsOnGUI))]
    public static class Patch_CampaignNoTabBar
    {
        public static bool Prefix(MainButtonsRoot __instance)
        {
            if (!WorldComponent_Campaign.Active && !CustomBattle.Active) return true;
            __instance.HandleLowPriorityShortcuts();
            return false;
        }
    }

    /// <summary>No clock and speed controls on the campaign map: time moves with End Turn. (Shown again while visiting a town.)</summary>
    [HarmonyPatch]
    public static class Patch_CampaignNoTimeControls
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            var a = AccessTools.Method(AccessTools.TypeByName("RimWorld.GlobalControls"), "GlobalControlsOnGUI");
            if (a != null) yield return a;
            var b = AccessTools.Method(AccessTools.TypeByName("RimWorld.Planet.WorldGlobalControls"), "WorldGlobalControlsOnGUI");
            if (b != null) yield return b;
        }

        public static bool Prefix() => (!WorldComponent_Campaign.Active || CampaignUI.visiting != null) && !CustomBattle.Active;
    }

    /// <summary>A town you are visiting stays open although none of your colonists is on it.</summary>
    [HarmonyPatch(typeof(MapParent), nameof(MapParent.CheckRemoveMapNow))]
    public static class Patch_KeepVisitedTown
    {
        public static bool Prefix(MapParent __instance) => CampaignUI.visiting == null || __instance.Map != CampaignUI.visiting;
    }
}
