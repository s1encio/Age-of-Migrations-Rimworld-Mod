using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;
using Verse.Profile;
using Verse.Sound;

namespace AgeOfMigrations
{
    // =====================================================================================================================
    // Custom battles, as in Attila: up to four factions on each side, an army for each, a battlefield, and fight.
    // A small world is generated, the battle map is made, the scenario's colonists are cleared away, and the armies are
    // spawned on opposite edges. You command your own faction's men; the others fight under the AI.
    // =====================================================================================================================

    public class BattleSlot
    {
        public FactionDef faction;
        public Faction factionObj;                 // in a campaign battle: the very faction
        public List<int> men;                      // in a campaign battle: the men left in each unit
        public List<ArmyUnit> source;              // and the units themselves, to write the losses back
        public List<CampaignUnitDef> units = new List<CampaignUnitDef>();
        public bool player;
        public string Culture => WorldComponent_Campaign.CultureOf(faction);
        public IEnumerable<CampaignUnitDef> Available =>
            DefDatabase<CampaignUnitDef>.AllDefsListForReading.Where(u => u.culture == Culture && (u.factions.NullOrEmpty() || u.factions.Contains(faction)));
    }

    public class BattleSetup
    {
        public BattleSlot[] attackers = new BattleSlot[4], defenders = new BattleSlot[4];
        public bool inTown;   // the siege is fought on the besieged town's own map
        public string biome = "TemperateForest";
        public Hilliness? hills = Hilliness.SmallHills;
        public int mapSize = 200;
        public float scale = 1f;
        public bool siege, persianTown, camp;
        public string capital;              // a siege of a capital: "West" (Roma), "East" (Constantinopolis), "Persian" (Ctesiphon)
        public int rams = 2, onagers = 2;
        public IEnumerable<BattleSlot> Attackers => attackers.Where(s => s?.faction != null);
        public IEnumerable<BattleSlot> Defenders => defenders.Where(s => s?.faction != null);
        public BattleSlot Player => Attackers.Concat(Defenders).FirstOrDefault(s => s.player);
        public int Men(IEnumerable<BattleSlot> side) => side.Sum(s => s.units.Sum(u => Mathf.Max(1, Mathf.RoundToInt(u.men * scale))));
    }

    [StaticConstructorOnStartup]
    public class Page_CustomBattle : Window
    {
        public static readonly string[] Peoples =
            { "LR_WesternEmpire", "LR_EasternEmpire", "LR_Sassanids", "LR_Visigoths", "LR_Ostrogoths", "LR_Vandals", "LR_Franks", "LR_Saxons", "LR_Huns" };
        private static readonly (string label, string def)[] Biomes =
        {
            ("Temperate forest", "TemperateForest"), ("Steppe and scrub", "AridShrubland"), ("Desert", "Desert"),
            ("Northern forest", "BorealForest"), ("Tundra", "Tundra"), ("Any", null),
        };
        private static readonly (string label, Hilliness? h)[] Terrain =
            { ("Open plain", Hilliness.Flat), ("Rolling hills", Hilliness.SmallHills), ("Broken hills", Hilliness.LargeHills), ("Any", null) };
        private static readonly (string label, int size)[] Sizes = { ("Small field (150)", 150), ("Field (200)", 200), ("Wide field (250)", 250) };
        private static readonly (string label, float f)[] Scales = { ("Full battalions", 1f), ("Half strength", 0.5f), ("A third", 0.34f) };

        private static readonly Texture2D CardTex = ContentFinder<Texture2D>.Get("UI/LR_UnitCard", false);
        private static readonly Dictionary<string, Texture2D> KindTex = new Dictionary<string, Texture2D>
        {
            { "Infantry", ContentFinder<Texture2D>.Get("UI/LR_Unit_Infantry", false) },
            { "Missile", ContentFinder<Texture2D>.Get("UI/LR_Unit_Missile", false) },
            { "Cavalry", ContentFinder<Texture2D>.Get("UI/LR_Unit_Cavalry", false) },
        };
        private static readonly Dictionary<string, Texture2D> SymTex = new Dictionary<string, Texture2D>
        {
            { "Spear", ContentFinder<Texture2D>.Get("UI/LR_Sym_Spear", false) }, { "Sword", ContentFinder<Texture2D>.Get("UI/LR_Sym_Sword", false) },
            { "Bow", ContentFinder<Texture2D>.Get("UI/LR_Sym_Bow", false) }, { "Horse", ContentFinder<Texture2D>.Get("UI/LR_Sym_Horse", false) },
        };
        private static readonly Color Bronze = UIStyle.Accent;
        private static HediffDef drilled;
        internal static HediffDef Drilled => drilled ?? (drilled = DefDatabase<HediffDef>.GetNamedSilentFail("LR_Drilled"));
        private static HediffDef experience;
        internal static HediffDef Experience => experience ?? (experience = DefDatabase<HediffDef>.GetNamedSilentFail("LR_Experience"));
        private const int MaxUnits = 10;

        private static BattleSetup last;
        private readonly BattleSetup setup;
        private BattleSlot selected;
        private Vector2 addScroll;

        public Page_CustomBattle()
        {
            forcePause = true; doCloseX = false; doCloseButton = false; absorbInputAroundWindow = true;
            closeOnClickedOutside = false; closeOnAccept = false; closeOnCancel = true; preventCameraMotion = true;
            if (last == null)
            {
                last = new BattleSetup();
                last.attackers[0] = NewSlot("LR_WesternEmpire", true);
                last.defenders[0] = NewSlot("LR_Visigoths", false);
            }
            setup = last;
            selected = setup.Player ?? setup.Attackers.FirstOrDefault();
        }

        public override Vector2 InitialSize => new Vector2(UI.screenWidth, UI.screenHeight);
        protected override float Margin => 0f;

        private static BattleSlot NewSlot(string def, bool player)
        {
            var s = new BattleSlot { faction = DefDatabase<FactionDef>.GetNamedSilentFail(def), player = player };
            if (s.faction == null) return null;
            DefaultArmy(s);
            return s;
        }

        /// <summary>A sensible first army: two of the basic infantry, archers, the line, horse and an elite unit.</summary>
        private static void DefaultArmy(BattleSlot s)
        {
            s.units.Clear();
            var av = s.Available.ToList();
            if (av.Count == 0) return;
            CampaignUnitDef Pick(int role) => av.FirstOrDefault(u => ArmyPanel.Role(u) == role);
            foreach (int role in new[] { 0, 0, 2, 2, 1, 1, 3, 4 })
            {
                var u = Pick(role) ?? av[0];
                if (s.units.Count < 8) s.units.Add(u);
            }
        }

        private static Color ColorOf(FactionDef d) =>
            d != null && Page_ChooseFaction.Colors.TryGetValue(d.defName, out var c) ? Color.Lerp(c, Color.white, 0.25f) : new Color(0.85f, 0.8f, 0.7f);

        public override void DoWindowContents(Rect inRect)
        {
            if (CampaignTex.Bg != null) GUI.DrawTexture(inRect, CampaignTex.Bg, ScaleMode.ScaleAndCrop);
            else Widgets.DrawBoxSolid(inRect, new Color(0.1f, 0.09f, 0.08f));

            var title = new Rect((inRect.width - 640f) / 2f, 0f, 640f, 54f);
            if (CampaignTex.Plaque != null) GUI.DrawTexture(title, CampaignTex.Plaque);
            Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = new Color(0.95f, 0.85f, 0.6f);
            Widgets.Label(new Rect(title.x, 2f, title.width, 34f), "Custom battle");
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;

            float top = 70f, bottom = inRect.height - 24f;
            var left = new Rect(24f, top, 340f, bottom - top);
            var right = new Rect(inRect.width - 24f - 340f, top, 340f, bottom - top);
            var center = new Rect(left.xMax + 18f, top, right.x - left.xMax - 36f, bottom - top);
            DoSide(left, setup.attackers, "ATTACKERS", new Color(0.7f, 0.2f, 0.16f));
            DoSide(right, setup.defenders, "DEFENDERS", new Color(0.2f, 0.36f, 0.7f));
            DoCenter(center);
        }

        private void DoSide(Rect r, BattleSlot[] slots, string title, Color tone)
        {
            Page_ChooseFaction.Panel(r);
            var inner = r.ContractedBy(12f);
            Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = Color.Lerp(tone, Color.white, 0.35f);
            Widgets.Label(new Rect(inner.x, inner.y, inner.width, 34f), title);
            Text.Font = GameFont.Small; GUI.color = Bronze;
            var filled = slots.Where(s => s?.faction != null).ToList();
            Widgets.Label(new Rect(inner.x, inner.y + 32f, inner.width, 24f), $"{filled.Count} of 4 factions  ·  {setup.Men(filled)} men");
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
            float y = inner.y + 66f;
            for (int i = 0; i < slots.Length; i++)
            {
                var row = new Rect(inner.x, y, inner.width, 84f);
                var s = slots[i];
                Widgets.DrawBoxSolid(row, s != null && s == selected ? new Color(0.55f, 0.4f, 0.18f, 0.45f) : new Color(0f, 0f, 0f, 0.3f));
                GUI.color = new Color(Bronze.r, Bronze.g, Bronze.b, 0.5f); Widgets.DrawBox(row, 1); GUI.color = Color.white;
                if (s?.faction == null)
                {
                    Text.Anchor = TextAnchor.MiddleCenter; GUI.color = new Color(1f, 1f, 1f, Mouse.IsOver(row) ? 0.95f : 0.55f);
                    Widgets.Label(row, "+  Add a faction");
                    GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
                    int idx = i;
                    if (Widgets.ButtonInvisible(row)) ChooseFaction(f => { slots[idx] = NewSlot(f, false); selected = slots[idx]; });
                }
                else
                {
                    GUI.color = ColorOf(s.faction);
                    GUI.DrawTexture(new Rect(row.x + 10f, row.y + 12f, 60f, 60f), s.faction.FactionIcon, ScaleMode.ScaleToFit);
                    GUI.color = Color.white;
                    Text.Font = GameFont.Medium;
                    Widgets.Label(new Rect(row.x + 80f, row.y + 8f, row.width - 110f, 32f), s.faction.LabelCap);
                    Text.Font = GameFont.Small; GUI.color = Bronze;
                    Widgets.Label(new Rect(row.x + 80f, row.y + 40f, row.width - 110f, 22f), $"{s.units.Count} units  ·  {setup.Men(new[] { s })} men");
                    GUI.color = Color.white;
                    if (s.player)
                    {
                        var you = new Rect(row.x + 80f, row.y + 60f, 120f, 20f);
                        Widgets.DrawBoxSolid(you, new Color(0.55f, 0.4f, 0.12f));
                        Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleCenter;
                        Widgets.Label(you, "YOUR FACTION");
                        Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft;
                    }
                    var x = new Rect(row.xMax - 28f, row.y + 6f, 22f, 22f);
                    int idx = i;
                    if (Widgets.ButtonImage(x, TexButton.CloseXSmall))
                    {
                        if (selected == s) selected = null;
                        slots[idx] = null;
                        SoundDefOf.Click.PlayOneShotOnCamera();
                    }
                    else if (Widgets.ButtonInvisible(row)) { selected = s; SoundDefOf.Tick_High.PlayOneShotOnCamera(); }
                }
                y += 92f;
            }
        }

        private static void ChooseFaction(Action<string> act)
        {
            var opts = new List<FloatMenuOption>();
            foreach (string p in Peoples)
            {
                var d = DefDatabase<FactionDef>.GetNamedSilentFail(p);
                if (d == null) continue;
                opts.Add(new FloatMenuOption(d.LabelCap, () => act(p), d.FactionIcon, ColorOf(d)));
            }
            Find.WindowStack.Add(new FloatMenu(opts));
        }

        private void DoCenter(Rect r)
        {
            Page_ChooseFaction.Panel(r);
            var inner = r.ContractedBy(16f);
            float y = inner.y;

            if (selected?.faction == null)
            {
                Text.Anchor = TextAnchor.MiddleCenter; GUI.color = Bronze;
                Widgets.Label(new Rect(inner.x, y, inner.width, 60f), "Select a faction on either side to raise its army.");
                GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
                y += 70f;
            }
            else
            {
                var s = selected;
                GUI.color = ColorOf(s.faction);
                GUI.DrawTexture(new Rect(inner.x, y, 48f, 48f), s.faction.FactionIcon, ScaleMode.ScaleToFit);
                GUI.color = Color.white;
                Text.Font = GameFont.Medium;
                Widgets.Label(new Rect(inner.x + 58f, y + 6f, 400f, 36f), $"Army of the {s.faction.LabelCap}");
                Text.Font = GameFont.Small;
                var you = new Rect(inner.xMax - 200f, y + 10f, 200f, 30f);
                if (s.player) { GUI.color = Bronze; Text.Anchor = TextAnchor.MiddleRight; Widgets.Label(you, "You command this army"); Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white; }
                else if (UIStyle.Button(you, "Command this army"))
                {
                    foreach (var o in setup.Attackers.Concat(setup.Defenders)) o.player = false;
                    s.player = true;
                }
                y += 58f;

                // the army: ten cards
                float cw = Mathf.Min(96f, (inner.width - 9f * 8f) / 10f), ch = cw * 1.45f;
                for (int i = 0; i < MaxUnits; i++)
                {
                    var cr = new Rect(inner.x + i * (cw + 8f), y, cw, ch);
                    if (i >= s.units.Count)
                    {
                        Widgets.DrawBoxSolid(cr, new Color(0f, 0f, 0f, 0.35f));
                        GUI.color = new Color(Bronze.r, Bronze.g, Bronze.b, 0.3f); Widgets.DrawBox(cr, 1); GUI.color = Color.white;
                        continue;
                    }
                    var u = s.units[i];
                    if (CardTex != null) GUI.DrawTexture(cr, CardTex); else Widgets.DrawBoxSolid(cr, new Color(0.2f, 0.17f, 0.13f));
                    if (KindTex.TryGetValue(u.kind ?? "Infantry", out var kt) && kt != null)
                        GUI.DrawTexture(new Rect(cr.x + cw * 0.15f, cr.y + ch * 0.14f, cw * 0.7f, cw * 0.7f), kt, ScaleMode.ScaleToFit);
                    if (SymTex.TryGetValue(ArmyPanel.Symbol(u), out var st) && st != null)
                        GUI.DrawTexture(new Rect(cr.xMax - 26f, cr.y + 4f, 22f, 22f), st);
                    Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.LowerCenter;
                    Widgets.Label(new Rect(cr.x + 2f, cr.y, cr.width - 4f, cr.height - 18f), u.LabelCap);
                    GUI.color = Bronze;
                    Widgets.Label(new Rect(cr.x, cr.y, cr.width, cr.height - 3f), $"{Mathf.Max(1, Mathf.RoundToInt(u.men * setup.scale))} men");
                    GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
                    TooltipHandler.TipRegion(cr, u.LabelCap + "\n" + u.Summary + "\n\nClick to remove.");
                    if (Mouse.IsOver(cr)) Widgets.DrawHighlight(cr);
                    if (Widgets.ButtonInvisible(cr)) { s.units.RemoveAt(i); SoundDefOf.Click.PlayOneShotOnCamera(); break; }
                }
                y += ch + 14f;

                // what can be added
                GUI.color = Bronze; Widgets.Label(new Rect(inner.x, y, inner.width, 24f), $"Recruit ({s.units.Count}/{MaxUnits})   ·   click a unit to add it");
                var clear = new Rect(inner.xMax - 230f, y - 2f, 110f, 26f);
                var deflt = new Rect(inner.xMax - 110f, y - 2f, 110f, 26f);
                GUI.color = Color.white;
                if (UIStyle.Button(clear, "Clear")) s.units.Clear();
                if (UIStyle.Button(deflt, "Default army")) DefaultArmy(s);
                y += 28f;
                var list = s.Available.ToList();
                var outer = new Rect(inner.x, y, inner.width, Mathf.Max(60f, inner.yMax - 252f - y));
                float bw = (outer.width - 16f - 8f) / 2f;
                var view = new Rect(0f, 0f, outer.width - 16f, Mathf.CeilToInt(list.Count / 2f) * 40f);
                Widgets.BeginScrollView(outer, ref addScroll, view);
                for (int i = 0; i < list.Count; i++)
                {
                    var u = list[i];
                    var br = new Rect((i % 2) * (bw + 8f), (i / 2) * 40f, bw, 36f);
                    Widgets.DrawBoxSolid(br, new Color(0f, 0f, 0f, Mouse.IsOver(br) ? 0.55f : 0.35f));
                    if (SymTex.TryGetValue(ArmyPanel.Symbol(u), out var st) && st != null) GUI.DrawTexture(new Rect(br.x + 6f, br.y + 5f, 26f, 26f), st);
                    Text.Anchor = TextAnchor.MiddleLeft;
                    Widgets.Label(new Rect(br.x + 40f, br.y, br.width - 140f, br.height), u.LabelCap);
                    GUI.color = Bronze; Text.Anchor = TextAnchor.MiddleRight;
                    Widgets.Label(new Rect(br.x, br.y, br.width - 8f, br.height), $"{u.kind.ToLower()}, {Mathf.Max(1, Mathf.RoundToInt(u.men * setup.scale))} men");
                    GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
                    TooltipHandler.TipRegion(br, u.LabelCap + "\n" + u.Summary);
                    if (Widgets.ButtonInvisible(br))
                    {
                        if (s.units.Count < MaxUnits) { s.units.Add(u); SoundDefOf.Tick_High.PlayOneShotOnCamera(); }
                        else Messages.Message("An army holds at most ten units.", MessageTypeDefOf.RejectInput, false);
                    }
                }
                Widgets.EndScrollView();
            }

            // the battlefield and the start
            float by = inner.yMax - 172f;
            float w4 = (inner.width - 24f) / 4f;
            GUI.color = Bronze; Widgets.DrawLineHorizontal(inner.x, by - 70f, inner.width); GUI.color = Color.white;
            Choice(new Rect(inner.x, by - 62f, w4, 54f), "Battle type", setup.siege ? "Siege of a walled town" : "Field battle",
                new[] { ("Field battle", (Action)(() => setup.siege = false)), ("Siege of a walled town", (Action)(() => setup.siege = true)) });
            if (setup.siege)
            {
                string town = setup.capital == "West" ? "Roma (capital)" : setup.capital == "East" ? "Constantinopolis (capital)"
                    : setup.capital == "Persian" ? "Ctesiphon (capital)" : setup.persianTown ? "Persian city" : "Roman city";
                Choice(new Rect(inner.x + (w4 + 8f), by - 62f, w4, 54f), "Town", town,
                    new[] { ("Roman city", (Action)(() => { setup.persianTown = false; setup.capital = null; })),
                            ("Persian city", (Action)(() => { setup.persianTown = true; setup.capital = null; })),
                            ("Roma (capital)", (Action)(() => { setup.persianTown = false; setup.capital = "West"; })),
                            ("Constantinopolis (capital)", (Action)(() => { setup.persianTown = false; setup.capital = "East"; })),
                            ("Ctesiphon (capital)", (Action)(() => { setup.persianTown = true; setup.capital = "Persian"; })) });
                Choice(new Rect(inner.x + 2 * (w4 + 8f), by - 62f, w4, 54f), "Battering rams", setup.rams == 0 ? "None" : setup.rams + (setup.rams == 1 ? " ram" : " rams"),
                    Enumerable.Range(0, Siege.MaxRams + 1).Select(n => (n == 0 ? "None" : n + (n == 1 ? " ram" : " rams"), (Action)(() => setup.rams = n))));
                Choice(new Rect(inner.x + 3 * (w4 + 8f), by - 62f, w4, 54f), "Onagers", setup.onagers == 0 ? "None" : setup.onagers + (setup.onagers == 1 ? " onager" : " onagers"),
                    Enumerable.Range(0, Siege.MaxOnagers + 1).Select(n => (n == 0 ? "None" : n + (n == 1 ? " onager" : " onagers"), (Action)(() => setup.onagers = n))));
            }
            GUI.color = Bronze; Widgets.DrawLineHorizontal(inner.x, by - 8f, inner.width); GUI.color = Color.white;
            Choice(new Rect(inner.x, by, w4, 54f), "Battlefield", Biomes.First(b => b.def == setup.biome).label,
                Biomes.Select(b => (b.label, (Action)(() => setup.biome = b.def))));
            Choice(new Rect(inner.x + (w4 + 8f), by, w4, 54f), "Terrain", Terrain.First(t => t.h == setup.hills).label,
                Terrain.Select(t => (t.label, (Action)(() => setup.hills = t.h))));
            Choice(new Rect(inner.x + 2 * (w4 + 8f), by, w4, 54f), "Map size", Sizes.First(t => t.size == setup.mapSize).label,
                Sizes.Select(t => (t.label, (Action)(() => setup.mapSize = t.size))));
            Choice(new Rect(inner.x + 3 * (w4 + 8f), by, w4, 54f), "Battalion size", Scales.First(t => Mathf.Approximately(t.f, setup.scale)).label,
                Scales.Select(t => (t.label, (Action)(() => setup.scale = t.f))));

            int total = setup.Men(setup.Attackers) + setup.Men(setup.Defenders);
            string problem = Problem();
            Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = problem != null ? new Color(1f, 0.55f, 0.45f) : total > 400 ? new Color(1f, 0.8f, 0.4f) : Bronze;
            Widgets.Label(new Rect(inner.x, by + 60f, inner.width, 24f),
                problem ?? $"{setup.Men(setup.Attackers)} attackers against {setup.Men(setup.Defenders)} defenders" + (total > 400 ? "  ·  a very large battle may run slowly" : ""));
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
            if (UIStyle.Button(new Rect(inner.x, by + 92f, 180f, 48f), "Back")) Close();
            if (problem == null && UIStyle.Button(new Rect(inner.xMax - 320f, by + 92f, 320f, 48f), "Start the battle")) Launch();
        }

        private static void Choice(Rect r, string title, string value, IEnumerable<(string label, Action act)> opts)
        {
            GUI.color = Bronze; Text.Font = GameFont.Tiny;
            Widgets.Label(new Rect(r.x, r.y, r.width, 18f), title.ToUpper());
            GUI.color = Color.white; Text.Font = GameFont.Small;
            if (UIStyle.Button(new Rect(r.x, r.y + 18f, r.width, 34f), value))
                Find.WindowStack.Add(new FloatMenu(opts.Select(o => new FloatMenuOption(o.label, o.act)).ToList()));
        }

        private string Problem()
        {
            if (!setup.Attackers.Any()) return "Add at least one faction to the attackers.";
            if (!setup.Defenders.Any()) return "Add at least one faction to the defenders.";
            if (setup.Attackers.Concat(setup.Defenders).Any(s => s.units.Count == 0)) return "Every faction needs at least one unit.";
            if (setup.Player == null) return "Choose the army you will command.";
            return null;
        }

        private void Launch()
        {
            var b = setup;
            Close();
            CustomBattle.pending = b;
            try
            {
                var scen = DefDatabase<ScenarioDef>.GetNamedSilentFail("LR_ScenarioFreeman") ?? ScenarioDefOf.Crashlanded;
                Current.Game = new Game();
                Current.Game.InitData = new GameInitData();
                Current.Game.Scenario = scen.scenario.CopyForEditing();
                Current.Game.Scenario.PreConfigure();
                var diff = DefDatabase<DifficultyDef>.GetNamedSilentFail("Peaceful") ?? DefDatabase<DifficultyDef>.AllDefs.First();
                Current.Game.storyteller = new Storyteller(StorytellerDefOf.Cassandra, diff);

                var wp = new Page_CreateWorldParams();
                wp.Reset();
                var t = Traverse.Create(wp);
                string seed = GenText.RandomSeedString();
                var rain = t.Field("rainfall").GetValue<OverallRainfall>();
                var temp = t.Field("temperature").GetValue<OverallTemperature>();
                var pop = t.Field("population").GetValue<OverallPopulation>();
                var lm = t.Field("landmarkDensity").GetValue<LandmarkDensity>();
                var factions = t.Field("factions").GetValue<List<FactionDef>>();
                float coverage = Mathf.Min(0.1f, t.Field("planetCoverage").GetValue<float>());

                LongEventHandler.QueueLongEvent(delegate
                {
                    AccessTools.Method(typeof(GameInitData), "ResetWorldRelatedMapInitData")?.Invoke(Find.GameInitData, null);
                    Current.Game.World = WorldGenerator.GenerateWorld(coverage, seed, rain, temp, pop, lm, factions, 0f);
                    LongEventHandler.ExecuteWhenFinished(delegate
                    {
                        try
                        {
                            Find.World.renderer.RegenerateAllLayersNow();
                            MemoryUtility.UnloadUnusedUnityAssets();
                            var init = Find.GameInitData;
                            init.startingTile = CustomBattle.FindTile(b);
                            init.mapSize = b.siege && b.capital != null ? Mathf.Max(b.mapSize, 300) : b.mapSize;   // a capital needs room
                            var ideo = Find.FactionManager.FirstFactionOfDef(b.Player.faction)?.ideos?.PrimaryIdeo;
                            if (ModsConfig.IdeologyActive && ideo != null && Faction.OfPlayer?.ideos != null) Faction.OfPlayer.ideos.SetPrimary(ideo);
                            Find.Scenario.PostIdeoChosen();
                            PageUtility.InitGameStart();
                        }
                        catch (Exception e) { CustomBattle.pending = null; Log.Error("[Age of Migrations] starting the battle failed: " + e); GenScene.GoToMainMenu(); }
                    });
                }, "GeneratingWorld", true, null);
            }
            catch (Exception e) { CustomBattle.pending = null; Log.Error("[Age of Migrations] starting the battle failed: " + e); }
        }
    }

    /// <summary>Runs the battle once the map exists, and watches for its end.</summary>
    public class CustomBattle : GameComponent
    {
        public static BattleSetup pending;
        public bool active, over;
        public List<Faction> attackers = new List<Faction>(), defenders = new List<Faction>();
        public bool playerAttacks;
        public List<BattleUnit> units = new List<BattleUnit>();
        public int nextId, startTick;
        public bool siege;
        public int wallZ, gateX, breachX, townX0, townX1, townZ1;
        // a siege is won by the attackers when they hold the heart of the town long enough, or destroy the garrison;
        // by the defenders when the time runs out and they still have an army
        public IntVec3 zone = IntVec3.Invalid;
        public int capture;
        public const int SiegeLimit = 36000, CaptureNeed = 2700;
        public const float ZoneRadius = 6.9f;
        public int TimeLeft => Mathf.Max(0, SiegeLimit - (Tick - startTick));
        public bool persianTown;
        public Building gate;
        public List<Onager> onagers = new List<Onager>();
        public List<SiegeRam> rams = new List<SiegeRam>();
        public List<Shot> shots = new List<Shot>();
        private Dictionary<Pawn, BattleUnit> lookup;
        public int PlayerSide => playerAttacks ? 0 : 1;
        public BattleUnit UnitOf(Pawn p)
        {
            if (p == null) return null;
            if (lookup == null) { lookup = new Dictionary<Pawn, BattleUnit>(); foreach (var u in units) foreach (var m in u.men) if (m != null) lookup[m] = u; }
            return lookup.TryGetValue(p, out var r) ? r : null;
        }
        public BattleUnit UnitById(int id) { foreach (var u in units) if (u.id == id) return u; return null; }
        public int Tick => Find.TickManager.TicksGame;
        public bool won;
        public int endTick;
        public IEnumerable<BattleUnit> FoesOf(BattleUnit u) => units.Where(x => x.side != u.side);
        public BattleUnit GeneralOf(BattleUnit u) => units.FirstOrDefault(x => x.general && x.side == u.side && x.origin == u.origin);
        public float SideStrength(int side) => units.Where(u => u.side == side && !u.Broken).Sum(u => u.AliveCount * (0.5f + u.morale / 200f));

        public string ResultTitle
        {
            get
            {
                float Loss(int s) { var l = units.Where(u => u.side == s).ToList(); int st = l.Sum(u => u.size); return st == 0 ? 0f : 1f - l.Sum(u => u.routing ? 0 : u.AliveCount) / (float)st; }
                float ours = Loss(PlayerSide), theirs = Loss(1 - PlayerSide);
                if (won) return ours < 0.15f ? "Heroic Victory" : ours < 0.35f ? "Decisive Victory" : ours < 0.6f ? "Close Victory" : "Pyrrhic Victory";
                return theirs > 0.6f ? "Valiant Defeat" : theirs > 0.3f ? "Close Defeat" : "Crushing Defeat";
            }
        }

        public void Finish(bool victory)
        {
            if (over) return;
            over = true; won = victory; endTick = Tick;
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            Find.WindowStack.Add(new Dialog_BattleResults(this));
        }
        public IEnumerable<BattleUnit> Mine => units.Where(u => u.player);
        public IEnumerable<BattleUnit> Enemies => units.Where(u => u.side != PlayerSide);

        public CustomBattle(Game game) { }
        public static CustomBattle Get => Current.Game?.GetComponent<CustomBattle>();
        public static bool Active => Current.ProgramState == ProgramState.Playing && Get?.active == true;

        public override void ExposeData()
        {
            Scribe_Values.Look(ref active, "active");
            Scribe_Values.Look(ref over, "over");
            Scribe_Values.Look(ref playerAttacks, "playerAttacks");
            Scribe_Collections.Look(ref attackers, "attackers", LookMode.Reference);
            Scribe_Collections.Look(ref defenders, "defenders", LookMode.Reference);
            Scribe_Collections.Look(ref units, "units", LookMode.Deep);
            Scribe_Values.Look(ref nextId, "nextId");
            Scribe_Values.Look(ref startTick, "startTick");
            Scribe_Values.Look(ref won, "won"); Scribe_Values.Look(ref endTick, "endTick");
            Scribe_Values.Look(ref siege, "siege"); Scribe_Values.Look(ref wallZ, "wallZ"); Scribe_Values.Look(ref gateX, "gateX"); Scribe_Values.Look(ref breachX, "breachX");
            Scribe_References.Look(ref gate, "gate");
            Scribe_Collections.Look(ref onagers, "onagers", LookMode.Deep);
            Scribe_Collections.Look(ref rams, "rams", LookMode.Deep);
            Scribe_Values.Look(ref zone, "zone", IntVec3.Invalid); Scribe_Values.Look(ref capture, "capture");
            Scribe_Values.Look(ref townX0, "townX0"); Scribe_Values.Look(ref townX1, "townX1"); Scribe_Values.Look(ref townZ1, "townZ1");
            Scribe_Values.Look(ref persianTown, "persianTown");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (attackers == null) attackers = new List<Faction>();
                if (defenders == null) defenders = new List<Faction>();
                attackers.RemoveAll(f => f == null); defenders.RemoveAll(f => f == null);
                if (units == null) units = new List<BattleUnit>();
                if (onagers == null) onagers = new List<Onager>();
                if (rams == null) rams = new List<SiegeRam>();
                if (shots == null) shots = new List<Shot>();
                lookup = null;
                Patch_DrawMounted.Refresh(this);
            }
        }

        public static PlanetTile FindTile(BattleSetup b)
        {
            var biome = b.biome != null ? DefDatabase<BiomeDef>.GetNamedSilentFail(b.biome) : null;
            PlanetTile best = TileFinder.RandomStartingTile();
            for (int i = 0; i < 3000; i++)
            {
                var t = TileFinder.RandomStartingTile();
                var tile = Find.WorldGrid[t];
                bool okBiome = biome == null || tile.PrimaryBiome == biome;
                bool okHills = b.hills == null || tile.hilliness == b.hills.Value;
                if (okBiome && okHills) return t;
                if (okBiome) best = t;
            }
            return best;
        }

        public override void StartedNewGame()
        {
            var b = pending;
            pending = null;
            if (b == null) return;
            try { Begin(b); }
            catch (Exception e) { Log.Error("[Age of Migrations] setting up the battle failed: " + e); }
        }

        private class Deploy { public BattleUnit unit; public PawnKindDef kind; public int men; public IntVec3 centre; public bool onWall; }

        /// <summary>The army drawn up as in Total War: the foot in one line, the archers a few paces before it, the horse on the wings.</summary>
        private static void LayOutLine(List<Deploy> plan, int side, int zMid, Map map)
        {
            int W = map.Size.x, H = map.Size.z;
            float sign = side == 0 ? 1f : -1f;
            float lineX = side == 0 ? 34f : W - 35f;
            const float gap = 3f;
            var foot = plan.Where(d => d.unit.def.kind != "Missile" && d.unit.def.kind != "Cavalry").ToList();
            var bows = plan.Where(d => d.unit.def.kind == "Missile").ToList();
            var horse = plan.Where(d => d.unit.def.kind == "Cavalry").ToList();
            float Total(List<Deploy> row) => row.Sum(d => d.unit.Width(d.men)) + gap * Mathf.Max(0, row.Count - 1);
            void Row(List<Deploy> row, float x, float from)
            {
                float z = from;
                foreach (var d in row)
                {
                    float w = d.unit.Width(d.men);
                    d.centre = new IntVec3(Mathf.RoundToInt(x), 0, Mathf.Clamp(Mathf.RoundToInt(z + w / 2f), 6, H - 7));
                    z += w + gap;
                }
            }
            float footW = Total(foot);
            Row(foot, lineX, zMid - footW / 2f);
            Row(bows, lineX + 7f * sign, zMid - Total(bows) / 2f);
            // the wings: horse alternately left and right of the foot
            float left = zMid - footW / 2f - gap, right = zMid + footW / 2f + gap;
            for (int i = 0; i < horse.Count; i++)
            {
                float w = horse[i].unit.Width(horse[i].men);
                float z;
                if (i % 2 == 0) { z = left - w / 2f; left -= w + gap; } else { z = right + w / 2f; right += w + gap; }
                horse[i].centre = new IntVec3(Mathf.RoundToInt(lineX - 2f * sign), 0, Mathf.Clamp(Mathf.RoundToInt(z), 6, H - 7));
            }
        }

        /// <summary>A battle of the campaign, on a map made for it.</summary>
        public void BeginCampaign(BattleSetup b, Map map)
        {
            units = new List<BattleUnit>(); nextId = 0; over = false; won = false; lookup = null;
            onagers = new List<Onager>(); rams = new List<SiegeRam>(); shots = new List<Shot>(); gate = null; siege = false; zone = IntVec3.Invalid; capture = 0;
            try { Begin(b, map); }
            catch (Exception e) { Log.Error("[Age of Migrations] setting up the campaign battle failed: " + e); }
        }

        private void Begin(BattleSetup b, Map map = null)
        {
            map = map ?? Find.CurrentMap ?? Find.Maps.FirstOrDefault();
            if (map == null) return;
            var me = Faction.OfPlayer;

            // clear away the scenario's people and their gear
            foreach (var p in map.mapPawns.AllPawns.Where(p => p.Faction == me).ToList())
                if (!p.Destroyed) p.Destroy(DestroyMode.Vanish);
            foreach (var t in map.listerThings.AllThings.Where(t => t.Spawned && (t.Faction == me || t.def.category == ThingCategory.Item && !t.def.defName.Contains("Chunk") && !(t is Corpse))).ToList())
                if (!t.Destroyed) { if (t.def.destroyable) t.Destroy(DestroyMode.Vanish); }

            // a faction for every slot; the same people on both sides become two factions
            var used = new Dictionary<FactionDef, Faction>[] { new Dictionary<FactionDef, Faction>(), new Dictionary<FactionDef, Faction>() };
            Faction FactionFor(BattleSlot s, int side)
            {
                if (used[side].TryGetValue(s.faction, out var f)) return f;
                if (s.factionObj != null) { used[side][s.faction] = s.factionObj; return s.factionObj; }
                f = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x.def == s.faction && !used[1 - side].ContainsValue(x));
                if (f == null)
                {
                    f = FactionGenerator.NewGeneratedFaction(new FactionGeneratorParms(s.faction));
                    Find.FactionManager.Add(f);
                }
                used[side][s.faction] = f;
                return f;
            }
            var slotFactions = new List<(BattleSlot slot, Faction f, int side)>();
            foreach (var s in b.Attackers) slotFactions.Add((s, FactionFor(s, 0), 0));
            foreach (var s in b.Defenders) slotFactions.Add((s, FactionFor(s, 1), 1));
            attackers = used[0].Values.ToList();
            defenders = used[1].Values.ToList();
            playerAttacks = b.Attackers.Contains(b.Player);

            // sides: allies within, war across, and you with your side
            var mine = playerAttacks ? attackers : defenders;
            var theirs = playerAttacks ? defenders : attackers;
            void Set(Faction x, Faction y, FactionRelationKind k)
            {
                if (x == null || y == null || x == y) return;
                int target = k == FactionRelationKind.Hostile ? -100 : 100;
                int delta = target - x.GoodwillWith(y);
                if (delta != 0) x.TryAffectGoodwillWith(y, delta, false, false);
                if (x.RelationKindWith(y) != k && !(x.HasGoodwill && y.HasGoodwill)) x.SetRelationDirect(y, k, false);
            }
            foreach (var a in attackers) foreach (var d in defenders) Set(a, d, FactionRelationKind.Hostile);
            foreach (var side in new[] { attackers, defenders })
                foreach (var x in side) foreach (var y in side) Set(x, y, FactionRelationKind.Ally);
            foreach (var x in mine) Set(me, x, FactionRelationKind.Ally);
            foreach (var x in theirs) Set(me, x, FactionRelationKind.Hostile);

            // a siege: the defenders' town wall across the north of the field
            siege = b.siege;
            if (siege)
            {
                var owner = playerAttacks ? defenders.FirstOrDefault() : me;
                CampaignUI.RevealAll(map);   // a town's own map comes fogged: the battle sees it all
                // a campaign siege is fought in the town's own map, the one you see when you visit it
                if (!(b.inTown && SiegeBattle.AdoptTown(this, map, b.persianTown)))
                    if (b.capital == null || !SiegeBattle.BuildCapital(this, map, owner, b.capital))
                        SiegeBattle.Build(this, map, owner, b.persianTown, b.camp);
                // the heart of the town: the open square nearest its middle
                capture = 0;
                var heart = new IntVec3((townX0 + townX1) / 2, 0, (wallZ + townZ1) / 2);
                zone = IntVec3.Invalid;
                for (int i = 0; i < GenRadial.NumCellsInRadius(30f); i++)
                {
                    var c = heart + GenRadial.RadialPattern[i];
                    if (!c.InBounds(map) || !c.Standable(map)) continue;
                    int open = GenRadial.RadialCellsAround(c, 3f, true).Count(x => x.InBounds(map) && x.Standable(map));
                    if (open >= 24) { zone = c; break; }
                }
                if (!zone.IsValid) zone = heart;
            }
            int wallArchers = 0, wallFoot = 0, wallReserve = 0;

            // the armies: attackers on the west edge, defenders on the east, each faction in its own stretch of the line
            // (in a siege: attackers on the south edge, defenders inside the walls to the north)
            var playerPawns = new List<Pawn>();
            for (int side = 0; side < 2; side++)
            {
                var entries = slotFactions.Where(e => e.side == side).ToList();
                for (int k = 0; k < entries.Count; k++)
                {
                    var (slot, f, _) = entries[k];
                    int zMid = Mathf.RoundToInt(map.Size.z * (k + 1f) / (entries.Count + 1f));
                    int xBase = side == 0 ? 14 : map.Size.x - 15;
                    var pawns = new List<Pawn>();
                    // 1. the battalions, and where each will stand
                    var plan = new List<Deploy>();
                    for (int u = 0; u < slot.units.Count; u++)
                    {
                        var def = slot.units[u];
                        var kind = ArmyPanel.KindFor(def, f) ?? f.def.basicMemberKind;
                        if (kind == null) continue;
                        int depth = def.kind == "Cavalry" ? 10 : def.kind == "Missile" ? 0 : 5;
                        var centre = new IntVec3(side == 0 ? xBase + depth : xBase - depth, 0,
                            Mathf.Clamp(zMid + (u - (slot.units.Count - 1) / 2) * 7, 6, map.Size.z - 7));
                        bool onWall = false;
                        if (siege)
                        {
                            int xMid = Mathf.RoundToInt(map.Size.x * (k + 1f) / (entries.Count + 1f));
                            int along = Mathf.Clamp(xMid + (u - (slot.units.Count - 1) / 2) * 7, 6, map.Size.x - 7);
                            if (side == 0) centre = new IntVec3(along, 0, Mathf.Max(8, wallZ - 64) + depth);
                            else if (def.kind == "Missile")
                            {
                                // archers man the wall, spread out from the gate
                                int n = wallArchers++;
                                int dx = (n / 2 + 1) * 9 * (n % 2 == 0 ? -1 : 1);
                                centre = new IntVec3(Mathf.Clamp(gateX + dx, 4, map.Size.x - 5), 0, wallZ + 1);
                                onWall = true;
                            }
                            else if (def.kind == "Cavalry")
                            {
                                // the horse waits in reserve behind the gate, to ride at whoever breaks in
                                int n = wallReserve++;
                                centre = new IntVec3(Mathf.Clamp(gateX + (n % 2 == 0 ? -1 : 1) * (n / 2) * 8, townX0 + 6, townX1 - 6), 0, Mathf.Min(wallZ + 14, townZ1 - 6));
                            }
                            else
                            {
                                // the foot stands to the walls: the first battalion right behind the gate, the others along the
                                // inside of the wall on either side of it
                                int n = wallFoot++;
                                int dx = n == 0 ? 0 : ((n + 1) / 2) * 11 * (n % 2 == 1 ? -1 : 1);
                                centre = new IntVec3(Mathf.Clamp(gateX + dx, townX0 + 6, townX1 - 6), 0, wallZ + (n == 0 ? 5 : 4));
                            }
                        }
                        int men = slot.men != null && u < slot.men.Count ? slot.men[u] : Mathf.Max(1, Mathf.RoundToInt(def.men * b.scale));
                        if (men <= 0) continue;
                        int xp = slot.source != null && u < slot.source.Count ? slot.source[u].xp : 2;
                        var unit = new BattleUnit { id = nextId++, xp = xp, faction = slot.player ? me : f, origin = f, def = def, side = side, player = slot.player,
                            slot = slotFactions.FindIndex(x => x.slot == slot), slotUnit = u,
                            dirX = siege ? 0f : side == 0 ? 1f : -1f, dirZ = siege ? (side == 0 ? 1f : -1f) : 0f };
                        plan.Add(new Deploy { unit = unit, kind = kind, men = men, centre = centre, onWall = onWall });
                    }
                    if (!siege) LayOutLine(plan, side, zMid, map);

                    // 2. the men, each already in his place in the battalion's line
                    foreach (var d in plan)
                    {
                        var unit = d.unit; var centre = d.centre;
                        unit.anchor = centre;
                        units.Add(unit);
                        var places = d.onWall ? null : unit.Cells(centre, unit.Dir, map, d.men);
                        for (int m = 0; m < d.men; m++)
                        {
                            Pawn p;
                            try { p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(d.kind, f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, mustBeCapableOfViolence: true)); }
                            catch (Exception e) { Log.Warning("[Age of Migrations] battle pawn " + d.kind.defName + ": " + e.Message); continue; }
                            IntVec3 cell = IntVec3.Invalid;
                            if (d.onWall)
                                for (int dx = 0; dx < 20 && !cell.IsValid; dx++)
                                    foreach (int sx in new[] { dx, -dx })
                                    {
                                        var c = new IntVec3(centre.x + sx, 0, wallZ + 1);
                                        if (c.InBounds(map) && c.Standable(map) && c.GetFirstPawn(map) == null && Math.Abs(c.x - gateX) > 4) { cell = c; break; }
                                    }
                            else if (places != null && m < places.Count && places[m].Standable(map) && places[m].GetFirstPawn(map) == null) cell = places[m];
                            if (!cell.IsValid
                                && !CellFinder.TryFindRandomCellNear(centre, map, 4, c => c.Standable(map) && !c.Fogged(map) && c.GetFirstPawn(map) == null, out cell)
                                && !CellFinder.TryFindRandomCellNear(centre, map, 12, c => c.Standable(map), out cell))
                                cell = CellFinder.RandomEdgeCell(map);
                            GenSpawn.Spawn(p, cell, map, siege ? (side == 0 ? Rot4.North : Rot4.South) : side == 0 ? Rot4.East : Rot4.West);
                            // drill and discipline from the people's research: better aim and better blows
                            float drill = Techs.Strength(f);
                            if (drill > 0.01f && Page_CustomBattle.Drilled != null) { var hd = p.health.AddHediff(Page_CustomBattle.Drilled); hd.Severity = Mathf.Min(1f, drill); }
                            // the battalion's experience: raw recruits miss and falter, veterans do not
                            if (Page_CustomBattle.Experience != null) { var he = p.health.AddHediff(Page_CustomBattle.Experience); he.Severity = unit.xp / 5f; }
                            if (slot.player) { p.SetFaction(me); playerPawns.Add(p); }
                            else pawns.Add(p);
                            unit.men.Add(p);
                        }
                        unit.size = unit.men.Count;
                        if (unit.size == 0) units.Remove(unit);
                    }
                    // the general: the slot's best unit, its guard
                    var mineNow = units.Where(x => x.origin == f && x.side == side && !x.general).ToList();
                    var gen = mineNow.Where(x => ArmyPanel.Role(x.def) == 4).FirstOrDefault() ?? mineNow.Where(x => ArmyPanel.Role(x.def) == 3).FirstOrDefault() ?? mineNow.FirstOrDefault();
                    if (gen != null && !units.Any(x => x.general && x.origin == f && x.side == side)) gen.general = true;
                }
            }
            if (siege)
            {
                // the siege train belongs to the attackers: to you if you attack, otherwise to the first attacking army
                var trainSlot = playerAttacks ? b.Player : b.Attackers.FirstOrDefault();
                var trainFaction = slotFactions.FirstOrDefault(e => e.slot == trainSlot).f;
                bool mineTrain = playerAttacks;
                int front = Mathf.Max(8, wallZ - 64);
                onagers.Clear(); rams.Clear();
                var odef = SiegeBattle.OnagerDef;
                var crewDef = trainSlot?.Available.OrderBy(x => ArmyPanel.Role(x)).ThenBy(x => x.cost).FirstOrDefault();
                var crewKind = crewDef != null ? ArmyPanel.KindFor(crewDef, trainFaction) : null;
                crewKind = crewKind ?? trainFaction?.def.basicMemberKind;
                for (int i = 0; i < b.onagers && odef != null && crewKind != null && trainFaction != null; i++)
                {
                    int ox = Mathf.Clamp(gateX + Mathf.RoundToInt((i - (b.onagers - 1) / 2f) * 10f) + (breachX - gateX) / 2, 6, map.Size.x - 7);
                    var oc = new IntVec3(ox, 0, Mathf.Max(6, front - 10));
                    var unit = new BattleUnit { id = nextId++, faction = mineTrain ? me : trainFaction, origin = trainFaction, def = odef, side = 0, player = mineTrain, dirX = 0f, dirZ = 1f };
                    for (int m = 0; m < 3; m++)
                    {
                        Pawn p;
                        try { p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(crewKind, trainFaction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, mustBeCapableOfViolence: true)); }
                        catch (Exception e) { Log.Warning("[Age of Migrations] onager crew: " + e.Message); continue; }
                        var cell = new IntVec3(oc.x - 1 + m, 0, oc.z - 3);
                        if (!cell.Standable(map)) CellFinder.TryFindRandomCellNear(oc, map, 6, c => c.Standable(map), out cell);
                        GenSpawn.Spawn(p, cell, map, Rot4.North);
                        if (mineTrain) { p.SetFaction(me); playerPawns.Add(p); }
                        unit.men.Add(p);
                    }
                    unit.size = unit.men.Count;
                    if (unit.size == 0) continue;
                    units.Add(unit);
                    onagers.Add(new Onager { pos = oc.ToVector3Shifted(), side = 0, unit = unit.id, next = Find.TickManager.TicksGame + 300 + i * 80 });
                }
                for (int i = 0; i < b.rams; i++)
                {
                    int rx = Mathf.Clamp(gateX + Mathf.RoundToInt((i - (b.rams - 1) / 2f) * 9f), 6, map.Size.x - 7);
                    rams.Add(new SiegeRam { pos = new Vector3(rx + 0.5f, 0f, front + 14f), side = 0, ai = !mineTrain });
                }
                // AI attackers put their biggest foot to the rams straight away
                if (!mineTrain)
                {
                    var crews = units.Where(x => x.side == 0 && !x.player && x.IsInfantry && !x.IsEngine && !x.general).OrderByDescending(x => x.size).ToList();
                    for (int i = 0; i < rams.Count && i < crews.Count; i++) rams[i].crew = crews[i].id;
                }
            }
            foreach (var p in playerPawns)
                if (p.drafter != null) p.drafter.Drafted = true;
            startTick = Find.TickManager.TicksGame;
            lookup = null;
            Patch_DrawMounted.Refresh(this);
            float[] baseMorale = { 55f, 60f, 70f, 70f, 85f };
            foreach (var u in units)
            {
                u.baseMorale = baseMorale[Mathf.Clamp(ArmyPanel.Role(u.def), 0, 4)] + (u.general ? 10f : 0f) + (u.xp - 2) * 5f;
                u.morale = u.baseMorale;
                u.lastAlive = u.size;
                int shooters = u.men.Count(p => p.equipment?.Primary?.def.IsRangedWeapon == true);
                u.ammoMax = u.ammo = shooters * 25;
                if (siege && u.side == 1 && shooters > 0) u.ammoMax = u.ammo = shooters * 45;   // the town's stores
                if (u.ammoMax > 0 && !u.player && !(siege && u.side == 1)) u.skirmish = true;
                foreach (var p in u.men) try { u.killsAtStart += p.records?.GetAsInt(RecordDefOf.KillsHumanlikes) ?? 0; } catch { }
            }

            CampaignUI.RevealAll(map);
            Find.GameEnder.gameEnding = false;
            active = true; over = false;
            if (playerPawns.Count > 0) CameraJumper.TryJump(playerPawns[0]);
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            if (siege) Messages.Message(playerAttacks
                    ? "The town lies behind its walls to the north. Take the square in its heart (the golden ring) and hold it with no defender in it, or destroy the garrison, before the time runs out. Put infantry to a battering ram by right-clicking it, then right-click the gate to push it there. Onagers shoot at will; select one and right-click the wall or an enemy to give it a mark."
                    : "You hold the town. Keep the enemy out of the square in its heart (the golden ring) until the time runs out, and keep your army alive. Your archers stand on the wall walk; your foot stands to the walls and the gate.", MessageTypeDefOf.NeutralEvent, false);
            else Messages.Message("Your army stands on the " + (playerAttacks ? "western" : "eastern") + " edge of the field. Click a unit (or its card) to select it, "
                + "right-click the ground to march there in formation, right-click an enemy to attack it. Space pauses.", MessageTypeDefOf.NeutralEvent, false);
        }

        private bool Standing(Faction f, Map map) =>
            map.mapPawns.AllPawnsSpawned.Any(p => p.Faction == f && !p.Dead && !p.Downed && p.RaceProps.Humanlike);

        public override void GameComponentTick()
        {
            if (!active) return;
            var map = Find.CurrentMap ?? Find.Maps.FirstOrDefault();
            if (map == null) return;
            int t = Tick;
            try
            {
                // the work is spread over the ticks, each unit on its own beat, so a big battle does not stutter once a second
                foreach (var u in units)
                {
                    int k = u.id * 7;
                    if ((t + k) % 60 == 0 && !u.Gone) u.Think(this, map);
                    if ((t + k) % 90 == 45 && !u.player && !u.Gone) u.Command(this, map);
                    if ((t + k) % 20 == 0 && !u.Gone) u.Drive(this, map);
                }
                if (t % 120 == 0) Patch_DrawMounted.Refresh(this);
                if (siege) SiegeBattle.Tick(this, map);
            }
            catch (Exception e) { Log.ErrorOnce("[Age of Migrations] battle: " + e, 77311); }
            if (over || t - startTick < 120) return;
            if (siege && zone.IsValid && t % 30 == 0) SiegeClock(map);
            if (over || t % 60 != 30) return;
            bool weBroken = units.Where(u => u.side == PlayerSide).All(u => u.Broken);
            bool theyBroken = units.Where(u => u.side != PlayerSide).All(u => u.Broken);
            if (weBroken || theyBroken) Finish(!weBroken);
        }

        /// <summary>The attackers in the heart of the town, with no defender among them, take it bit by bit; the defenders
        /// win it back faster. When the time is up, a garrison that still stands has held the town.</summary>
        private void SiegeClock(Map map)
        {
            int att = 0, def = 0;
            foreach (var u in units)
            {
                if (u.Gone || u.routing || u.IsEngine) continue;
                foreach (var p in u.Alive)
                    if (p.Spawned && p.Position.InHorDistOf(zone, ZoneRadius)) { if (u.side == 0) att++; else def++; }
            }
            if (att > 0 && def == 0) capture = Mathf.Min(CaptureNeed, capture + 30);
            else if (def > 0 && att == 0) capture = Mathf.Max(0, capture - 60);
            if (capture >= CaptureNeed)
            {
                Messages.Message("The attackers hold the heart of the town: it has fallen.", MessageTypeDefOf.NeutralEvent, false);
                Finish(playerAttacks);
                return;
            }
            if (TimeLeft <= 0 && units.Any(u => u.side == 1 && !u.Gone))
            {
                Messages.Message("The time is up and the garrison still stands: the town has held.", MessageTypeDefOf.NeutralEvent, false);
                Finish(!playerAttacks);
            }
        }

        private List<IntVec3> zoneCells; private IntVec3 zoneCellsFor = IntVec3.Invalid;
        public override void GameComponentUpdate()
        {
            if (!active || !siege || !zone.IsValid || Find.CurrentMap == null || WorldRendererUtility.WorldRendered) return;
            var col = capture > 0 ? Color.Lerp(new Color(1f, 0.85f, 0.35f), new Color(0.95f, 0.35f, 0.25f), capture / (float)CaptureNeed) : new Color(1f, 0.85f, 0.35f);
            if (zoneCells == null || zoneCellsFor != zone) { zoneCells = GenRadial.RadialCellsAround(zone, ZoneRadius, true).Where(c => c.InBounds(Find.CurrentMap)).ToList(); zoneCellsFor = zone; }
            GenDraw.DrawFieldEdges(zoneCells, col);
        }
    }

    /// <summary>A custom battle ends with its own message, not the vanilla "everyone is dead" ending.</summary>
    [HarmonyPatch(typeof(GameEnder), nameof(GameEnder.CheckOrUpdateGameOver))]
    public static class Patch_BattleNoGameOver
    {
        public static bool Prefix(GameEnder __instance)
        {
            if (!CustomBattle.Active) return true;
            __instance.gameEnding = false;
            return false;
        }
    }

    /// <summary>"Custom battle" on the main menu, under "New colony".</summary>
    [HarmonyPatch(typeof(OptionListingUtility), nameof(OptionListingUtility.DrawOptionListing))]
    public static class Patch_MainMenuCustomBattle
    {
        private const string Label = "Custom battle";
        public static bool Prefix(List<ListableOption> optList)
        {
            if (Current.ProgramState != ProgramState.Entry || optList == null) return true;
            if (!optList.Any(o => o.label == Label))
            {
                string newColony = "NewColony".Translate();
                int i = optList.FindIndex(o => o.label == newColony);
                if (i >= 0) optList.Insert(i + 1, new ListableOption(Label, () => Find.WindowStack.Add(new Page_CustomBattle())));
            }
            // the restyled main menu takes the list and draws it itself
            if (MainMenuStyle.capturing) { MainMenuStyle.Capture(optList); return false; }
            return true;
        }
    }
}

namespace AgeOfMigrations
{
    /// <summary>A soldier who runs off the edge of a battle map leaves the field; he does not become a caravan on the
    /// world map. He is still counted among the living when the battle is reckoned.</summary>
    [HarmonyLib.HarmonyPatch(typeof(RimWorld.Planet.CaravanExitMapUtility), nameof(RimWorld.Planet.CaravanExitMapUtility.ExitMapAndJoinOrCreateCaravan))]
    public static class Patch_BattleNoCaravans
    {
        public static bool Prefix(Verse.Pawn pawn)
        {
            var b = CustomBattle.Get;
            if (b == null || !b.active || pawn == null) return true;
            if (!pawn.Destroyed) pawn.Destroy(Verse.DestroyMode.Vanish);
            return false;
        }
    }
}
