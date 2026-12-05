using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.Sound;
using RimWorld.Planet;

namespace AgeOfMigrations
{
    // =====================================================================================================================
    // Battles fought by units, as in Total War: the men of a battalion are selected together, march to their places in a
    // formation, and attack the men of another unit. The battle screen has its own interface: the balance of power along
    // the top, the unit cards and orders along the bottom, a banner over every unit, and the time controls.
    // =====================================================================================================================

    public class BattleUnit : IExposable
    {
        public int id, side, size;
        public Faction faction, origin;
        public CampaignUnitDef def;
        public List<Pawn> men = new List<Pawn>();
        public bool player, loose;
        public int order;            // 0 holding, 1 marching, 2 attacking
        public IntVec3 dest;
        public float dirX = 1f, dirZ;
        public int target = -1;
        private Dictionary<Pawn, IntVec3> slots;

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id"); Scribe_Values.Look(ref side, "side"); Scribe_Values.Look(ref size, "size");
            Scribe_References.Look(ref faction, "faction"); Scribe_References.Look(ref origin, "origin");
            Scribe_Defs.Look(ref def, "def");
            Scribe_Collections.Look(ref men, "men", LookMode.Reference);
            Scribe_Values.Look(ref player, "player"); Scribe_Values.Look(ref loose, "loose");
            Scribe_Values.Look(ref order, "order"); Scribe_Values.Look(ref dest, "dest");
            Scribe_Values.Look(ref dirX, "dirX", 1f); Scribe_Values.Look(ref dirZ, "dirZ");
            Scribe_Values.Look(ref target, "target", -1);
            if (Scribe.mode == LoadSaveMode.PostLoadInit) { if (men == null) men = new List<Pawn>(); men.RemoveAll(p => p == null); }
        }

        public static bool Standing(Pawn p) => p != null && !p.Dead && !p.Downed && p.Spawned;
        public List<Pawn> Alive => men.Where(Standing).ToList();
        public int AliveCount => men.Count(Standing);
        public bool Gone => AliveCount == 0;
        public string Label => def?.LabelCap ?? "Unit";
        public string Symbol => def != null ? ArmyPanel.Symbol(def) : "Sword";
        public bool Ranged(Pawn p) => p.equipment?.Primary?.def.IsRangedWeapon == true;

        public Vector3 Center
        {
            get
            {
                var a = Alive;
                if (a.Count == 0) return men.FirstOrDefault()?.DrawPos ?? Vector3.zero;
                var v = Vector3.zero;
                foreach (var p in a) v += p.DrawPos;
                return v / a.Count;
            }
        }

        public string OrderText(CustomBattle b)
        {
            if (Gone) return "Destroyed";
            switch (order)
            {
                case 1: return "Marching";
                case 2: var t = b.UnitById(target); return t != null ? "Attacking " + t.Label : "Attacking";
                default: return "Holding";
            }
        }

        /// <summary>Ranks and files around a centre, facing a direction: infantry three deep, archers and horse two.</summary>
        public float Width(int n) => Mathf.CeilToInt(n / (float)Ranks(n)) * Spacing;
        private int Ranks(int n) => n <= 4 ? 1 : def?.kind == "Infantry" ? 3 : 2;
        private float Spacing => (loose ? 2f : 1f) + (def?.kind == "Cavalry" ? 1f : 0f);

        public void OrderMove(IntVec3 centre, Vector2 dir, Map map)
        {
            var alive = Alive;
            if (alive.Count == 0) return;
            if (dir.sqrMagnitude < 0.01f) dir = new Vector2(dirX, dirZ);
            dir.Normalize();
            dirX = dir.x; dirZ = dir.y;
            var right = new Vector2(dir.y, -dir.x);
            int n = alive.Count, ranks = Ranks(n), files = Mathf.CeilToInt(n / (float)ranks);
            float sp = Spacing;
            var used = new HashSet<IntVec3>();
            var cells = new List<IntVec3>();
            for (int i = 0; i < n; i++)
            {
                float f = (i % files - (files - 1) / 2f) * sp, r = (i / files) * sp;
                var v = new Vector2(centre.x, centre.z) + right * f - dir * r;
                var c = new IntVec3(Mathf.RoundToInt(v.x), 0, Mathf.RoundToInt(v.y)).ClampInsideMap(map);
                if (!c.Standable(map) || used.Contains(c))
                    if (!CellFinder.TryFindRandomCellNear(c, map, 3, x => x.Standable(map) && !used.Contains(x), out c)) c = centre;
                used.Add(c); cells.Add(c);
            }
            // each place goes to the nearest man still without one, so files do not cross
            slots = new Dictionary<Pawn, IntVec3>();
            var free = new List<Pawn>(alive);
            foreach (var c in cells)
            {
                var p = free.OrderBy(x => x.Position.DistanceToSquared(c)).First();
                free.Remove(p);
                slots[p] = c;
            }
            dest = centre; order = 1; target = -1;
            foreach (var kv in slots) Go(kv.Key, kv.Value);
        }

        public void OrderAttack(BattleUnit foe)
        {
            if (foe == null || foe.Gone) return;
            target = foe.id; order = 2; slots = null;
            foreach (var p in Alive) Strike(p, foe.Alive);
        }

        public void Halt()
        {
            order = 0; slots = null; target = -1;
            foreach (var p in Alive) p.jobs?.EndCurrentJob(JobCondition.InterruptForced);
        }

        private static void Go(Pawn p, IntVec3 c)
        {
            if (p.CurJobDef == JobDefOf.Goto && p.CurJob.targetA.Cell == c) return;
            var job = JobMaker.MakeJob(JobDefOf.Goto, c);
            job.locomotionUrgency = LocomotionUrgency.Jog;
            job.playerForced = true;
            p.jobs.TryTakeOrderedJob(job, JobTag.DraftedOrder);
        }

        private void Strike(Pawn p, List<Pawn> foes)
        {
            if (foes.Count == 0) return;
            var cur = p.CurJob?.targetA.Thing as Pawn;
            if ((p.CurJobDef == JobDefOf.AttackMelee || p.CurJobDef == JobDefOf.AttackStatic) && cur != null && foes.Contains(cur)) return;
            var t = foes.OrderBy(x => x.Position.DistanceToSquared(p.Position)).First();
            var job = JobMaker.MakeJob(Ranged(p) ? JobDefOf.AttackStatic : JobDefOf.AttackMelee, t);
            job.playerForced = true;
            p.jobs.TryTakeOrderedJob(job, JobTag.DraftedOrder);
        }

        /// <summary>Keeps the men at their orders. Runs a few times a second for your units.</summary>
        public void Drive(CustomBattle b)
        {
            var alive = Alive;
            if (alive.Count == 0) return;
            foreach (var p in alive)
                if (p.drafter != null && !p.drafter.Drafted && !p.InMentalState) p.drafter.Drafted = true;
            if (order == 1)
            {
                if (slots == null) { OrderMove(dest, new Vector2(dirX, dirZ), alive[0].Map); return; }
                bool there = true;
                foreach (var p in alive)
                {
                    if (!slots.TryGetValue(p, out var c)) continue;
                    if (p.Position.DistanceTo(c) > 1.5f) { there = false; Go(p, c); }
                }
                if (there) { order = 0; slots = null; }
            }
            else if (order == 2)
            {
                var foe = b.UnitById(target);
                var foes = foe?.Alive;
                if (foes == null || foes.Count == 0) { order = 0; target = -1; return; }
                foreach (var p in alive) Strike(p, foes);
            }
        }
    }

    [StaticConstructorOnStartup]
    public static class BattleUI
    {
        private static readonly Texture2D CardTex = ContentFinder<Texture2D>.Get("UI/LR_UnitCard", false);
        private static readonly Texture2D PanelTex = ContentFinder<Texture2D>.Get("UI/LR_ProvPanel", false);
        private static readonly Texture2D TopTex = ContentFinder<Texture2D>.Get("UI/LR_TopBar", false);
        private static readonly Dictionary<string, Texture2D> Sym = new Dictionary<string, Texture2D>
        {
            { "Spear", ContentFinder<Texture2D>.Get("UI/LR_Sym_Spear", false) }, { "Sword", ContentFinder<Texture2D>.Get("UI/LR_Sym_Sword", false) },
            { "Bow", ContentFinder<Texture2D>.Get("UI/LR_Sym_Bow", false) }, { "Horse", ContentFinder<Texture2D>.Get("UI/LR_Sym_Horse", false) },
        };
        private static readonly Texture2D Green = SolidColorMaterials.NewSolidColorTexture(new Color(0.42f, 0.72f, 0.32f));
        private static readonly Texture2D Red = SolidColorMaterials.NewSolidColorTexture(new Color(0.78f, 0.25f, 0.2f));
        private static readonly Texture2D Ally = SolidColorMaterials.NewSolidColorTexture(new Color(0.35f, 0.55f, 0.85f));
        private static readonly Color Bronze = new Color(0.82f, 0.64f, 0.32f);

        /// <summary>The screen areas the battle interface covered last frame: map clicks there are not passed to the map.</summary>
        private static readonly List<Rect> covered = new List<Rect>(), covering = new List<Rect>();
        private static float lastCardClick; private static int lastCardId = -1;

        public static bool MouseOverUI()
        {
            var m = UI.MousePositionOnUIInverted;
            return covered.Any(r => r.Contains(m));
        }
        private static void Cover(Rect r) => covering.Add(r);

        public static List<BattleUnit> Selected(CustomBattle b) =>
            b.Mine.Where(u => u.men.Any(p => p != null && Find.Selector.IsSelected(p))).ToList();

        public static void SelectUnit(BattleUnit u, bool add)
        {
            if (!add) Find.Selector.ClearSelection();
            Patch_SelectWholeUnit.busy = true;
            try { foreach (var p in u.Alive) if (!Find.Selector.IsSelected(p)) Find.Selector.Select(p, false); }
            finally { Patch_SelectWholeUnit.busy = false; }
        }

        public static BattleUnit EnemyAt(CustomBattle b, IntVec3 c)
        {
            BattleUnit best = null; float bd = 2.3f * 2.3f;
            foreach (var u in b.Enemies)
                foreach (var p in u.Alive)
                {
                    float d = (p.Position - c).LengthHorizontalSquared;
                    if (d < bd) { bd = d; best = u; }
                }
            return best;
        }

        /// <summary>Right-click with units selected: attack the enemy unit under the cursor, or march there in line abreast.</summary>
        public static void Command(CustomBattle b, List<BattleUnit> sel, IntVec3 cell, Map map)
        {
            var foe = EnemyAt(b, cell);
            if (foe != null)
            {
                foreach (var u in sel) u.OrderAttack(foe);
                SoundDefOf.Tick_High.PlayOneShotOnCamera();
                return;
            }
            var avg = Vector3.zero;
            foreach (var u in sel) avg += u.Center;
            avg /= sel.Count;
            var dir = new Vector2(cell.x - avg.x, cell.z - avg.z);
            if (dir.magnitude < 3f) dir = new Vector2(sel[0].dirX, sel[0].dirZ);
            dir.Normalize();
            var right = new Vector2(dir.y, -dir.x);
            var order = sel.OrderBy(u => Vector2.Dot(new Vector2(u.Center.x - avg.x, u.Center.z - avg.z), right)).ToList();
            float total = order.Sum(u => u.Width(u.AliveCount) + 2f), x = -total / 2f;
            foreach (var u in order)
            {
                float w = u.Width(u.AliveCount) + 2f;
                var c = new Vector2(cell.x, cell.z) + right * (x + w / 2f);
                u.OrderMove(new IntVec3(Mathf.RoundToInt(c.x), 0, Mathf.RoundToInt(c.y)).ClampInsideMap(map), dir, map);
                x += w;
            }
            SoundDefOf.Tick_Low.PlayOneShotOnCamera();
        }

        public static void OnGUI(CustomBattle b)
        {
            if (b == null) return;
            covering.Clear();
            try
            {
                if (Find.MainTabsRoot.OpenTab == MainButtonDefOf.Inspect) Find.MainTabsRoot.EscapeCurrentTab(false);
                var map = Find.CurrentMap;
                if (map != null && !WorldRendererUtility.WorldRendered) Banners(b, map);
                TopBar(b);
                var sel = Selected(b);
                Cards(b, sel);
                TimeControls(b);
                Keys(b, sel, map);
            }
            catch (Exception e) { Log.ErrorOnce("[Age of Migrations] battle interface: " + e, 77312); }
            covered.Clear(); covered.AddRange(covering);
        }

        // ------------------------------------------------------------------------------------------------ banners
        private static void Banners(CustomBattle b, Map map)
        {
            var sel = Selected(b);
            foreach (var u in b.units)
            {
                if (u.Gone) continue;
                var pos = u.Center; pos.z += 2.2f;
                Vector2 s = pos.MapToUIPosition();
                var r = new Rect(s.x - 13f, s.y - 34f, 26f, 30f);
                if (r.xMax < 0 || r.x > UI.screenWidth || r.yMax < 0 || r.y > UI.screenHeight) continue;
                bool mine = u.player, friend = u.side == b.PlayerSide;
                var col = (u.origin ?? u.faction)?.Color ?? Color.gray;
                Widgets.DrawBoxSolid(r, new Color(0.08f, 0.07f, 0.06f, 0.85f));
                Widgets.DrawBoxSolid(new Rect(r.x + 2f, r.y + 2f, r.width - 4f, 6f), col);
                if (Sym.TryGetValue(u.Symbol, out var st) && st != null) GUI.DrawTexture(new Rect(r.x + 3f, r.y + 8f, 20f, 20f), st);
                GUI.color = mine ? (sel.Contains(u) ? new Color(1f, 0.85f, 0.35f) : Bronze) : friend ? new Color(0.45f, 0.65f, 1f) : new Color(0.9f, 0.3f, 0.25f);
                Widgets.DrawBox(r, sel.Contains(u) ? 2 : 1);
                GUI.color = Color.white;
                var bar = new Rect(r.x, r.yMax + 1f, r.width, 4f);
                Widgets.FillableBar(bar, (float)u.AliveCount / Mathf.Max(1, u.size), mine ? Green : friend ? Ally : Red, BaseContent.BlackTex, false);
                var hit = new Rect(r.x, r.y, r.width, r.height + 6f);
                Cover(hit);
                TooltipHandler.TipRegion(hit, $"{u.Label} ({(u.origin ?? u.faction)?.Name})\n{u.AliveCount}/{u.size} men  ·  {u.OrderText(b)}"
                    + (mine ? "\n\nClick to select." : friend ? "\n\nAn allied unit." : "\n\nRight-click with your units selected to attack it."));
                var e = Event.current;
                if (e.type == EventType.MouseDown && Mouse.IsOver(hit))
                {
                    if (e.button == 0 && mine) { SelectUnit(u, e.shift); e.Use(); }
                    else if (e.button == 1 && !friend && sel.Count > 0) { foreach (var m in sel) m.OrderAttack(u); SoundDefOf.Tick_High.PlayOneShotOnCamera(); e.Use(); }
                }
            }
        }

        // ------------------------------------------------------------------------------------------------ balance of power
        private static void TopBar(CustomBattle b)
        {
            const float W = 620f, H = 62f;
            var r = new Rect((UI.screenWidth - W) / 2f, 4f, W, H);
            Cover(r);
            if (TopTex != null) GUI.DrawTexture(r, TopTex); else Page_ChooseFaction.Panel(r);
            int ours = b.units.Where(u => u.side == b.PlayerSide).Sum(u => u.AliveCount);
            int theirs = b.Enemies.Sum(u => u.AliveCount);
            var me = b.Mine.FirstOrDefault()?.origin;
            var foe = b.Enemies.FirstOrDefault()?.origin;
            if (me != null) { GUI.color = me.Color; GUI.DrawTexture(new Rect(r.x + 26f, r.y + 10f, 36f, 36f), me.def.FactionIcon, ScaleMode.ScaleToFit); }
            if (foe != null) { GUI.color = foe.Color; GUI.DrawTexture(new Rect(r.xMax - 62f, r.y + 10f, 36f, 36f), foe.def.FactionIcon, ScaleMode.ScaleToFit); }
            GUI.color = Color.white;
            var bar = new Rect(r.x + 76f, r.y + 22f, W - 152f, 14f);
            Widgets.DrawBoxSolid(bar, Color.black);
            float frac = ours + theirs > 0 ? (float)ours / (ours + theirs) : 0.5f;
            GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * frac, bar.height), Green);
            GUI.DrawTexture(new Rect(bar.x + bar.width * frac, bar.y, bar.width * (1f - frac), bar.height), Red);
            GUI.color = Bronze; Widgets.DrawBox(bar, 1); GUI.color = Color.white;
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.MiddleLeft; Widgets.Label(new Rect(bar.x, bar.yMax, 200f, 22f), $"{ours} men");
            Text.Anchor = TextAnchor.MiddleRight; Widgets.Label(new Rect(bar.xMax - 200f, bar.yMax, 200f, 22f), $"{theirs} men");
            int secs = Mathf.Max(0, (Find.TickManager.TicksGame - b.startTick) / 60);
            Text.Anchor = TextAnchor.MiddleCenter; GUI.color = Bronze;
            Widgets.Label(new Rect(bar.x, bar.yMax, bar.width, 22f), $"{secs / 60}:{secs % 60:00}");
            Widgets.Label(new Rect(bar.x, r.y + 1f, bar.width, 22f), b.playerAttacks ? "You are attacking" : "You are defending");
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
            TooltipHandler.TipRegion(bar, "The balance of power: men still standing on your side and on the enemy's.");
        }

        // ------------------------------------------------------------------------------------------------ unit cards and orders
        private static void Cards(CustomBattle b, List<BattleUnit> sel)
        {
            var mine = b.Mine.ToList();
            if (mine.Count == 0) return;
            const float cw = 76f, ch = 108f, gap = 6f;
            float pw = mine.Count * (cw + gap) - gap + 32f;
            var panel = new Rect((UI.screenWidth - pw) / 2f, UI.screenHeight - ch - 30f, pw, ch + 26f);
            Cover(panel);
            if (PanelTex != null) GUI.DrawTexture(panel, PanelTex); else Page_ChooseFaction.Panel(panel);
            for (int i = 0; i < mine.Count; i++)
            {
                var u = mine[i];
                var r = new Rect(panel.x + 16f + i * (cw + gap), panel.y + 12f, cw, ch);
                if (CardTex != null) GUI.DrawTexture(r, CardTex); else Widgets.DrawBoxSolid(r, new Color(0.2f, 0.17f, 0.13f));
                var face = u.Alive.FirstOrDefault() ?? u.men.FirstOrDefault();
                if (face != null)
                    GUI.DrawTexture(new Rect(r.x + 4f, r.y + 6f, cw - 8f, cw - 2f), PortraitsCache.Get(face, new Vector2(cw - 8f, cw - 2f), Rot4.South, default(Vector3), 1.05f));
                if (Sym.TryGetValue(u.Symbol, out var st) && st != null) GUI.DrawTexture(new Rect(r.xMax - 24f, r.y + 3f, 21f, 21f), st);
                Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.UpperCenter;
                Widgets.Label(new Rect(r.x + 1f, r.y + cw + 2f, r.width - 2f, 16f), u.Label.Truncate(cw - 4f));
                Widgets.FillableBar(new Rect(r.x + 5f, r.yMax - 13f, r.width - 10f, 8f), (float)u.AliveCount / Mathf.Max(1, u.size), Green, BaseContent.BlackTex, false);
                Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
                if (u.Gone) { Widgets.DrawBoxSolid(r, new Color(0f, 0f, 0f, 0.6f)); }
                if (sel.Contains(u)) { GUI.color = new Color(1f, 0.85f, 0.35f); Widgets.DrawBox(r.ExpandedBy(2f), 2); GUI.color = Color.white; }
                else if (Mouse.IsOver(r)) Widgets.DrawHighlight(r);
                TooltipHandler.TipRegion(r, $"{u.Label}\n{u.AliveCount}/{u.size} men  ·  {u.OrderText(b)}\n\nClick to select, shift-click to add, double-click to look at it.");
                if (!u.Gone && Widgets.ButtonInvisible(r))
                {
                    SelectUnit(u, Event.current.shift);
                    if (lastCardId == u.id && Time.realtimeSinceStartup - lastCardClick < 0.35f) CameraJumper.TryJump(u.Alive[0]);
                    lastCardId = u.id; lastCardClick = Time.realtimeSinceStartup;
                    SoundDefOf.Tick_High.PlayOneShotOnCamera();
                }
            }

            // the orders, above the cards
            var row = new Rect(panel.x, panel.y - 36f, Mathf.Max(panel.width, 560f), 32f);
            row.x = (UI.screenWidth - row.width) / 2f;
            Cover(row);
            float bw = (row.width - 4f * 6f) / 5f, x = row.x;
            bool any = sel.Count > 0;
            bool Btn(string label, string tip)
            {
                var br = new Rect(x, row.y, bw, row.height);
                x += bw + 6f;
                TooltipHandler.TipRegion(br, tip);
                return Widgets.ButtonText(br, label, true, true, any || label == "Select all");
            }
            if (Btn("Halt (H)", "Stop where they stand.") && any) foreach (var u in sel) u.Halt();
            if (Btn("Charge (C)", "Attack the nearest enemy unit.") && any) Charge(b, sel);
            bool loose = any && sel.All(u => u.loose);
            if (Btn(loose ? "Close order (F)" : "Loose order (F)", "Spread the ranks out against arrows, or close them up for the melee.") && any)
                foreach (var u in sel) u.loose = !loose;
            bool fire = any && sel.All(u => u.Alive.All(p => p.drafter?.FireAtWill != false));
            if (Btn(fire ? "Hold fire" : "Fire at will", "Whether missile troops shoot at enemies in range on their own.") && any)
                foreach (var u in sel) foreach (var p in u.Alive) if (p.drafter != null) p.drafter.FireAtWill = !fire;
            if (Btn("Select all", "Select your whole army (Ctrl+A)."))
            {
                Find.Selector.ClearSelection();
                foreach (var u in b.Mine) SelectUnit(u, true);
            }
        }

        private static void Charge(CustomBattle b, List<BattleUnit> sel)
        {
            foreach (var u in sel)
            {
                var c = u.Center;
                var foe = b.Enemies.Where(e => !e.Gone).OrderBy(e => (e.Center - c).sqrMagnitude).FirstOrDefault();
                if (foe != null) u.OrderAttack(foe);
            }
            SoundDefOf.Tick_High.PlayOneShotOnCamera();
        }

        // ------------------------------------------------------------------------------------------------ time
        private static readonly TimeSpeed[] Speeds = { TimeSpeed.Paused, TimeSpeed.Normal, TimeSpeed.Fast, TimeSpeed.Superfast };
        private static void TimeControls(CustomBattle b)
        {
            var r = new Rect(UI.screenWidth - 196f, UI.screenHeight - 84f, 184f, 72f);
            Cover(r);
            Page_ChooseFaction.Panel(r);
            for (int i = 0; i < Speeds.Length; i++)
            {
                var br = new Rect(r.x + 10f + i * 42f, r.y + 8f, 38f, 26f);
                if (Find.TickManager.CurTimeSpeed == Speeds[i]) Widgets.DrawBoxSolid(br, new Color(0.55f, 0.4f, 0.15f, 0.8f));
                var tex = TexButton.SpeedButtonTextures[(int)Speeds[i]];
                if (Widgets.ButtonImage(br.ContractedBy(3f), tex)) { Find.TickManager.CurTimeSpeed = Speeds[i]; SoundDefOf.Click.PlayOneShotOnCamera(); }
            }
            if (Widgets.ButtonText(new Rect(r.x + 10f, r.y + 40f, r.width - 20f, 24f), b.over ? "Leave the field" : "Concede the battle"))
            {
                if (b.over) GenScene.GoToMainMenu();
                else Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("Concede the battle and return to the main menu?", () => GenScene.GoToMainMenu(), true));
            }
        }

        private static void Keys(CustomBattle b, List<BattleUnit> sel, Map map)
        {
            var e = Event.current;
            if (KeyBindingDefOf.TogglePause.KeyDownEvent) { Find.TickManager.TogglePaused(); e.Use(); return; }
            if (KeyBindingDefOf.TimeSpeed_Normal.KeyDownEvent) { Find.TickManager.CurTimeSpeed = TimeSpeed.Normal; e.Use(); return; }
            if (KeyBindingDefOf.TimeSpeed_Fast.KeyDownEvent) { Find.TickManager.CurTimeSpeed = TimeSpeed.Fast; e.Use(); return; }
            if (KeyBindingDefOf.TimeSpeed_Superfast.KeyDownEvent) { Find.TickManager.CurTimeSpeed = TimeSpeed.Superfast; e.Use(); return; }
            if (e.type != EventType.KeyDown || Find.WindowStack.WindowsForcePause) return;
            if (e.keyCode == KeyCode.A && e.control) { Find.Selector.ClearSelection(); foreach (var u in b.Mine) SelectUnit(u, true); e.Use(); }
            else if (sel.Count == 0) return;
            else if (e.keyCode == KeyCode.H) { foreach (var u in sel) u.Halt(); e.Use(); }
            else if (e.keyCode == KeyCode.C) { Charge(b, sel); e.Use(); }
            else if (e.keyCode == KeyCode.F) { bool loose = sel.All(u => u.loose); foreach (var u in sel) u.loose = !loose; e.Use(); }
        }
    }

    // ---------------------------------------------------------------------------------------------------- patches

    /// <summary>Clicking one man of your unit selects the whole unit.</summary>
    [HarmonyPatch(typeof(Selector), nameof(Selector.Select))]
    public static class Patch_SelectWholeUnit
    {
        public static bool busy;
        public static void Postfix(object __0)
        {
            if (busy || !CustomBattle.Active || !(__0 is Pawn p)) return;
            var u = CustomBattle.Get.UnitOf(p);
            if (u == null || !u.player) return;
            busy = true;
            try { foreach (var m in u.Alive) if (m != p && !Find.Selector.IsSelected(m)) Find.Selector.Select(m, false); }
            finally { busy = false; }
        }
    }

    /// <summary>Right-click orders units instead of single men; clicks on the battle interface do not reach the map.</summary>
    [HarmonyPatch(typeof(Selector), nameof(Selector.SelectorOnGUI))]
    public static class Patch_BattleClicks
    {
        public static bool Prefix()
        {
            if (!CustomBattle.Active) return true;
            var e = Event.current;
            if (e.isMouse && BattleUI.MouseOverUI()) return false;
            if (e.type == EventType.MouseDown && e.button == 1)
            {
                var b = CustomBattle.Get;
                var sel = BattleUI.Selected(b);
                var map = Find.CurrentMap;
                if (sel.Count > 0 && map != null)
                {
                    var cell = UI.MouseCell();
                    if (cell.InBounds(map)) BattleUI.Command(b, sel, cell, map);
                    e.Use();
                    return false;
                }
            }
            return true;
        }
    }

    /// <summary>No inspector window, colonist bar or alerts during a battle: the battle interface replaces them.</summary>
    [HarmonyPatch(typeof(MainTabsRoot), nameof(MainTabsRoot.SetCurrentTab))]
    public static class Patch_BattleNoInspector
    {
        public static bool Prefix(MainButtonDef __0) => !(CustomBattle.Active && __0 == MainButtonDefOf.Inspect);
    }

    [HarmonyPatch(typeof(ColonistBar), nameof(ColonistBar.ColonistBarOnGUI))]
    public static class Patch_BattleNoColonistBar
    {
        public static bool Prefix() => !CustomBattle.Active;
    }

    [HarmonyPatch(typeof(AlertsReadout), nameof(AlertsReadout.AlertsReadoutOnGUI))]
    public static class Patch_BattleNoAlerts
    {
        public static bool Prefix() => !CustomBattle.Active;
    }
}
