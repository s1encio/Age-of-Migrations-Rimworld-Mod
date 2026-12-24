using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace AgeOfMigrations
{
    /// <summary>
    /// The general who leads an army. He wins skill points with every victory and spends them on five lines of skill,
    /// each a bar of five steps, as in Total War: Pharaoh: every step makes him better at that one thing.
    /// </summary>
    public class General : IExposable
    {
        public string name;
        public int level = 1, points = 1, victories;
        public List<int> skills = new List<int> { 0, 0, 0, 0, 0 };
        public const int Steps = 5;

        public static readonly string[] Lines = { "Tactics", "Siegecraft", "Logistics", "Leadership", "Plunder" };
        public static readonly string[] LineDesc =
        {
            "+5% army strength in battle for every step.",
            "+1 more siege engine built a turn for every two steps; +6% assault strength for every step.",
            "+2 movement a turn for every step.",
            "6% fewer losses in battles and assaults for every step.",
            "+60 gold taken for every step when the army wins a battle or takes a town.",
        };
        public static readonly string[] Icons = { "UI/LR_Sym_Sword", "UI/Tech/LR_Tech_Ram", "UI/Tech/LR_Tech_Road", "UI/Tech/LR_Tech_Standard", "UI/Icons/LR_Icon_Gold" };

        public void ExposeData()
        {
            Scribe_Values.Look(ref name, "name");
            Scribe_Values.Look(ref level, "level", 1);
            Scribe_Values.Look(ref points, "points", 1);
            Scribe_Values.Look(ref victories, "victories");
            Scribe_Collections.Look(ref skills, "skills", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit) { if (skills == null) skills = new List<int>(); while (skills.Count < 5) skills.Add(0); }
        }

        public float StrengthPct => skills[0] * 0.05f;
        public int BuildPoints => 1 + skills[1] / 2;
        public float AssaultPct => skills[1] * 0.06f;
        public int Move => skills[2] * 2;
        public float LossFactor => Mathf.Max(0.4f, 1f - skills[3] * 0.06f);
        public int Plunder => skills[4] * 60;
        public string Rank => level >= 8 ? "Legendary" : level >= 5 ? "Veteran" : level >= 3 ? "Seasoned" : "Untried";

        public void Spend(int line)
        {
            if (points <= 0 || skills[line] >= Steps) return;
            skills[line]++; points--;
        }

        /// <summary>A victory: a level and a skill point. The others' generals spend theirs at once.</summary>
        public void Victory(Faction f, bool player)
        {
            victories++; level++; points++;
            if (player) Messages.Message($"{name} has won a victory and gained a skill point.", MessageTypeDefOf.PositiveEvent, false);
            else
                while (points > 0 && skills.Any(s => s < Steps))
                {
                    var open = Enumerable.Range(0, 5).Where(i => skills[i] < Steps).ToList();
                    Spend(open.Contains(0) && Rand.Chance(0.4f) ? 0 : open.RandomElement());
                }
        }

        private static readonly string[] RomanNomen = { "Flavius", "Aurelius", "Valerius", "Julius", "Claudius", "Petronius", "Anicius", "Fabius", "Sextus", "Septimius" };
        private static readonly string[] RomanCognomen = { "Marcellinus", "Aetius", "Bonifatius", "Castinus", "Constantius", "Gaudentius", "Aegidius", "Litorius", "Sebastianus", "Promotus", "Timasius", "Abundantius", "Gainas", "Fravitta", "Saturninus", "Arbitio", "Victor" };
        private static readonly string[] Germanic = { "Alaric", "Athaulf", "Sigeric", "Wallia", "Theoderic", "Gaiseric", "Gunderic", "Hunila", "Fritigern", "Radagaisus", "Sarus", "Odoacer", "Childeric", "Merovech", "Hengist", "Horsa", "Aelle", "Ricimer", "Gundobad", "Vidimer", "Thiudimer", "Alatheus", "Saphrax" };
        private static readonly string[] Hunnic = { "Uldin", "Charaton", "Rua", "Octar", "Bleda", "Attila", "Ellac", "Dengizich", "Ernak", "Mundzuc", "Onegesius", "Edeco", "Balamber" };
        private static readonly string[] Persian = { "Mihr-Narseh", "Shapur", "Bahram", "Narseh", "Hormizd", "Yazdgerd", "Peroz", "Zarmihr", "Sukhra", "Shahin", "Vahram", "Andigan", "Varaz" };
        private static readonly string[] Houses = { "Suren", "Karen", "Mihran", "Ispahbudhan", "Spandiyadh", "Zik" };

        public static General Make(Faction f)
        {
            string culture = f != null ? WorldComponent_Campaign.CultureOf(f.def) : "Barbarian";
            string n;
            if (culture == "Roman") n = RomanNomen.RandomElement() + " " + RomanCognomen.RandomElement();
            else if (culture == "Persian") n = Persian.RandomElement() + " " + Houses.RandomElement();
            else if (f?.def.defName == "LR_Huns") n = Hunnic.RandomElement();
            else n = Germanic.RandomElement();
            return new General { name = n };
        }
    }

    /// <summary>The general's skills: five bars of five steps, filled with the points his victories earn.</summary>
    public class Dialog_General : Window
    {
        private readonly WorldObject_Army army;
        private static readonly Color Bronze = UIStyle.Accent, Parch = new Color(0.93f, 0.86f, 0.7f);
        private static readonly Dictionary<string, Texture2D> tex = new Dictionary<string, Texture2D>();
        public Dialog_General(WorldObject_Army a) { army = a; doCloseX = true; forcePause = true; absorbInputAroundWindow = true; closeOnClickedOutside = true; }
        public override Vector2 InitialSize => new Vector2(720f, 560f);

        private static Texture2D T(string p) { if (!tex.TryGetValue(p, out var t)) tex[p] = t = ContentFinder<Texture2D>.Get(p, false) ?? BaseContent.BadTex; return t; }

        public override void DoWindowContents(Rect inRect)
        {
            UIStyle.WindowBg(this, inRect, Margin);
            var g = army.General;
            bool mine = army.Faction == WorldComponent_Campaign.Get?.ruled;
            if (army.Faction != null) { GUI.color = army.Faction.Color; GUI.DrawTexture(new Rect(0f, 0f, 64f, 64f), army.Faction.def.FactionIcon); GUI.color = Color.white; }
            Text.Font = GameFont.Medium; GUI.color = Parch;
            Widgets.Label(new Rect(76f, 2f, 500f, 32f), g.name);
            Text.Font = GameFont.Small; GUI.color = Bronze;
            Widgets.Label(new Rect(76f, 34f, 600f, 24f), $"General of {army.Label}   ·   {g.Rank}, level {g.level}   ·   {g.victories} victor{(g.victories == 1 ? "y" : "ies")}");
            GUI.color = Color.white;
            var pr = new Rect(inRect.width - 200f, 0f, 200f, 60f);
            Widgets.DrawBoxSolid(pr, new Color(0.35f, 0.25f, 0.08f, 0.6f));
            Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = g.points > 0 ? new Color(1f, 0.85f, 0.4f) : new Color(0.7f, 0.65f, 0.6f);
            Widgets.Label(pr, $"{g.points} point{(g.points == 1 ? "" : "s")}");
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
            TooltipHandler.TipRegion(pr, "Skill points: one for every victory in the field or town taken.");

            float y = 84f;
            for (int i = 0; i < 5; i++)
            {
                var row = new Rect(0f, y, inRect.width, 80f);
                Widgets.DrawBoxSolid(row, new Color(0f, 0f, 0f, i % 2 == 0 ? 0.25f : 0.15f));
                GUI.DrawTexture(new Rect(row.x + 10f, row.y + 12f, 56f, 56f), T(General.Icons[i]), ScaleMode.ScaleToFit);
                Text.Font = GameFont.Medium; GUI.color = Parch;
                Widgets.Label(new Rect(row.x + 80f, row.y + 6f, 260f, 30f), General.Lines[i]);
                Text.Font = GameFont.Tiny; GUI.color = new Color(0.8f, 0.76f, 0.68f);
                Widgets.Label(new Rect(row.x + 80f, row.y + 38f, 260f, 40f), General.LineDesc[i]);
                Text.Font = GameFont.Small; GUI.color = Color.white;
                // the bar: five steps
                float bx = row.x + 350f, bw = 48f;
                for (int k = 0; k < General.Steps; k++)
                {
                    var seg = new Rect(bx + k * (bw + 4f), row.y + 26f, bw, 28f);
                    bool on = k < g.skills[i];
                    Widgets.DrawBoxSolid(seg, on ? new Color(0.92f, 0.72f, 0.28f) : new Color(0.12f, 0.1f, 0.08f));
                    GUI.color = on ? new Color(1f, 0.9f, 0.6f) : new Color(Bronze.r, Bronze.g, Bronze.b, 0.5f);
                    Widgets.DrawBox(seg, 1);
                    GUI.color = Color.white;
                }
                var plus = new Rect(bx + General.Steps * (bw + 4f) + 6f, row.y + 24f, 32f, 32f);
                bool can = mine && g.points > 0 && g.skills[i] < General.Steps;
                if (UIStyle.Button(plus, "+", true, true, can) && can) { g.Spend(i); SoundDefOf.Tick_High.PlayOneShotOnCamera(); }
                TooltipHandler.TipRegion(plus, can ? "Spend a point here." : g.skills[i] >= General.Steps ? "Mastered." : mine ? "No points to spend." : "Not your general.");
                y += 86f;
            }
        }
    }

    // =====================================================================================================================
    // Sieges, as in Total War: an army that reaches an enemy town besieges it. The town eats its stores; the besiegers
    // build rams (to break the gates) and onagers (to batter the walls, and to shoot in battle); then they assault, or
    // wait until hunger opens the gates.
    // =====================================================================================================================
    public static class Siege
    {
        public const int MaxRams = 2, MaxOnagers = 4;
        public const int Starving = 5;       // turns from the end of the food to the end of the garrison

        /// <summary>How many turns a besieged town has food for (3, more with granaries).</summary>
        public static int Supplies(WorldComponent_Campaign c, Settlement s)
        {
            int n = 3;
            var h = s.Faction == c.ruled ? c.HoldingOf(s) : null;
            if (h != null) n += h.Built.Count(b => b.chain == "Granary");
            else n += AITowns.Of(c, s)?.Granaries ?? 0;
            return n;
        }

        /// <summary>The whole life of a besieged town: food, then hunger until the last of its defenders is gone (8 turns).</summary>
        public static int Life(WorldComponent_Campaign c, Settlement s) => Supplies(c, s) + Starving;

        public static int TurnsBesieged(Settlement s) =>
            CampaignAI.AllArmies.Where(a => a.siegeOf == s && !a.Destroyed).Select(a => a.siegeTurns).DefaultIfEmpty(0).Max();

        /// <summary>How much of its strength a town has left under siege: all of it while the food lasts, then less every
        /// turn, nothing at the end.</summary>
        public static float Hunger(WorldComponent_Campaign c, Settlement s)
        {
            if (s == null) return 1f;
            int t = TurnsBesieged(s), food = Supplies(c, s);
            if (t <= food) return 1f;
            return Mathf.Clamp01(1f - (t - food) / (float)Starving);
        }

        public static bool CanAnnex(WorldComponent_Campaign c, WorldObject_Army a) => a.siegeOf != null && a.siegeTurns >= Life(c, a.siegeOf);

        /// <summary>The garrison has died out: the besiegers march in without a fight.</summary>
        public static void Annex(WorldComponent_Campaign c, WorldObject_Army a)
        {
            var s = a.siegeOf;
            if (s == null) return;
            foreach (var d in CampaignAI.AllArmies.Where(x => x.Faction == s.Faction && x.At == s.Tile.tileId && !x.Destroyed).ToList())
            { d.units.Clear(); CampaignAI.Scatter(c, d); }
            Take(c, a, s, 0f, "annexed after its garrison starved");
        }

        public static bool Walled(WorldComponent_Campaign c, Settlement s)
        {
            var h = s.Faction == c.ruled ? c.HoldingOf(s) : null;
            if (h != null && h.Built.Any(b => b.chain == "Walls")) return true;
            if (GameComponent_RomanCapitals.IsCapital(s, out _)) return true;
            if (h == null && AITowns.Of(c, s)?.HasWalls == true) return true;
            return !(SettlementKinds.TryGet(s, out bool camp, out _) && camp);
        }

        public static int SuppliesLeft(WorldComponent_Campaign c, WorldObject_Army a) => a.siegeOf == null ? 0 : Supplies(c, a.siegeOf) - a.siegeTurns;

        public static float Power(WorldComponent_Campaign c, WorldObject_Army a) =>
            a.Strength * (1f + Techs.Siege(a.Faction)) * (1f + 0.2f * Mathf.Min(3, a.rams) + 0.1f * a.onagers) * (1f + a.General.AssaultPct);

        public static float Defence(WorldComponent_Campaign c, WorldObject_Army a)
        {
            if (a.siegeOf == null) return 1f;
            float d = CampaignAI.Defence(c, a.siegeOf) * (1f - a.wallDamage);     // hunger is counted in CampaignAI.Defence
            return Mathf.Max(1f, d);
        }

        public static bool CanAssault(WorldComponent_Campaign c, WorldObject_Army a, out string why)
        {
            why = null;
            if (a.siegeOf == null) { why = "Not besieging."; return false; }
            if (Walled(c, a.siegeOf) && a.rams + a.onagers == 0 && a.wallDamage < 0.3f) { why = "The walls stand: build a ram or an onager first."; return false; }
            return true;
        }

        public static void Begin(WorldComponent_Campaign c, WorldObject_Army a, Settlement s)
        {
            if (a.Faction == c.ruled) WorldComponent_Campaign.DeclareWar(c.ruled, s.Faction);
            a.siegeOf = s; a.siegeTurns = 0; a.wallDamage = 0f; a.buildProgress = 0;
            a.path.Clear(); a.destination = -1; a.movesLeft = 0;
            if (a.Faction == c.ruled)
                Messages.Message($"{a.Label} lays siege to {s.Name}. Build rams or onagers to assault, or starve them out: food for {Supplies(c, s)} turns, then hunger; after {Life(c, s)} turns the garrison is gone and you can annex the town.", MessageTypeDefOf.NeutralEvent, false);
            else if (s.Faction == c.ruled)
                Find.LetterStack.ReceiveLetter("Siege of " + s.Name, $"{a.Label} of the {a.Faction.Name} has laid siege to {s.Name}. The town has food for {Supplies(c, s)} turns; then its garrison starves, and after {Life(c, s)} turns the town falls. Send an army to break the siege.", LetterDefOf.ThreatBig, s);
        }

        public static void Lift(WorldObject_Army a) { a.siegeOf = null; a.siegeTurns = 0; a.wallDamage = 0f; a.buildRams = a.buildOnagers = 0; a.buildProgress = 0; }

        public static void Assault(WorldComponent_Campaign c, WorldObject_Army a, Approach? aa = null, Approach? ad = null,
                                   List<WorldObject_Army> helpers = null, List<WorldObject_Army> inside = null)
        {
            var s = a.siegeOf;
            if (s == null) return;
            if (aa == null && ad == null && CampaignBattle.InterceptAssault(c, a)) return;   // the player chooses: fight it or auto-resolve
            // the armies in the town and those near enough to come to its aid; the besiegers' friends close by join the storm
            if (inside == null)
            {
                inside = CampaignAI.AllArmies.Where(x => x.Faction == s.Faction && x.At == s.Tile.tileId && x.units.Count > 0).ToList();
                inside.AddRange(AutoResolve.Helpers(s.Tile.tileId, s.Faction, a.Faction, inside.Concat(new[] { a })));
            }
            if (helpers == null) helpers = AutoResolve.Helpers(a.At, a.Faction, s.Faction, inside.Concat(new[] { a }));
            helpers = helpers.Where(h => !h.Destroyed && h.units.Count > 0).ToList();
            var holding = s.Faction == c.ruled ? c.HoldingOf(s) : null;
            AutoResolve.Assault(c, a, helpers, inside, holding, Approach.Balanced, Approach.Balanced, out _, out _, out float pa0, out float pd0);
            var appA = aa ?? AutoResolve.AIChoice(pa0, pd0, true);
            var appD = ad ?? AutoResolve.AIChoice(pd0, pa0, false);
            AutoResolve.Assault(c, a, helpers, inside, holding, appA, appD, out var A, out var D, out float pa, out float pd);
            var o = AutoResolve.Roll(pa, pd, appA, appD);
            AutoResolve.Losses(o, appA, appD, out float la, out float ld);
            int before = a.units.Sum(u => u.men);
            a.rams = 0;     // the rams are spent at the gates
            AutoResolve.Bleed(a.units, la * a.LossFactor, AutoResolve.Won(o), D);
            foreach (var h in helpers) { AutoResolve.Bleed(h.units, la * h.LossFactor, AutoResolve.Won(o), D); h.foughtTurn = c.turn; }
            foreach (var d in inside) AutoResolve.Bleed(d.units, ld * d.LossFactor, !AutoResolve.Won(o), A);
            if (holding != null) AutoResolve.Bleed(holding.garrison, ld, !AutoResolve.Won(o), A);
            foreach (var u in a.units.Concat(helpers.SelectMany(h => h.units)).Concat(inside.SelectMany(d => d.units)).Concat(holding?.garrison ?? new List<ArmyUnit>())) u.Blooded();
            bool mine = a.Faction == c.ruled, theirs = s.Faction == c.ruled;
            var mineO = mine ? o : AutoResolve.Mirror(o);
            if (AutoResolve.Won(o))
            {
                foreach (var d in inside.Where(d => !d.Destroyed && d.At != s.Tile.tileId).ToList())
                { if (d.units.Count == 0) CampaignAI.Scatter(c, d); else CampaignAI.Retreat(c, d, a); }
                foreach (var h in helpers.Where(h => h.units.Count == 0 && !h.Destroyed).ToList()) CampaignAI.Scatter(c, h);
                Take(c, a, s, 0f, (o == Outcome.PyrrhicVictory ? "barely stormed" : o == Outcome.TotalVictory ? "overrun" : o == Outcome.CloseVictory ? "narrowly stormed" : "stormed"));
                if (mine) Messages.Message($"{AutoResolve.Label(o)}: {before - a.units.Sum(u => u.men)} of {before} men lost.", MessageTypeDefOf.NeutralEvent, false);
                return;
            }
            // thrown back: a close defeat keeps the siege, a worse one breaks it
            bool broken = o == Outcome.Defeat || o == Outcome.TotalDefeat || a.units.Sum(u => u.men) < before * 0.3f;
            if (o == Outcome.TotalDefeat) a.units.Clear();
            if (mine || theirs)
                Find.LetterStack.ReceiveLetter(AutoResolve.Label(mineO), $"{a.Label} was thrown back from the walls of {s.Name} ({AutoResolve.Label(o).ToLower()} for the attackers) and lost {before - a.units.Sum(u => u.men)} men." + (broken ? " The siege is broken." : " The siege goes on."), AutoResolve.Won(mineO) ? LetterDefOf.PositiveEvent : LetterDefOf.NegativeEvent, s);
            foreach (var h in helpers.ToList())
            {
                if (h.units.Count == 0) { if (h.siegeOf != null) Lift(h); CampaignAI.Scatter(c, h); }
                else if (broken) { if (h.siegeOf != null) Lift(h); CampaignAI.Retreat(c, h, null); }
            }
            if (a.units.Count == 0) { Lift(a); a.Destroy(); return; }
            if (broken) { Lift(a); CampaignAI.Retreat(c, a, null); }
        }

        /// <summary>A camp is no town: overrun, it is burnt and its people scattered, and it is gone for good.</summary>
        public static bool IsCamp(Settlement s) =>
            s != null && !GameComponent_RomanCapitals.IsCapital(s, out _) && SettlementKinds.TryGet(s, out bool camp, out _) && camp;

        internal static void Take(WorldComponent_Campaign c, WorldObject_Army a, Settlement s, float loss, string how)
        {
            var old = s.Faction;
            bool mine = a.Faction == c.ruled, theirs = old == c.ruled;
            if (loss > 0f) WorldComponent_Campaign.Bleed(a, loss * a.LossFactor);
            if (mine && !c.spectator)
            {
                // your victory: the defenders are beaten out of it, and you choose what becomes of the town
                Evict(c, s, old, a);
                foreach (var o in CampaignAI.AllArmies.Where(x => x.siegeOf == s).ToList()) Lift(o);
                a.General.Victory(a.Faction, true);
                Find.WindowStack.Add(new Dialog_Conquest(c, a, s, old, a.General.Plunder, how));
                return;
            }
            // camps are taken like towns: they change hands, and stay on the map in the colours of the new masters
            if (theirs) { var h = c.HoldingOf(s); if (h != null) h.garrison.Clear(); }
            s.SetFaction(a.Faction);
            Evict(c, s, old, a);
            a.Tile = s.Tile; a.at = s.Tile.tileId;
            foreach (var o in CampaignAI.AllArmies.Where(x => x.siegeOf == s).ToList()) Lift(o);
            Territory.Invalidate();
            if (mine || theirs) c.SyncHoldings();
            a.General.Victory(a.Faction, mine);
            int plunder = a.General.Plunder;
            if (mine)
            {
                c.treasury += plunder; c.Book(plunder, $"Plunder of {s.Name}");
                Find.LetterStack.ReceiveLetter("Victory at " + s.Name, $"{a.Label} has {how} {s.Name} and taken it from the {old?.Name}." + (plunder > 0 ? $" Plunder: {plunder} gold." : ""), LetterDefOf.PositiveEvent, s);
            }
            else if (theirs) Find.LetterStack.ReceiveLetter("Fall of " + s.Name, $"The {a.Faction.Name} have {how} {s.Name}. The town is lost.", LetterDefOf.ThreatBig, s);
            else Messages.Message($"The {a.Faction.Name} have {how} {s.Name}, taking it from the {old?.Name}.", MessageTypeDefOf.NeutralEvent, false);
        }

        /// <summary>The armies that were inside a town when it fell: beaten with it, they fall back out of it, or are destroyed.</summary>
        internal static void Evict(WorldComponent_Campaign c, Settlement s, Faction old, WorldObject_Army victor)
        {
            if (old == null) return;
            foreach (var d in CampaignAI.AllArmies.Where(x => x.Faction == old && x.At == s.Tile.tileId && !x.Destroyed).ToList())
            {
                if (d.siegeOf != null) Lift(d);
                WorldComponent_Campaign.Bleed(d, Rand.Range(0.4f, 0.65f) * d.LossFactor);
                d.foughtTurn = c.turn;
                if (d.units.Count == 0) CampaignAI.Scatter(c, d);
                else CampaignAI.Retreat(c, d, victor);
            }
            if (victor != null) victor.foughtTurn = c.turn;
        }

        internal static void Raze(WorldComponent_Campaign c, WorldObject_Army a, Settlement s, string how)
        {
            var old = s.Faction;
            bool mine = a.Faction == c.ruled, theirs = old == c.ruled;
            string kind = SettlementKinds.TryGet(s, out _, out string k) ? k : "camp";
            string name = s.Name;
            var tile = s.Tile;
            foreach (var o in CampaignAI.AllArmies.Where(x => x.siegeOf == s).ToList()) Lift(o);
            if (theirs) { var h = c.HoldingOf(s); if (h != null) h.garrison.Clear(); }
            s.Destroy();
            a.Tile = tile; a.at = tile.tileId;
            Territory.Invalidate();
            if (mine || theirs) c.SyncHoldings();
            a.General.Victory(a.Faction, mine);
            int plunder = a.General.Plunder;
            if (mine)
            {
                c.treasury += plunder; c.Book(plunder, $"Plunder of {name}");
                Find.LetterStack.ReceiveLetter("Camp destroyed: " + name, $"{a.Label} has {how} the {kind} of {name}. The camp of the {old?.Name} is burnt and its people scattered." + (plunder > 0 ? $" Plunder: {plunder} gold." : ""), LetterDefOf.PositiveEvent, a);
            }
            else if (theirs) Find.LetterStack.ReceiveLetter("Camp lost: " + name, $"The {a.Faction.Name} have {how} your {kind} of {name} and burnt it to the ground.", LetterDefOf.ThreatBig, a);
            else Messages.Message($"The {a.Faction.Name} have {how} and burnt the {kind} of {name} of the {old?.Name}.", MessageTypeDefOf.NeutralEvent, false);
        }

        /// <summary>Every turn: building, bombardment, hunger; and, at the end of the stores, surrender.</summary>
        public static void EndTurn(WorldComponent_Campaign c, List<string> report)
        {
            foreach (var a in CampaignAI.AllArmies.Where(x => x.siegeOf != null).ToList())
            {
                var s = a.siegeOf;
                if (s.Destroyed || s.Faction == a.Faction || s.Faction == null || !s.Faction.HostileTo(a.Faction) || Find.WorldGrid.ApproxDistanceInTiles(a.AtTile, s.Tile) > 1.6f)
                { Lift(a); continue; }
                a.siegeTurns++;
                a.movesLeft = 0;
                // the carpenters finish one engine a turn (more under a general skilled in siegecraft), in the order asked
                for (int k = 0; k < a.General.BuildPoints + (Techs.Siege(a.Faction) >= 0.45f ? 1 : 0); k++)
                {
                    if (a.buildRams > 0) { a.buildRams--; a.rams++; }
                    else if (a.buildOnagers > 0) { a.buildOnagers--; a.onagers++; }
                    else break;
                }
                a.buildRams = Mathf.Min(a.buildRams, Mathf.Max(0, MaxRams - a.rams));
                a.buildOnagers = Mathf.Min(a.buildOnagers, Mathf.Max(0, MaxOnagers - a.onagers));
                a.buildProgress = 0;
                if (a.onagers > 0) a.wallDamage = Mathf.Min(0.6f, a.wallDamage + 0.07f * a.onagers);
                int left = SuppliesLeft(c, a), life = Life(c, s) - a.siegeTurns;
                // the food is gone: the garrison and the armies shut in with it waste away, a fifth of their first strength a turn
                if (left < 0)
                {
                    var h = s.Faction == c.ruled ? c.HoldingOf(s) : null;
                    if (h != null) foreach (var u in h.garrison) u.men = Mathf.Max(0, u.men - Mathf.CeilToInt(u.def.men / (float)Starving));
                    if (h != null) h.garrison.RemoveAll(u => u.men <= 0);
                    foreach (var d in CampaignAI.AllArmies.Where(x => x.Faction == s.Faction && x.At == s.Tile.tileId && !x.Destroyed).ToList())
                    {
                        foreach (var u in d.units) u.men = Mathf.Max(0, u.men - Mathf.CeilToInt(u.def.men / (float)Starving));
                        d.units.RemoveAll(u => u.men <= 0);
                        if (d.units.Count == 0) CampaignAI.Scatter(c, d);
                    }
                }
                string state = left > 0 ? $"food for {left} more turn(s)" : life > 0 ? $"starving: the garrison will be gone in {life} turn(s)" : "the garrison is gone";
                if (s.Faction == c.ruled) report.Add($"{s.Name} is besieged: {state}.");
                else if (a.Faction == c.ruled) report.Add(life > 0 ? $"Siege of {s.Name}: {state}." : $"Siege of {s.Name}: the garrison is gone. You can annex the town.");
                // the end: the besiegers of the AI march in; you choose when to annex
                if (life <= 0 && a.Faction != c.ruled) Annex(c, a);
            }
        }
    }

    /// <summary>The siege panel, above the army panel while the army besieges a town.</summary>
    public static class SiegeUI
    {
        private static readonly Texture2D RamTex = ContentFinder<Texture2D>.Get("UI/Icons/LR_Icon_Ram", false);
        private static readonly Texture2D OnagerTex = ContentFinder<Texture2D>.Get("UI/Icons/LR_Icon_Onager", false);
        private static readonly Color Bronze = UIStyle.Accent;

        public static void Draw(WorldComponent_Campaign c, WorldObject_Army a, Rect army)
        {
            var s = a.siegeOf;
            var r = new Rect(army.x, army.y - 128f, army.width, 122f);
            Page_ChooseFaction.Panel(r);
            try { DrawInside(c, a, s, r); }
            finally { GameComponent_TopBar.BlockClicks(r); }     // after the buttons, or it would swallow their clicks
        }

        private static void DrawInside(WorldComponent_Campaign c, WorldObject_Army a, Settlement s, Rect r)
        {
            var inner = r.ContractedBy(12f);
            Text.Font = GameFont.Medium; GUI.color = new Color(0.95f, 0.85f, 0.6f);
            Widgets.Label(new Rect(inner.x, inner.y - 2f, 400f, 30f), "SIEGE OF " + s.Name.ToUpper());
            Text.Font = GameFont.Small; GUI.color = Bronze;
            int left = Siege.SuppliesLeft(c, a);
            float pow = Siege.Power(c, a), def = Siege.Defence(c, a);
            int life = Siege.Life(c, s) - a.siegeTurns;
            Widgets.Label(new Rect(inner.x, inner.y + 28f, 520f, 22f),
                $"Turn {a.siegeTurns}   ·   " + (left > 0 ? $"their food lasts {left} more turn(s)" : life > 0 ? $"starving: garrison gone in {life} turn(s)" : "the garrison is gone") +
                $"   ·   walls {Mathf.RoundToInt(a.wallDamage * 100)}% broken   ·   {(Siege.Walled(c, s) ? "walled" : "no walls")}");
            GUI.color = Color.white;
            float odds = pow / def;
            GUI.color = odds >= 1.15f ? new Color(0.6f, 0.9f, 0.5f) : odds >= 0.9f ? new Color(0.95f, 0.85f, 0.5f) : new Color(0.95f, 0.5f, 0.4f);
            Widgets.Label(new Rect(inner.x, inner.y + 50f, 520f, 22f), $"Your strength {Mathf.RoundToInt(pow)} against their defence {Mathf.RoundToInt(def)}: " +
                (odds >= 1.4f ? "a sure victory" : odds >= 1.15f ? "a likely victory" : odds >= 0.9f ? "a close fight" : "a likely defeat"));
            GUI.color = Color.white;

            // equipment
            float ex = inner.x + 540f;
            void Equip(Texture2D tex, string label, int have, int queued, string tip, ref float x)
            {
                var er = new Rect(x, inner.y, 64f, 64f);
                Widgets.DrawBoxSolid(er, new Color(0f, 0f, 0f, 0.35f));
                if (tex != null) GUI.DrawTexture(er.ContractedBy(6f), tex);
                Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.LowerRight;
                Widgets.Label(new Rect(er.x, er.y, er.width - 4f, er.height), have.ToString());
                Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.UpperCenter;
                Widgets.Label(new Rect(er.x - 6f, er.yMax + 2f, er.width + 12f, 18f), label + (queued > 0 ? $" (+{queued})" : ""));
                Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
                TooltipHandler.TipRegion(er, tip);
                x += 74f;
            }
            Equip(RamTex, "Rams", a.rams, a.buildRams, $"Rams break the gates: +20% assault strength each. At most {Siege.MaxRams}. Spent in the assault.", ref ex);
            Equip(OnagerTex, "Onagers", a.onagers, a.buildOnagers, $"Onagers batter the walls every turn (−7% defence each) and shoot in battle (+8% strength each). At most {Siege.MaxOnagers}. They stay with the army.", ref ex);
            Text.Font = GameFont.Tiny; GUI.color = new Color(0.8f, 0.75f, 0.65f);
            int per = a.General.BuildPoints;
            bool canBuild = a.builtTurn != c.turn;
            Widgets.Label(new Rect(ex, inner.y, 130f, 64f), canBuild ? "One engine can be built this turn: it is ready at once." : "An engine was built this turn. Build another next turn.");
            Text.Font = GameFont.Small; GUI.color = Color.white;

            // orders
            bool mine = a.Faction == c.ruled;
            if (!mine) return;
            float bx = inner.xMax - 360f, by = inner.yMax - 30f;
            var rr = new Rect(bx, by, 84f, 30f); var orr = new Rect(bx + 90f, by, 96f, 30f);
            bool ramOk = canBuild && a.rams < Siege.MaxRams, onaOk = canBuild && a.onagers < Siege.MaxOnagers;
            if (UIStyle.Button(rr, "+ Ram", true, true, ramOk) && ramOk)
            { a.rams++; a.builtTurn = c.turn; SoundDefOf.Click.PlayOneShotOnCamera(); Messages.Message($"{a.Label} builds a battering ram.", MessageTypeDefOf.SilentInput, false); }
            if (UIStyle.Button(orr, "+ Onager", true, true, onaOk) && onaOk)
            { a.onagers++; a.builtTurn = c.turn; SoundDefOf.Click.PlayOneShotOnCamera(); Messages.Message($"{a.Label} builds an onager.", MessageTypeDefOf.SilentInput, false); }
            TooltipHandler.TipRegion(rr, a.rams >= Siege.MaxRams ? $"At most {Siege.MaxRams} rams." : !canBuild ? "One engine a turn: build another next turn." : "Build a battering ram.");
            TooltipHandler.TipRegion(orr, a.onagers >= Siege.MaxOnagers ? $"At most {Siege.MaxOnagers} onagers." : !canBuild ? "One engine a turn: build another next turn." : "Build an onager.");
            var ar = new Rect(bx + 192f, by, 84f, 30f);
            if (Siege.CanAnnex(c, a))
            {
                if (UIStyle.Button(ar, "Annex")) Siege.Annex(c, a);
                TooltipHandler.TipRegion(ar, "The garrison has starved: march in without a fight.");
            }
            else
            {
                bool can = Siege.CanAssault(c, a, out string why);
                if (UIStyle.Button(ar, "Assault", true, true, can) && can) Siege.Assault(c, a);
                TooltipHandler.TipRegion(ar, can ? "Storm the town now, or keep the siege and starve them out." : why);
            }
            if (UIStyle.Button(new Rect(bx + 282f, by, 78f, 30f), "Lift")) Siege.Lift(a);
        }
    }
}
