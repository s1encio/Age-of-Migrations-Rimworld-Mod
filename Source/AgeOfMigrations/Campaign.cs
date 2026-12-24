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
        /// <summary>Where it can stand: 0 anywhere, 1 only in a horde's camp, -1 never in a camp (fields, walls, markets).</summary>
        public int place;
        public bool FitsIn(Holding h) => place == 0 || (place == 1) == (h?.settlement == null);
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
    /// <summary>A settlement you rule, in the manner of Rome: Total War. Its population grows each season; when it reaches
    /// the mark for the next size, the settlement itself (the first slot) can be upgraded, which opens another building slot.</summary>
    public class Holding : IExposable
    {
        public const int MaxLevel = 6;
        /// <summary>Population needed before a settlement can be raised to each level (index = level).</summary>
        public static readonly int[] PopulationFor = { 0, 0, 400, 2000, 6000, 12000, 24000 };

        public Settlement settlement;
        public string campName;                    // a horde's camp has no settlement: it goes by this name
        public string Name => settlement?.Name ?? campName ?? "the camp";
        public int level = 1;
        public float growth;                       // (old saves)
        public int population;
        public int upgradeTurns;                   // > 0 while the settlement itself is being raised to the next size
        public List<ProvinceBuildingDef> slots = new List<ProvinceBuildingDef>();
        public int buildSlot = -1, turnsLeft;
        public ProvinceBuildingDef building;
        public List<ArmyUnit> garrison = new List<ArmyUnit>();
        public List<RecruitOrder> recruiting = new List<RecruitOrder>();
        public int unrest;                         // public order lost to a conquest; it fades by one a turn
        public float damage;                       // 0..1: how far the buildings are wrecked by a sack; repaired a tenth a turn
        private float Whole => 1f - Mathf.Clamp01(damage);

        /// <summary>Building slots besides the settlement itself: one for every size it has reached.</summary>
        public int SlotCount => Mathf.Clamp(level, 1, MaxLevel);

        public void ExposeData()
        {
            Scribe_References.Look(ref settlement, "settlement");
            Scribe_Values.Look(ref campName, "campName");
            Scribe_Values.Look(ref level, "level", 1);
            Scribe_Values.Look(ref growth, "growth");
            Scribe_Values.Look(ref population, "population");
            Scribe_Values.Look(ref upgradeTurns, "upgradeTurns");
            Scribe_Values.Look(ref herdsGiven, "herdsGiven");
            Scribe_Values.Look(ref unrest, "unrest");
            Scribe_Values.Look(ref damage, "damage");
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
                level = Mathf.Clamp(level, 1, MaxLevel);
                if (population <= 0) population = Mathf.Max(300, PopulationFor[level] + 400 * level);
            }
        }

        public void EnsureSlots()
        {
            while (slots.Count < SlotCount) slots.Add(null);
        }

        public bool herdsGiven;                    // a camp is given its first herds once; if they are torn down, that is the player's choice

        /// <summary>Every horde's camp starts with herds to feed it: in a free slot, or in place of a building only a town can have.</summary>
        public void GiveHerds()
        {
            if (settlement != null || herdsGiven) return;
            herdsGiven = true;
            var herds = DefDatabase<ProvinceBuildingDef>.GetNamedSilentFail("LR_Horde_Herds");
            if (herds == null) return;
            EnsureSlots();
            if (Built.Any(b => b.defName.StartsWith("LR_Horde_Herds"))) return;
            int i = slots.FindIndex(b => b == null);
            if (i < 0 || i >= SlotCount) i = slots.FindIndex(b => b != null && !b.FitsIn(this));
            if (i >= 0 && i < SlotCount) slots[i] = herds;
        }

        public IEnumerable<ProvinceBuildingDef> Built => slots.Take(SlotCount).Where(b => b != null);

        public bool Upgrading => upgradeTurns > 0;
        public int NextPopulation => level >= MaxLevel ? 0 : PopulationFor[level + 1];
        public bool CanGrowNow => level < MaxLevel && population >= NextPopulation;
        public int UpgradeCost => 300 * (level + 1) * level / 2 + 200;
        public int UpgradeTurns => level + 1;

        public Edict Edict => WorldComponent_Campaign.Get?.EdictOver(settlement);

        // per-turn yields of this settlement
        // taxes: a base for every town, more for its size and its people, and what its buildings bring in
        // wrecked buildings (after a sack) give only part of what they would; their upkeep is still paid
        public int Gold => Mathf.RoundToInt((25 + 18 * level + population / 120 + Built.Sum(b => b.gold * Whole - b.upkeep) * 1.5f) * (1f + (Edict?.goldPct ?? 0f)));
        public int Research => Mathf.RoundToInt(Built.Sum(b => b.research) * Whole) + population / 8000 + (Edict?.research ?? 0);
        public int Food => 3 - population / 2500 + Built.Sum(b => b.food > 0 ? Mathf.RoundToInt(b.food * Whole) : b.food);
        public int Manpower => Mathf.RoundToInt((1 + population / 1500 + Built.Sum(b => b.manpower) * Whole) * (1f + (Edict?.manpowerPct ?? 0f)));
        public int Order => 3 - population / 5000 + Mathf.RoundToInt(Built.Sum(b => b.order) * Whole) + (WorldComponent_Campaign.Get?.TechOrder ?? 0) + (Edict?.order ?? 0) - unrest;
        public int Defense => level + Mathf.RoundToInt(Built.Sum(b => b.defense) * Whole);
        public int Growth => 1 + Built.Sum(b => b.growth);

        /// <summary>Growth of the population per season, in percent.</summary>
        public float GrowthRate(WorldComponent_Campaign c)
        {
            float r = 0.6f + 0.5f * Growth + 0.4f * (c?.TechGrowth ?? 0) + (Edict?.growth ?? 0f);
            if (settlement == null) r += 1.6f;             // a horde's camp: stragglers, captives and whole clans join it on the road
            r -= population / 20000f;                      // squalor in the great cities
            if (Order < 0) r += Order * 0.5f;
            if ((c?.lastFood ?? 0) < 0) r = Mathf.Min(r, -1f);
            return r;
        }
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
        // the books: one line per payment ("turn|amount|what"), and the treasury and income at the end of each turn
        public List<string> ledger = new List<string>();
        public List<int> treasuryHistory = new List<int>(), incomeHistory = new List<int>();

        public void Book(int amount, string what)
        {
            if (amount == 0) return;
            if (ledger == null) ledger = new List<string>();
            ledger.Add($"{turn}|{amount}|{what.Replace("|", "/")}");
            if (ledger.Count > 200) ledger.RemoveRange(0, ledger.Count - 200);
        }
        /// <summary>The edict proclaimed in each province (by name), as an index into Provinces.Edicts.</summary>
        public Dictionary<string, int> edicts = new Dictionary<string, int>();
        public List<Treaty> treaties = new List<Treaty>();
        public List<AIState> ai = new List<AIState>();

        /// <summary>The edict in force over a settlement: only while its owner holds the whole province.</summary>
        public Edict EdictOver(Settlement s)
        {
            if (s == null || ruled == null || s.Faction != ruled) return null;
            var p = Provinces.Of(s);
            if (p == null || !edicts.TryGetValue(p, out int i) || i < 0 || i >= Provinces.Edicts.Length) return null;
            return Provinces.HeldWhole(s, ruled) ? Provinces.Edicts[i] : null;
        }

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

        /// <summary>Who held each town when the campaign began (settlement id → faction load id): a town held by anyone else was taken.</summary>
        public Dictionary<int, int> founders = new Dictionary<int, int>();

        public bool Taken(Settlement s)
        {
            if (s?.Faction == null) return false;
            if (!founders.TryGetValue(s.ID, out int f)) { founders[s.ID] = s.Faction.loadID; return false; }
            return f != s.Faction.loadID;
        }

        public override void ExposeData()
        {
            Scribe_References.Look(ref ruled, "ruled");
            Scribe_Values.Look(ref turn, "turn");
            Scribe_Values.Look(ref treasury, "treasury", 2000);
            Scribe_Values.Look(ref manpower, "manpower", 40);
            Scribe_Values.Look(ref lastIncome, "lastIncome");
            Scribe_Collections.Look(ref ledger, "ledger", LookMode.Value);
            Scribe_Values.Look(ref startArmiesGiven, "startArmiesGiven");
            Scribe_Values.Look(ref spectator, "spectator"); Scribe_Values.Look(ref autoTurns, "autoTurns");
            Scribe_Collections.Look(ref treasuryHistory, "treasuryHistory", LookMode.Value);
            Scribe_Collections.Look(ref incomeHistory, "incomeHistory", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (ledger == null) ledger = new List<string>();
                if (treasuryHistory == null) treasuryHistory = new List<int>();
                if (incomeHistory == null) incomeHistory = new List<int>();
            }
            Scribe_Values.Look(ref lastFood, "lastFood");
            Scribe_Collections.Look(ref holdings, "holdings", LookMode.Deep);
            Scribe_Collections.Look(ref known, "known", LookMode.Def);
            Scribe_Defs.Look(ref researching, "researching");
            Scribe_Values.Look(ref researchProgress, "researchProgress");
            Scribe_Collections.Look(ref edicts, "edicts", LookMode.Value, LookMode.Value);
            Scribe_Collections.Look(ref treaties, "treaties", LookMode.Deep);
            Scribe_Collections.Look(ref ai, "ai", LookMode.Deep);
            Scribe_Collections.Look(ref founders, "founders", LookMode.Value, LookMode.Value);
            Scribe_Collections.Look(ref aiTowns, "aiTowns", LookMode.Deep);
            Scribe_Collections.Look(ref provinces, "provinces", LookMode.Value, LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && provinces == null) provinces = new Dictionary<int, string>();
            Scribe_Values.Look(ref researchInTurns, "researchInTurns");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (founders == null) founders = new Dictionary<int, int>();
                if (aiTowns == null) aiTowns = new List<AITown>();
                aiTowns.RemoveAll(t => t?.settlement == null);
                if (!researchInTurns) { researchProgress = 0; researchInTurns = true; }   // research used to be counted in points
                if (edicts == null) edicts = new Dictionary<string, int>();
                if (treaties == null) treaties = new List<Treaty>();
                if (ai == null) ai = new List<AIState>();
                treaties.RemoveAll(t => t?.faction == null);
                if (known == null) known = new List<CampaignTechDef>();
                if (holdings == null) holdings = new List<Holding>();
                holdings.RemoveAll(h => h?.settlement == null);
                known.RemoveAll(t => t == null);
                GrantRoots();
            }
        }

        public bool startArmiesGiven;
        public List<AITown> aiTowns = new List<AITown>();
        public Dictionary<int, string> provinces = new Dictionary<int, string>();   // each town's province, fixed once made (see Provinces)
        public bool researchInTurns = true;

        /// <summary>Your own armies to begin with, as the others have.</summary>
        public void GiveStartingArmies(Faction f)
        {
            startArmiesGiven = true;
            try
            {
                var towns = CampaignAI.SettlementsOf(f).OrderByDescending(s => GameComponent_RomanCapitals.IsCapital(s, out _) ? 1 : 0).ToList();
                int n = towns.Count >= 30 ? 3 : towns.Count >= 10 ? 2 : towns.Count >= 1 ? 1 : 0;
                for (int i = 0; i < n; i++)
                {
                    var home = towns.Skip(i * Mathf.Max(1, towns.Count / n)).FirstOrDefault() ?? towns[0];
                    CampaignAI.Raise(this, f, home, 6 + i % 3);
                }
            }
            catch (Exception e) { Log.Error("[Age of Migrations] starting armies: " + e); }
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
            try { NomadHordes.Convert(this); } catch (Exception e) { Log.Error("[Age of Migrations] hordes: " + e); }
            founders.Clear();
            foreach (var s in Find.WorldObjects.Settlements) if (s.Faction != null) founders[s.ID] = s.Faction.loadID;
            SyncHoldings(true);
            try { CampaignAI.Init(this); } catch (Exception e) { Log.Error("[Age of Migrations] AI start: " + e); }
            if (NomadHordes.IsNomad(f)) startArmiesGiven = true;      // its hordes are its armies
            else GiveStartingArmies(f);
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
            foreach (var lost in holdings.Where(h => h.settlement != null && !h.settlement.Destroyed && h.settlement.Faction != ruled).ToList())
                AITowns.FromHolding(this, lost);                       // what you built stays with the town
            holdings.RemoveAll(h => h.settlement == null || h.settlement.Destroyed || h.settlement.Faction != ruled);
            foreach (var s in Find.WorldObjects.Settlements)
            {
                if (s.Faction != ruled || holdings.Any(h => h.settlement == s)) continue;
                bool capital = GameComponent_RomanCapitals.IsCapital(s, out _);
                bool camp = !capital && SettlementKinds.TryGet(s, out bool cp, out _) && cp;
                uint hash = unchecked((uint)s.ID * 2654435761u);
                int level = capital ? 5 : camp ? 1 : ((hash >> 7) % 4 == 0 ? 4 : 3);
                int lo = Holding.PopulationFor[level], hi = level >= Holding.MaxLevel ? lo * 2 : Holding.PopulationFor[level + 1];
                var h = new Holding { settlement = s, level = level, population = camp ? 250 + (int)(hash % 200) : lo + (int)((hash >> 3) % (uint)Mathf.Max(1, (hi - lo) * 8 / 10)) + 200 };
                h.EnsureSlots();
                var taken = aiTowns.FirstOrDefault(t => t.settlement == s);
                if (taken != null)
                {
                    // a town taken from the AI: what its masters built is yours now
                    for (int i = 0; i < h.SlotCount && i < taken.slots.Count; i++) h.slots[i] = taken.slots[i];
                    aiTowns.Remove(taken);
                }
                else if (!camp && Provinces.Civilised(s)) StarterBuildings(h, capital, hash);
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

        /// <summary>The towns of Rome and Persia stand already built up; not every one, and the greater ones more so.</summary>
        internal static void StarterBuildings(Holding h, bool capital, uint hash)
        {
            ProvinceBuildingDef B(string n) => DefDatabase<ProvinceBuildingDef>.GetNamedSilentFail(n);
            bool Roll(int bit, int pct) => ((hash >> bit) % 100) < pct;
            var list = new List<ProvinceBuildingDef>();
            int lv = h.level;
            if (capital)
                list.AddRange(new[] { B("LR_Prov_Farms_b"), B("LR_Prov_Market_b"), B("LR_Prov_Temple_b"), B("LR_Prov_Walls_b"), B("LR_Prov_Barracks"), B("LR_Prov_Library") });
            else
            {
                if (Roll(2, 85)) list.Add(B(lv >= 4 && Roll(9, 50) ? "LR_Prov_Farms_b" : "LR_Prov_Farms"));
                if (Roll(5, 60)) list.Add(B("LR_Prov_Market"));
                if (Roll(11, 45)) list.Add(B("LR_Prov_Temple"));
                if (lv >= 4 && Roll(14, 70)) list.Add(B("LR_Prov_Walls"));
                if (lv >= 4 && Roll(17, 40)) list.Add(B("LR_Prov_Barracks"));
            }
            int i = 0;
            foreach (var b in list.Where(x => x != null))
                if (i < h.SlotCount) h.slots[i++] = b;
        }

        public void StartUpgrade(Holding h)
        {
            if (h.Upgrading || !h.CanGrowNow || treasury < h.UpgradeCost) return;
            treasury -= h.UpgradeCost; Book(-h.UpgradeCost, $"Growth of {h.settlement?.Name}");
            h.upgradeTurns = h.UpgradeTurns;
            SoundDefOf.Tick_High.PlayOneShotOnCamera();
        }

        public void CancelUpgrade(Holding h)
        {
            if (!h.Upgrading) return;
            treasury += h.UpgradeCost; Book(h.UpgradeCost, $"Growth of {h.settlement?.Name} cancelled");
            h.upgradeTurns = 0;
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
        public const float HordeUpkeepShare = 0.4f;
        /// <summary>Hordes: the yield of their camp in full, and what they take from the land they cross.</summary>
        public int HordeGold => Hordes.Sum(h => h.Gold) + Armies.Where(a => a.IsHorde).Sum(a => a.Forage);
        public int Income => Mathf.RoundToInt((holdings.Sum(h => h.Gold) + HordeGold) * (1f + TechGoldPct)) - Upkeep
                             + (ruled != null ? Diplomacy.TradeIncome(this) + Diplomacy.Tribute(this) : 0);
        /// <summary>The food of every settlement and every horde's camp, beyond what their people eat.</summary>
        public int FoodSurplus
        {
            get
            {
                var all = holdings.Concat(Hordes).Where(h => h != null).ToList();
                return all.Sum(h => h.Food) + Mathf.RoundToInt(all.Sum(h => h.Built.Sum(b => b.food)) * TechFoodPct);
            }
        }
        public int ManpowerPerTurn => Mathf.RoundToInt((holdings.Sum(h => h.Manpower) + Hordes.Sum(h => h.Manpower)) * (1f + TechManpowerPct));
        /// <summary>Research is counted in turns: a technology takes a number of turns set by how hard it is
        /// (a 50-point technology two turns, the hardest ten), fewer with libraries and learned men in the realm.</summary>
        public int TurnsFor(CampaignTechDef t)
        {
            if (t == null) return 1;
            int baseTurns = Mathf.Clamp(Mathf.CeilToInt(t.cost / 30f), 1, 10);
            float speed = Mathf.Clamp(8f / (4f + ResearchPerTurn), 0.4f, 1f);     // 4 points a turn: as written; 16: less than half
            return Mathf.Max(1, Mathf.CeilToInt(baseTurns * speed));
        }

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
            if (h.settlement == null)
            {
                // a horde on the move can always call up its warriors: the first rank of troops needs nothing,
                // barracks in the camp open the better ones
                int tier = Mathf.Max(1, b?.tier ?? 0);
                if (tier < u.barracksTier) return $"Needs barracks of tier {u.barracksTier} in the camp.";
            }
            else
            {
                if (b == null) return "Needs barracks in this settlement.";
                if (b.tier < u.barracksTier) return $"Needs barracks of tier {u.barracksTier}.";
            }
            if (!Knows(u.requiresTech)) return "Not yet researched.";
            if (h.recruiting.Count >= 3) return "Already training three battalions here.";
            bool free = Admin.On && Admin.free;
            if (!free && treasury < u.cost) return $"Needs {u.cost} gold.";
            if (!free && manpower < u.men) return $"Needs {u.men} manpower.";
            return null;
        }

        public void Recruit(Holding h, CampaignUnitDef u)
        {
            if (!(Admin.On && Admin.free)) { treasury -= u.cost; manpower -= u.men; Book(-u.cost, $"Recruiting {u.label} in {h.settlement?.Name}"); }
            h.recruiting.Add(new RecruitOrder { def = u, turns = u.turns });
            SoundDefOf.Tick_High.PlayOneShotOnCamera();
        }

        public void CancelRecruit(Holding h, int i)
        {
            var o = h.recruiting[i];
            treasury += o.def.cost; manpower += o.def.men; Book(o.def.cost, $"Recruiting {o.def.label} cancelled");
            h.recruiting.RemoveAt(i);
        }

        private WorldObject_Army NewArmy(PlanetTile tile, string name, bool horde)
        {
            var def = DefDatabase<WorldObjectDef>.GetNamed(horde ? "LR_Horde" : "LR_Army");
            var a = (WorldObject_Army)WorldObjectMaker.MakeWorldObject(def);
            a.SetFaction(ruled);
            a.Tile = tile;
            a.at = tile.tileId;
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
            h.GiveHerds();
            holdings.Remove(h);
            s.Destroy();
            Territory.Invalidate();
            CameraJumper.TryJumpAndSelect(a);
            Messages.Message($"The people of {s.Name} pack their wagons. Right-click on the map to lead them to new lands, then settle.", MessageTypeDefOf.NeutralEvent, false);
        }

        public void SettleHorde(WorldObject_Army a)
        {
            if (!TileFinder.IsValidTileForNewSettlement(a.AtTile))
            {
                Messages.Message("You cannot settle here: too close to another settlement, or bad ground.", MessageTypeDefOf.RejectInput, false);
                return;
            }
            var s = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
            s.SetFaction(ruled);
            s.Tile = a.AtTile;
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
            if (Get?.ruled == a) Diplomacy.Notify_War(b);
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
                a.Tile = s.Tile; a.at = s.Tile.tileId;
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

        public static void Bleed(WorldObject_Army a, float frac)
        {
            foreach (var u in a.units) u.men = Mathf.Max(0, u.men - Mathf.CeilToInt(u.men * frac * Rand.Range(0.7f, 1.3f)));
            a.units.RemoveAll(u => u.men <= 0);
        }

        private void RefreshArmies()
        {
            bool hungry = FoodSurplus < 0;     // with no food to spare, no battalion is brought back up to strength
            foreach (var a in Armies.ToList())
            {
                a.movesLeft = a.Speed;
                if (hungry) continue;
                // battalions refill in their own lands; an encamped army refills wherever it stands, from the manpower pool
                if (a.stance == ArmyStance.Encamped) ReplenishFromPool(a.units, 0.25f);
                else if (Territory.OwnerOf(a.AtTile) == ruled) Replenish(a.units);
            }
            if (!hungry) foreach (var h in holdings) Replenish(h.garrison);
        }

        private void ReplenishFromPool(List<ArmyUnit> units, float frac)
        {
            foreach (var u in units)
            {
                int want = Mathf.Min(u.def.men - u.men, Mathf.Max(1, Mathf.CeilToInt(u.def.men * frac)));
                int got = Mathf.Min(want, manpower);
                if (got <= 0) continue;
                u.men += got; manpower -= got;
            }
        }

        private static void Replenish(List<ArmyUnit> units)
        {
            foreach (var u in units)
                if (u.men < u.def.men) u.men = Mathf.Min(u.def.men, u.men + Mathf.Max(1, Mathf.CeilToInt(u.def.men * 0.15f)));
        }

        public WorldObject_Army SplitArmy(WorldObject_Army a, List<ArmyUnit> take)
        {
            if (take.Count == 0 || take.Count >= a.units.Count) return null;
            var na = NewArmy(a.AtTile, a.Label + " (detachment)", false);
            na.units.AddRange(take);
            a.units.RemoveAll(take.Contains);
            na.movesLeft = a.MovesLeft;
            return na;
        }

        public bool CanBuild(Holding h, int slot, ProvinceBuildingDef d, out string reason)
        {
            reason = null;
            if (h.building != null) { reason = "Already building something here."; return false; }
            if (!d.FitsIn(h)) { reason = h.settlement == null ? "A camp on the move cannot have this." : "Only a horde's camp has this."; return false; }
            if (!Knows(d.requiresTech)) { reason = "Not yet researched."; return false; }
            if (d.minLevel > h.level) { reason = $"Needs a settlement of level {d.minLevel}."; return false; }
            if (treasury < d.cost && !(Admin.On && Admin.free)) { reason = $"Needs {d.cost} gold."; return false; }
            var current = slot >= 0 && slot < h.slots.Count ? h.slots[slot] : null;
            if (current == null && h.Built.Any(b => b.chain == d.chain)) { reason = "This settlement already has one."; return false; }
            return true;
        }

        public void StartBuilding(Holding h, int slot, ProvinceBuildingDef d)
        {
            if (!(Admin.On && Admin.free)) { treasury -= d.cost; Book(-d.cost, $"Building {d.LabelFor(Culture)} in {h.settlement?.Name}"); }
            h.building = d; h.buildSlot = slot; h.turnsLeft = d.turns;
            SoundDefOf.Tick_High.PlayOneShotOnCamera();
        }

        public void CancelBuilding(Holding h)
        {
            if (h.building == null) return;
            treasury += h.building.cost; Book(h.building.cost, $"Building {h.building.LabelFor(Culture)} cancelled");
            h.building = null; h.buildSlot = -1; h.turnsLeft = 0;
        }

        /// <summary>A season passes: taxes, food, recruits, building work and growth.</summary>
        /// <summary>You end your turn: then every other people takes its turn in order, as in Total War (see TurnCycle).</summary>
        public void EndTurn()
        {
            if (TurnCycle.Running || CampaignBattle.Busy) return;
            SyncHoldings();
            var report = new List<string>();
            List<Faction> order = new List<Faction>();
            try { Diplomacy.EndTurn(this, report); } catch (Exception e) { Log.ErrorOnce("[Age of Migrations] diplomacy: " + e, 77501); }
            try { Siege.EndTurn(this, report); } catch (Exception e) { Log.ErrorOnce("[Age of Migrations] sieges: " + e, 77503); }
            try { order = CampaignAI.TurnBegin(this, report); } catch (Exception e) { Log.ErrorOnce("[Age of Migrations] AI: " + e, 77502); }
            TurnCycle.Start(this, order, report);
        }

        /// <summary>Everyone has moved: the season ends and your new turn begins.</summary>
        public void FinishTurn(List<string> report)
        {
            SyncHoldings();
            RefreshArmies();
            lastIncome = Income;
            lastFood = FoodSurplus;
            treasury += lastIncome;
            Book(lastIncome, "Income of the season (taxes, trade and tribute, less upkeep)");
            // unpaid soldiers drift away: in debt, every army and garrison loses a part of its men
            if (treasury < 0)
            {
                float loss = Mathf.Clamp(-treasury / 4000f, 0.04f, 0.15f);
                foreach (var a in Armies.ToList())
                {
                    foreach (var u in a.units) u.men = Mathf.Max(1, u.men - Mathf.CeilToInt(u.men * loss));
                }
                foreach (var h in holdings) foreach (var u in h.garrison) u.men = Mathf.Max(1, u.men - Mathf.CeilToInt(u.men * loss));
                Messages.Message($"The treasury is empty ({treasury:N0} gold): unpaid soldiers desert, {loss:P0} of every battalion.", MessageTypeDefOf.NegativeEvent, false);
            }
            treasuryHistory.Add(treasury); incomeHistory.Add(lastIncome);
            if (treasuryHistory.Count > 60) { treasuryHistory.RemoveAt(0); incomeHistory.RemoveAt(0); }
            manpower += ManpowerPerTurn;
            if (researching != null)
            {
                researchProgress++;                       // turns spent on it
                if (researchProgress >= TurnsFor(researching))
                {
                    known.Add(researching);
                    report.Add($"Research complete: {researching.LabelCap}. {researching.Effects()}");
                    researching = null; researchProgress = 0;
                }
            }
            else report.Add("Nothing is being researched: open Research on the bottom bar.");
            foreach (var h in holdings.Concat(Hordes).Where(x => x != null).ToList())
            {
                for (int i = h.recruiting.Count - 1; i >= 0; i--)
                {
                    if (--h.recruiting[i].turns > 0) continue;
                    h.garrison.Add(new ArmyUnit(h.recruiting[i].def));
                    report.Add($"{h.Name}: {h.recruiting[i].def.label} ready.");
                    h.recruiting.RemoveAt(i);
                }
                // in a horde, the trained warriors join its army as long as there is room
                if (h.settlement == null)
                {
                    var ha = NomadHordes.ArmyOf(h);
                    while (ha != null && h.garrison.Count > 0 && ha.units.Count < WorldObject_Army.MaxUnits) { ha.units.Add(h.garrison[0]); h.garrison.RemoveAt(0); }
                }
                if (h.building != null && --h.turnsLeft <= 0)
                {
                    h.EnsureSlots();
                    if (h.buildSlot >= 0 && h.buildSlot < h.slots.Count) h.slots[h.buildSlot] = h.building;
                    report.Add($"{h.Name}: {h.building.LabelFor(Culture)} completed.");
                    h.building = null; h.buildSlot = -1;
                }
                // the wounds of a conquest heal
                if (h.unrest > 0) h.unrest--;
                if (h.damage > 0f) { h.damage = Mathf.Max(0f, h.damage - 0.1f); if (h.damage <= 0f) report.Add($"{h.Name}: the buildings wrecked in the sack are repaired."); }
                // the people grow (or dwindle) every season
                float rate = h.GrowthRate(this);
                int before = h.population;
                h.population = Mathf.Max(100, Mathf.RoundToInt(h.population * (1f + rate / 100f)) + (rate > 0 ? (h.settlement == null ? 45 : 5) : 0));
                if (before < h.NextPopulation && h.population >= h.NextPopulation && h.level < Holding.MaxLevel && !h.Upgrading)
                    report.Add($"{h.Name} has {h.population:N0} people: it can now be raised to a {CampaignUI.LevelName(h.level + 1, Culture)}.");
                if (h.Upgrading && --h.upgradeTurns <= 0)
                {
                    h.upgradeTurns = 0;
                    h.level = Mathf.Min(Holding.MaxLevel, h.level + 1);
                    h.EnsureSlots();
                    report.Add($"{h.Name} is now a {CampaignUI.LevelName(h.level, Culture)}: a new building slot.");
                }
            }
            turn++;
            string head = $"{Season} {Year} AD. Income {lastIncome:+#;-#;0} gold, food {lastFood:+#;-#;0}, {ManpowerPerTurn} recruits.";
            if (lastFood < 0) head += " Food shortage: your settlements shrink and your armies are not reinforced.";
            Messages.Message(head, MessageTypeDefOf.NeutralEvent, false);
            foreach (var r in report) Messages.Message(r, MessageTypeDefOf.PositiveEvent, false);
            SoundDefOf.Tick_Tiny.PlayOneShotOnCamera();
        }

        // ------------------------------------------------------------- start: drop the colony, keep the world
        public static string pendingFaction;
        public bool cleaned = true;

        /// <summary>Spectator: you rule nothing; every people plays its own turns, and you watch the age unfold.</summary>
        public bool spectator, autoTurns;
        public int debugTurns;              // the debug menu: turns still to run, fast
        public const string Spectator = "Spectator";
        private float autoAt;

        public override void WorldComponentUpdate()
        {
            if (ruled != null && CampaignUI.visiting == null)
            {
                // a campaign begun before you were given armies at the start
                if (!startArmiesGiven) { if (!Armies.Any(a => !a.IsHorde)) GiveStartingArmies(ruled); else startArmiesGiven = true; }
                CampaignBattle.Update();
                // watching: the turns go by on their own, a moment after each other
                if (((spectator && autoTurns) || debugTurns > 0) && !TurnCycle.Running && !CampaignBattle.Busy && !Find.WindowStack.Windows.Any(w => w.forcePause))
                {
                    if (debugTurns > 0) TurnCycle.debugFast = true;
                    if (autoAt <= 0f) autoAt = Time.realtimeSinceStartup + (debugTurns > 0 ? 0.3f : 2.5f);
                    else if (Time.realtimeSinceStartup >= autoAt)
                    {
                        autoAt = 0f;
                        if (debugTurns > 0 && --debugTurns == 0) TurnCycle.debugFast = false;
                        EndTurn();
                    }
                }
                else autoAt = 0f;
                if (TurnCycle.Running) TurnCycle.Update(this);
                else if (!CampaignBattle.Busy) foreach (var a in CampaignAI.AllArmies.Where(x => x.Faction == ruled).ToList()) a.UpdateMarch(this);
            }
            if (cleaned || Current.ProgramState != ProgramState.Playing || LongEventHandler.AnyEventNowOrWaiting) return;
            cleaned = true;
            string def = pendingFaction;
            pendingFaction = null;
            try
            {
                bool watch = def == Spectator;
                var f = watch ? Faction.OfPlayer : Find.FactionManager.AllFactions.FirstOrDefault(x => x.def.defName == def && !x.defeated);
                if (f == null) { Log.Error("[Age of Migrations] campaign faction not found: " + def); return; }
                spectator = watch;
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
                if (spectator)
                {
                    Find.LetterStack.ReceiveLetter("Spectator", "You rule no people: every people of the age plays its own turns, and you watch from above. " +
                        "Press End Turn (bottom right) to let a season pass, or turn on Auto in the top bar to let the seasons go by on their own. " +
                        "Space skips the marches you are watching. Any town can be visited.", LetterDefOf.NeutralEvent);
                    CameraJumper.TryShowWorld();
                    var rome = Find.WorldObjects.Settlements.FirstOrDefault(s => GameComponent_RomanCapitals.IsCapital(s, out _));
                    if (rome != null) CameraJumper.TryJump(rome);
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                    return;
                }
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

        /// <summary>A campaign has no caravans: soldiers who ran off a battlefield (or anyone else who wandered off a
        /// map) would otherwise sit on the world map as a caravan and in the colonist bar. They are cleared away.</summary>
        public static void ClearCaravans()
        {
            try
            {
                foreach (var cv in Find.WorldObjects.Caravans.Where(x => x.Faction == Faction.OfPlayer).ToList())
                {
                    foreach (var p in cv.PawnsListForReading.ToList()) { cv.RemovePawn(p); if (!p.Destroyed) p.Destroy(DestroyMode.Vanish); }
                    if (!cv.Destroyed) cv.Destroy();
                }
            }
            catch (Exception e) { Log.Warning("[Age of Migrations] clearing caravans: " + e.Message); }
        }

        public override void FinalizeInit(bool fromLoad)
        {
            base.FinalizeInit(fromLoad);
            if (ruled != null) ClearCaravans();
            if (ruled != null)
                foreach (var a in Find.WorldObjects.AllWorldObjects.OfType<WorldObject_Army>().Where(x => x.horde != null)) a.horde.GiveHerds();
        }

        public override void WorldComponentTick()
        {
            if (ruled != null && Find.TickManager.TicksGame % 250 == 0 && Find.WorldObjects.Caravans.Any(x => x.Faction == Faction.OfPlayer)) ClearCaravans();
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
        private static World repaintedFor;

        /// <summary>Colours chosen for the map, applied to worlds made before they were chosen: Persia gold, the Huns brown.</summary>
        /// <summary>Every people goes by its plain name, in old saves too.</summary>
        public static readonly Dictionary<string, string> PlainNames = new Dictionary<string, string>
        {
            { "LR_WesternEmpire", "Western Roman Empire" }, { "LR_PlayerRomans", "Western Roman Empire" },
            { "LR_EasternEmpire", "Eastern Roman Empire" }, { "LR_PlayerEastRomans", "Eastern Roman Empire" },
            { "LR_Sassanids", "Sassanid Empire" }, { "LR_PlayerPersians", "Sassanid Empire" },
            { "LR_Franks", "Franks" }, { "LR_PlayerFranks", "Franks" },
            { "LR_Saxons", "Saxons" }, { "LR_PlayerSaxons", "Saxons" },
            { "LR_Vandals", "Vandals" }, { "LR_PlayerBarbarians", "Vandals" },
            { "LR_Visigoths", "Visigoths" }, { "LR_PlayerVisigoths", "Visigoths" },
            { "LR_Ostrogoths", "Ostrogoths" }, { "LR_PlayerOstrogoths", "Ostrogoths" },
            { "LR_Huns", "Huns" }, { "LR_PlayerHuns", "Huns" },
            { "LR_PlayerFreemen", "Free Romans" },
        };

        private static void FixColours()
        {
            foreach (var f in Find.FactionManager.AllFactionsListForReading)
                if (f?.def != null && PlainNames.TryGetValue(f.def.defName, out string nm) && f.Name != nm) f.Name = nm;
            foreach (var f in Find.FactionManager.AllFactionsListForReading)
            {
                if (f.def.defName == "LR_Sassanids") f.color = new Color(0.95f, 0.8f, 0.18f);
                else if (f.def.defName == "LR_Huns") f.color = new Color(0.55f, 0.34f, 0.16f);
            }
        }
        private static readonly Texture2D PanelTex = ContentFinder<Texture2D>.Get("UI/LR_ProvPanel", false);
        private static readonly Color Bronze = UIStyle.Accent;
        private static readonly Texture2D GrowthTex = SolidColorMaterials.NewSolidColorTexture(new Color(0.45f, 0.7f, 0.35f));

        /// <summary>The campaign has its own panels: RimWorld's world inspector (Planet / Terrain tabs, orbit and trade buttons) stays shut.</summary>
        public static void HideVanillaInspector()
        {
            if (Find.MainTabsRoot.OpenTab == MainButtonDefOf.Inspect) Find.MainTabsRoot.EscapeCurrentTab(false);
            var ws = Find.WindowStack.Windows;
            for (int i = ws.Count - 1; i >= 0; i--)
                if (ws[i] is WorldInspectPane) Find.WindowStack.TryRemove(ws[i], false);
        }

        public static void OnGUI()
        {
            var c = WorldComponent_Campaign.Get;
            if (c?.ruled == null) return;
            if (visiting == null) Admin.Tick(c);
            if (Admin.On && visiting == null && Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.F9)
            {
                if (Find.WindowStack.IsOpen<Dialog_CampaignDebug>()) Find.WindowStack.TryRemove(typeof(Dialog_CampaignDebug)); else Find.WindowStack.Add(new Dialog_CampaignDebug());
                Event.current.Use();
            }
            if (visiting == null && Dialog_CampaignDebug.Allowed(c))
            {
                // just left of the treasury bar, where nothing of RimWorld's own sits
                var dr = new Rect((UI.screenWidth - 640f) / 2f - 100f, 8f, 90f, 30f);
                if (UIStyle.Button(dr, Admin.On ? "Admin" : "Debug")) { if (Find.WindowStack.IsOpen<Dialog_CampaignDebug>()) Find.WindowStack.TryRemove(typeof(Dialog_CampaignDebug)); else Find.WindowStack.Add(new Dialog_CampaignDebug()); }
                TooltipHandler.TipRegion(dr, "The campaign debug menu, for testing: armies, sieges, wars, turns, control of any people.");
            }
            if (visiting != null)
            {
                if (visiting.Disposed || !Find.Maps.Contains(visiting)) { visiting = null; return; }
                if (CustomBattle.Active) return;
                var r = new Rect((UI.screenWidth - 300f) / 2f, 60f, 300f, 40f);
                if (UIStyle.Button(r, "Return to the campaign map")) LeaveTown();
                return;
            }
            if (!WorldRendererUtility.WorldRendered) return;
            HideVanillaInspector();
            if (Event.current.type == EventType.Repaint)
            {
                if (repaintedFor != Find.World) { repaintedFor = Find.World; FixColours(); Territory.Invalidate(); Find.WorldGrid?.Surface?.SetDirty<WorldDrawLayer_Borders>(); }
                else if (Time.frameCount % 20 == 0) Territory.RefreshIfChanged();
                Provinces.DrawLabels();
                try { EarthMap.DrawNames(); } catch (Exception e) { Log.ErrorOnce("[Age of Migrations] map names: " + e.Message, 77802); }
                ProvinceUI.MapLabels(c);
                try { ArmyRoutes.Draw(c); } catch (Exception e) { Log.ErrorOnce("[Age of Migrations] routes: " + e.Message, 77801); }
                try { ArmyIcons.DrawOnGUI(); } catch { }
            }
            // End Turn, above the minimap
            var et = new Rect(UI.screenWidth - 260f - 12f, UI.screenHeight - 196f - 12f - 52f, 260f, 48f);
            if (Event.current.type == EventType.Repaint) UICover.Add(et.ExpandedBy(6f));
            if (EndTurnTex != null) GUI.DrawTexture(et, EndTurnTex);
            else Widgets.DrawBoxSolid(et, new Color(0.25f, 0.2f, 0.14f));
            Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = Mouse.IsOver(et) ? Color.white : new Color(0.95f, 0.86f, 0.62f);
            Widgets.Label(et, TurnCycle.Running ? "Others moving..." : "End Turn");
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
            TooltipHandler.TipRegion(et, $"Let the season pass.\nIncome next turn: {c.Income:+#;-#;0} gold, food {c.FoodSurplus:+#;-#;0}, {c.ManpowerPerTurn} recruits.");
            if (Widgets.ButtonInvisible(et) && !TurnCycle.Running) c.EndTurn();
            TurnCycle.OnGUI();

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
                if (h != null) ProvinceUI.Draw(c, h);
            }
        }

        private static void ProvincePanel(WorldComponent_Campaign c, Holding h)
        {
            h.EnsureSlots();
            const float W = 900f, H = 262f;
            var r = new Rect((UI.screenWidth - W) / 2f, UI.screenHeight - 96f - H, W, H);
            if (PanelTex != null) GUI.DrawTexture(r, PanelTex);
            else { Widgets.DrawBoxSolid(r, new Color(0.1f, 0.09f, 0.08f, 0.92f)); GUI.color = Bronze; Widgets.DrawBox(r, 2); GUI.color = Color.white; }
            var inner = r.ContractedBy(16f);
            string culture = c.Culture;

            // header: name, size, population, province
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(inner.x, inner.y - 2f, 330f, 32f), h.settlement.Name);
            Text.Font = GameFont.Small;
            GUI.color = Bronze;
            var prov = Provinces.Of(h.settlement);
            int held = prov != null ? Provinces.Held(prov, c.ruled) : 0, all = prov != null ? Provinces.Members(prov).Count : 0;
            Widgets.Label(new Rect(inner.x, inner.y + 26f, 330f, 22f), $"{LevelName(h, culture)}" + (prov != null ? $"  ·  {prov}" : ""));
            GUI.color = Color.white;
            if (prov != null)
            {
                var pr = new Rect(inner.x, inner.y + 26f, 330f, 22f);
                TooltipHandler.TipRegion(pr, $"The province of {prov}: you hold {held} of its {all} settlements." +
                    (held == all ? "\nThe whole province is yours: +20% gold and +2 order in each of its settlements." : "\nTake them all for +20% gold and +2 order in each."));
            }
            // population and its progress to the next size
            float rate = h.GrowthRate(c);
            var popIcon = new Rect(inner.x, inner.y + 52f, 22f, 22f);
            GUI.DrawTexture(popIcon, Icons.Population);
            Widgets.Label(new Rect(inner.x + 26f, inner.y + 52f, 200f, 22f), $"{h.population:N0}  ({rate:+0.0;-0.0}%)");
            var gr = new Rect(inner.x + 170f, inner.y + 57f, 160f, 12f);
            int next = h.NextPopulation, prev = Holding.PopulationFor[h.level];
            Widgets.FillableBar(gr, h.level >= Holding.MaxLevel ? 1f : Mathf.Clamp01((h.population - prev) / (float)Mathf.Max(1, next - prev)), GrowthTex);
            TooltipHandler.TipRegion(new Rect(inner.x, inner.y + 52f, 330f, 22f), h.level >= Holding.MaxLevel
                ? $"Population {h.population:N0}. The settlement is as large as it can become."
                : $"Population {h.population:N0}, growing {rate:+0.0;-0.0}% a season (farms, granaries and order help; squalor, disorder and hunger hurt).\n" +
                  $"At {next:N0} people it can be raised to a {LevelName(h.level + 1, culture)}.");

            // yields, with their icons
            var icons = new[] { Icons.Gold, Icons.Food, Icons.Manpower, Icons.Research, Icons.Order, Icons.Defence };
            string[] tips = { "Gold a season", "Food a season (the people eat; farms feed them)", "Recruits a season", "Research a season", "Public order", "Defence" };
            int[] vals = { h.Gold, h.Food, h.Manpower, h.Research, h.Order, h.Defense };
            if (h.unrest > 0) tips[4] += $"\nUnrest after the conquest: -{h.unrest} (fades by 1 a turn).";
            if (h.damage > 0f) for (int k = 0; k < 6; k++) tips[k] += $"\nBuildings wrecked in the sack: they give {Mathf.RoundToInt((1f - h.damage) * 100)}% until repaired ({Mathf.CeilToInt(h.damage / 0.1f)} turns).";
            float sx = inner.x + 350f, cw = (inner.xMax - sx) / 6f;
            for (int i = 0; i < 6; i++)
            {
                var vr = new Rect(sx + i * cw, inner.y, cw - 6f, 72f);
                Widgets.DrawBoxSolid(vr, new Color(0f, 0f, 0f, 0.3f));
                GUI.DrawTexture(new Rect(vr.center.x - 16f, vr.y + 4f, 32f, 32f), icons[i]);
                Text.Anchor = TextAnchor.UpperCenter;
                int v = vals[i];
                GUI.color = i == 5 ? Color.white : v > 0 ? new Color(0.6f, 0.9f, 0.5f) : v < 0 ? new Color(0.95f, 0.45f, 0.35f) : Color.white;
                Widgets.Label(new Rect(vr.x, vr.y + 42f, vr.width, 24f), i == 5 ? v.ToString() : v.ToString("+#;-#;0"));
                GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
                TooltipHandler.TipRegion(vr, tips[i]);
            }

            // the settlement itself, then the building slots
            float sy = inner.y + 84f, size = 98f, gap = 10f;
            var core = new Rect(inner.x, sy, size, size);
            if (SlotTex != null) GUI.DrawTexture(core, SlotTex); else Widgets.DrawBoxSolid(core, new Color(0f, 0f, 0f, 0.4f));
            Widgets.DrawBoxSolid(new Rect(core.x + 4f, core.y + 4f, core.width - 8f, core.height - 8f), new Color(0.35f, 0.24f, 0.1f, 0.25f));
            GUI.DrawTexture(core.ContractedBy(16f), Icons.Settlement(h.level), ScaleMode.ScaleToFit);
            Text.Anchor = TextAnchor.UpperCenter; Text.Font = GameFont.Tiny;
            Widgets.Label(new Rect(core.x - 4f, core.yMax + 2f, size + 8f, 22f), LevelName(h, culture));
            Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft;
            if (h.Upgrading)
            {
                Text.Anchor = TextAnchor.MiddleCenter; GUI.color = new Color(1f, 0.9f, 0.6f);
                Widgets.DrawBoxSolid(new Rect(core.x + 8f, core.center.y - 11f, core.width - 16f, 22f), new Color(0f, 0f, 0f, 0.6f));
                Widgets.Label(core, $"{h.upgradeTurns} turn{(h.upgradeTurns == 1 ? "" : "s")}");
                GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
            }
            else if (h.CanGrowNow)
            {
                Widgets.DrawBoxSolid(new Rect(core.xMax - 26f, core.y + 6f, 20f, 20f), new Color(0.3f, 0.6f, 0.25f));
                Text.Anchor = TextAnchor.MiddleCenter; Widgets.Label(new Rect(core.xMax - 26f, core.y + 6f, 20f, 20f), "▲"); Text.Anchor = TextAnchor.UpperLeft;
            }
            string coreTip = $"{LevelName(h, culture)}: {h.SlotCount} building slot{(h.SlotCount == 1 ? "" : "s")}.";
            if (h.Upgrading) coreTip += $"\n\nBeing raised to a {LevelName(h.level + 1, culture)}: {h.upgradeTurns} more turn(s). Click to cancel and get the gold back.";
            else if (h.level >= Holding.MaxLevel) coreTip += "\n\nAs large as a settlement can be.";
            else coreTip += $"\n\nNext: {LevelName(h.level + 1, culture)}, needs {h.NextPopulation:N0} people (now {h.population:N0}), {h.UpgradeCost} gold and {h.UpgradeTurns} turns."
                          + (h.CanGrowNow ? (c.treasury >= h.UpgradeCost ? "\nClick to raise the settlement." : "\nNot enough gold yet.") : "\nThe population must grow first.");
            TooltipHandler.TipRegion(core, coreTip);
            if (Mouse.IsOver(core)) Widgets.DrawHighlight(core);
            if (Widgets.ButtonInvisible(core))
            {
                if (h.Upgrading) c.CancelUpgrade(h);
                else if (h.CanGrowNow && c.treasury >= h.UpgradeCost) c.StartUpgrade(h);
                else Messages.Message(h.level >= Holding.MaxLevel ? "This settlement cannot grow larger." : !h.CanGrowNow ? $"{h.settlement.Name} needs {h.NextPopulation:N0} people first." : $"You need {h.UpgradeCost} gold.", MessageTypeDefOf.RejectInput, false);
            }
            // divider between the settlement and its buildings
            Widgets.DrawBoxSolid(new Rect(core.xMax + gap / 2f - 1f, sy + 8f, 2f, size - 16f), new Color(Bronze.r, Bronze.g, Bronze.b, 0.5f));

            for (int i = 0; i < Holding.MaxLevel; i++)
            {
                var sr = new Rect(core.xMax + gap * 1.5f + i * (size + gap), sy, size, size + 24f);
                bool open = i < h.SlotCount;
                var b = open ? h.slots[i] : null;
                if (SlotTex != null) GUI.DrawTexture(new Rect(sr.x, sr.y, size, size), SlotTex);
                else Widgets.DrawBoxSolid(new Rect(sr.x, sr.y, size, size), new Color(0f, 0f, 0f, 0.4f));
                var ir = new Rect(sr.x + 14f, sr.y + 14f, size - 28f, size - 28f);
                if (!open)
                {
                    GUI.color = new Color(1f, 1f, 1f, 0.35f);
                    Text.Anchor = TextAnchor.MiddleCenter; Text.Font = GameFont.Tiny;
                    Widgets.Label(ir, $"{LevelName(i + 1, culture)}");
                    Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
                    TooltipHandler.TipRegion(sr, $"Opens when the settlement becomes a {LevelName(i + 1, culture)} ({Holding.PopulationFor[i + 1]:N0} people).");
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
            if (UIStyle.Button(vb, "Visit the town")) VisitTown(h.settlement);
            var rb = new Rect(inner.xMax - 150f - 160f, inner.yMax - 30f, 150f, 30f);
            int g = h.garrison.Count;
            if (UIStyle.Button(rb, g > 0 ? $"Troops ({g})" : "Troops")) Find.WindowStack.Add(new Dialog_Military(h));
            if (c.CanMigrate && c.holdings.Count > 1)
            {
                var mb = new Rect(inner.xMax - 150f - 320f, inner.yMax - 30f, 150f, 30f);
                if (UIStyle.Button(mb, "Migrate"))
                    Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                        $"Pack up {h.settlement.Name} and move? The settlement leaves the map and its people travel as a horde, " +
                        "carrying their buildings with them, until you settle again.", () => c.Migrate(h)));
            }
            GameComponent_TopBar.BlockClicks(r);
        }

        public static string LevelName(int level, string culture)
        {
            string[] roman = { "Village", "Town", "Large town", "City", "Large city", "Huge city" };
            string[] barb = { "Hamlet", "Village", "Large village", "Stronghold", "Great hall", "Royal seat" };
            string[] pers = { "Village", "Town", "Large town", "City", "Great city", "Royal city" };
            var arr = culture == "Roman" ? roman : culture == "Persian" ? pers : barb;
            return arr[Mathf.Clamp(level - 1, 0, 5)];
        }
        private static string LevelName(Holding h, string culture) => LevelName(h.level, culture);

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

        /// <summary>A town's map, the same for a visit and for a siege: its own tile, its own layout (see SettlementKindMapGen).</summary>
        public const int TownMapSize = 250;
        public static Map TownMap(Settlement s) => GetOrGenerateMapUtility.GetOrGenerateMap(s.Tile, new IntVec3(TownMapSize, 1, TownMapSize), null);

        public static void VisitTown(Settlement s)
        {
            try
            {
                LongEventHandler.QueueLongEvent(delegate
                {
                    var map = TownMap(s);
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

namespace AgeOfMigrations
{
    /// <summary>Visiting a town in a campaign generates its map; RimWorld would then find no defenders on it, call the town
    /// defeated and destroy it. In a campaign only sieges and battles change who holds a town.</summary>
    [HarmonyPatch]
    public static class Patch_CampaignNoSettlementDefeat
    {
        private static System.Reflection.MethodBase TargetMethod() => AccessTools.Method(typeof(SettlementDefeatUtility), "CheckDefeated");
        private static bool Prepare() => TargetMethod() != null;
        public static bool Prefix() => !WorldComponent_Campaign.Active;
    }
}
