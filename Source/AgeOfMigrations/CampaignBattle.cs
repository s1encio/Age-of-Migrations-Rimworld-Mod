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
    // =====================================================================================================================
    // Battles on the campaign map, as in Total War: when your army meets an enemy (or an enemy meets yours), or a town is
    // stormed, you choose: fight the battle yourself on a battle map, or let it be auto-resolved. A fought battle uses the
    // custom battle engine; afterwards the men left standing are written back to the armies.
    // =====================================================================================================================

    public class PendingBattle
    {
        public WorldObject_Army attacker;
        public List<WorldObject_Army> defenders = new List<WorldObject_Army>();
        public Settlement town;                     // an assault on this town
        public Dictionary<WorldObject_Army, int> menBefore = new Dictionary<WorldObject_Army, int>();   // the men each army took into the battle
        public Holding garrison;                    // your garrison fights in it
        public Approach approach = Approach.Balanced;   // how your general fights it, if it is auto-resolved
        public List<WorldObject_Army> allies = new List<WorldObject_Army>();   // armies near the attacker that join it
        public BattleSetup setup;
        public List<(BattleSlot slot, WorldObject_Army army, Holding holding)> slots = new List<(BattleSlot, WorldObject_Army, Holding)>();
        public Map map;
        public MapParent parent;
        public bool Assault => town != null;
    }

    public static class CampaignBattle
    {
        public static PendingBattle current;
        private static readonly Queue<PendingBattle> queue = new Queue<PendingBattle>();
        internal static bool resolving;
        public static bool Busy => current != null || queue.Count > 0;
        public static bool Fighting => current?.map != null;

        private static bool Involves(WorldComponent_Campaign c, params Faction[] fs) => c?.ruled != null && fs.Any(f => f == c.ruled);

        /// <summary>Two armies meet. Returns true if the battle was taken over (the player will choose).</summary>
        public static bool InterceptField(WorldComponent_Campaign c, WorldObject_Army att, WorldObject_Army def)
        {
            if (resolving || !Involves(c, att.Faction, def.Faction)) return false;
            if (queue.Any(p => p.attacker == att) || current?.attacker == att) return true;
            att.movesLeft = 0;
            var p = new PendingBattle { attacker = att };
            p.defenders.Add(def);
            // every army within reach joins its side, as in Total War
            p.allies = AgeOfMigrations.AutoResolve.Helpers(att.At, att.Faction, def.Faction, new[] { att, def });
            p.defenders.AddRange(AgeOfMigrations.AutoResolve.Helpers(def.At, def.Faction, att.Faction, new[] { att, def }.Concat(p.allies)));
            queue.Enqueue(p);
            return true;
        }

        /// <summary>A town is stormed. Returns true if the battle was taken over.</summary>
        public static bool InterceptAssault(WorldComponent_Campaign c, WorldObject_Army a)
        {
            var s = a.siegeOf;
            if (resolving || s == null || !Involves(c, a.Faction, s.Faction)) return false;
            if (queue.Any(p => p.attacker == a) || current?.attacker == a) return true;
            a.movesLeft = 0;
            var p = new PendingBattle { attacker = a, town = s };
            p.defenders.AddRange(CampaignAI.AllArmies.Where(x => x.Faction == s.Faction && x.At == s.Tile.tileId && x.units.Count > 0));
            p.defenders.AddRange(AgeOfMigrations.AutoResolve.Helpers(s.Tile.tileId, s.Faction, a.Faction, p.defenders.Concat(new[] { a })));
            p.allies = AgeOfMigrations.AutoResolve.Helpers(a.At, a.Faction, s.Faction, p.defenders.Concat(new[] { a }));
            if (s.Faction == c.ruled) p.garrison = c.HoldingOf(s);
            queue.Enqueue(p);
            return true;
        }

        /// <summary>Every frame on the campaign map: put the next battle before the player.</summary>
        public static void Update()
        {
            if (current != null || queue.Count == 0) return;
            if (Find.WindowStack.IsOpen<Dialog_PreBattle>()) return;
            current = queue.Dequeue();
            if (current.attacker == null || current.attacker.Destroyed || (current.Assault ? current.town.Destroyed : current.defenders.All(d => d.Destroyed)))
            { current = null; return; }
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            CameraJumper.TryJump(current.attacker);
            Find.WindowStack.Add(new Dialog_PreBattle(current));
        }

        public static void AutoResolve(PendingBattle p)
        {
            var c = WorldComponent_Campaign.Get;
            resolving = true;
            try
            {
                // your side fights as you chose; the other side's general chooses for himself
                bool youAttack = p.attacker.Faction == c.ruled;
                var allies = p.allies.Where(x => !x.Destroyed && x.units.Count > 0).ToList();
                if (p.Assault)
                {
                    var inside = p.defenders.Where(d => !d.Destroyed).ToList();
                    AgeOfMigrations.AutoResolve.Assault(c, p.attacker, allies, inside, p.garrison, Approach.Balanced, Approach.Balanced, out _, out _, out float pa, out float pd);
                    Siege.Assault(c, p.attacker, youAttack ? p.approach : AgeOfMigrations.AutoResolve.AIChoice(pa, pd, true), youAttack ? AgeOfMigrations.AutoResolve.AIChoice(pd, pa, false) : p.approach, allies, inside);
                }
                else if (p.defenders.Count > 0 && !p.defenders[0].Destroyed)
                {
                    var defs = p.defenders.Where(d => !d.Destroyed && d.units.Count > 0).ToList();
                    var atts = new List<WorldObject_Army> { p.attacker }; atts.AddRange(allies);
                    AgeOfMigrations.AutoResolve.Field(atts, defs, Approach.Balanced, Approach.Balanced, out _, out _, out float pa, out float pd);
                    CampaignAI.Battle(c, p.attacker, p.defenders[0], youAttack ? p.approach : AgeOfMigrations.AutoResolve.AIChoice(pa, pd, true), youAttack ? AgeOfMigrations.AutoResolve.AIChoice(pd, pa, false) : p.approach,
                        allies, defs.Skip(1).ToList());
                }
            }
            finally { resolving = false; current = null; }
        }

        public static void Withdraw(PendingBattle p)
        {
            p.attacker.path.Clear(); p.attacker.destination = -1;
            current = null;
        }

        // ------------------------------------------------------------------------------------------------ fighting it
        public static void Fight(PendingBattle p)
        {
            var c = WorldComponent_Campaign.Get;
            var a = p.attacker;
            foreach (var x in p.defenders.Concat(p.allies).Concat(new[] { a }).Where(x => x != null)) p.menBefore[x] = x.units.Sum(u => u.men);
            var b = new BattleSetup { scale = 1f, mapSize = p.Assault ? 250 : 200 };
            if (p.Assault)
            {
                // the assault is always fought at the town itself: its walls, or the palisade of a camp
                b.siege = true;
                b.camp = !Siege.Walled(c, p.town);
                b.persianTown = WorldComponent_Campaign.CultureOf(p.town.Faction?.def) == "Persian";
                b.rams = Mathf.Min(Siege.MaxRams, a.rams); b.onagers = Mathf.Min(Siege.MaxOnagers, a.onagers);
                // the storming of a capital is fought in the capital itself
                if (GameComponent_RomanCapitals.IsCapital(p.town, out string cap)) { b.capital = cap; b.mapSize = 300; }
            }
            // the attacking army
            AddSlot(c, p, b.attackers, a.Faction, a, null, a.units);
            // and the armies near enough to join it (the battlefield holds four armies a side)
            foreach (var h in p.allies.Where(x => !x.Destroyed && x.units.Count > 0).Take(3)) AddSlot(c, p, b.attackers, h.Faction, h, null, h.units);
            // the defenders: armies in the field or in the town, those come to their aid, and the town's garrison
            foreach (var d in p.defenders.Where(x => !x.Destroyed && x.units.Count > 0).Take(p.Assault ? 3 : 4)) AddSlot(c, p, b.defenders, d.Faction, d, null, d.units);
            if (p.Assault)
            {
                if (p.garrison != null && p.garrison.garrison.Count > 0) AddSlot(c, p, b.defenders, p.town.Faction, null, p.garrison, p.garrison.garrison);
                else if (p.town.Faction != c.ruled) AddSlot(c, p, b.defenders, p.town.Faction, null, null, Garrison(c, p.town));
            }
            if (!b.Defenders.Any() || !b.Attackers.Any()) { AutoResolve(p); return; }
            p.setup = b;
            var tile = BattleTile(a.AtTile, p.Assault ? p.town.Tile : p.defenders[0].AtTile);
            var def = DefDatabase<WorldObjectDef>.GetNamedSilentFail("LR_Battlefield");
            // a siege is fought in the town itself: the same map as a visit, generated the same way
            if (p.Assault) { b.inTown = true; b.mapSize = CampaignUI.TownMapSize; }
            LongEventHandler.QueueLongEvent(delegate
            {
                try
                {
                    if (p.Assault)
                    {
                        try { p.map = CampaignUI.TownMap(p.town); }
                        catch (Exception e) { Log.Warning("[Age of Migrations] the town's own map failed, fighting on a field: " + e.Message); p.map = null; }
                        if (p.map == null) { b.inTown = false; b.mapSize = 250; }
                    }
                    if (p.map == null) p.map = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(b.mapSize, 1, b.mapSize), def);
                    p.parent = p.map?.Parent;
                }
                catch (Exception e) { Log.Error("[Age of Migrations] making the battlefield failed: " + e); }
                LongEventHandler.ExecuteWhenFinished(delegate
                {
                    if (p.map == null) { AutoResolve(p); return; }
                    CampaignUI.visiting = p.map;
                    Current.Game.CurrentMap = p.map;
                    CameraJumper.TryHideWorld();
                    CustomBattle.Get.BeginCampaign(b, p.map);
                });
            }, "GeneratingMap", true, null);
        }

        private static void AddSlot(WorldComponent_Campaign c, PendingBattle p, BattleSlot[] side, Faction f, WorldObject_Army army, Holding h, List<ArmyUnit> units)
        {
            int i = Array.FindIndex(side, x => x == null);
            if (i < 0 || f == null) return;
            var live = units.Where(u => u.men > 0 && u.def != null).Take(10).ToList();
            if (live.Count == 0) return;
            var s = new BattleSlot { faction = f.def, factionObj = f, player = f == c.ruled, units = live.Select(u => u.def).ToList(), men = live.Select(u => u.men).ToList(), source = live };
            side[i] = s;
            p.slots.Add((s, army, h));
        }

        /// <summary>The garrison of a town of the others: men raised to match its defence.</summary>
        private static List<ArmyUnit> Garrison(WorldComponent_Campaign c, Settlement s)
        {
            var res = new List<ArmyUnit>();
            var slot = new BattleSlot { faction = s.Faction.def };
            var av = slot.Available.ToList();
            if (av.Count == 0) return res;
            int n = Mathf.Clamp(Mathf.RoundToInt(CampaignAI.Defence(c, s) / 150f), 3, 8);
            for (int i = 0; i < n; i++)
            {
                int role = i % 3 == 2 ? 1 : i % 4 == 3 ? 2 : 0;
                var d = av.FirstOrDefault(u => ArmyPanel.Role(u) == role) ?? av[0];
                res.Add(new ArmyUnit(d));
            }
            return res;
        }

        /// <summary>A land tile for the battle, with no town or other map on it: the attacker's, the defender's, or one next to them.</summary>
        private static PlanetTile BattleTile(PlanetTile a, PlanetTile b)
        {
            var layer = Find.WorldGrid.Surface;
            bool Free(PlanetTile t) => t.Valid && !layer[t.tileId].WaterCovered && Find.WorldObjects.MapParentAt(t) == null;
            if (Free(a)) return a;
            if (Free(b)) return b;
            var nb = new List<PlanetTile>();
            foreach (var t in new[] { a, b })
            {
                layer.GetTileNeighbors(t.tileId, nb);
                foreach (var n in nb) if (Free(n)) return n;
            }
            return a;
        }

        /// <summary>After the battle: losses written back, the town taken or held, the field left.</summary>
        public static void Conclude()
        {
            var p = current;
            var b = CustomBattle.Get;
            var c = WorldComponent_Campaign.Get;
            if (p == null || b == null || c == null) return;
            bool attackersWon = b.won == b.playerAttacks;
            try
            {
                // survivors: whoever still stands, and on the winning side the wounded too
                foreach (var u in b.units.Where(x => x.slot >= 0 && !x.IsEngine))
                {
                    var src = p.slots.ElementAtOrDefault(u.slot).slot?.source;
                    if (src == null || u.slotUnit < 0 || u.slotUnit >= src.Count) continue;
                    bool won = (u.side == 0) == attackersWon;
                    int stood = u.men.Count(m => m != null && !m.Dead && (!m.Downed || won));
                    int fell = u.men.Count(m => m != null) - stood;
                    // marching camps and physicians: some of the fallen are found alive and come back to the ranks
                    stood += Mathf.FloorToInt(fell * Techs.Saved(u.origin));
                    src[u.slotUnit].men = Mathf.Min(src[u.slotUnit].def.men, stood);
                    src[u.slotUnit].Blooded();
                }
                foreach (var (slot, army, h) in p.slots)
                {
                    if (army != null) army.units.RemoveAll(x => x.men <= 0);
                    if (h != null) h.garrison.RemoveAll(x => x.men <= 0);
                }
                var a = p.attacker;
                var attSide = new List<WorldObject_Army> { a }; attSide.AddRange(p.allies);
                var winners = attackersWon ? attSide : p.defenders;
                var losers = attackersWon ? p.defenders : attSide;
                foreach (var w in winners.Where(x => !x.Destroyed && x.units.Count > 0))
                {
                    w.General.Victory(w.Faction, w.Faction == c.ruled);
                    if (w.Faction == c.ruled) { c.treasury += w.General.Plunder; c.Book(w.General.Plunder, "Plunder after the battle"); }
                }
                a.path.Clear(); a.destination = -1; a.movesLeft = 0;
                string text;
                if (p.Assault)
                {
                    a.rams = 0;
                    if (attackersWon)
                    {
                        Siege.Take(c, a, p.town, 0f, "stormed");      // the survivors inside fall back out of the town
                        text = $"{a.Label} has stormed {p.town.Name}.";
                    }
                    else
                    {
                        // a lost storming is a lost battle: every attacking army gives up the siege and falls back,
                        // or is gone if fewer than three in ten of its men are left
                        var victor = p.defenders.FirstOrDefault(x => !x.Destroyed && x.units.Count > 0);
                        int gone = 0;
                        foreach (var l in attSide.Where(x => !x.Destroyed).ToList())
                        {
                            if (l.siegeOf != null) Siege.Lift(l);
                            l.path.Clear(); l.destination = -1; l.movesLeft = 0; l.foughtTurn = c.turn;
                            if (p.menBefore.TryGetValue(l, out int before) && l.units.Sum(u => u.men) < before * 0.3f) l.units.Clear();
                            if (l.units.Count == 0) { gone++; CampaignAI.Scatter(c, l); }
                            else CampaignAI.Retreat(c, l, victor);
                        }
                        text = $"{p.town.Name} held: {a.Label} was thrown back from the walls" + (gone > 0 && a.Destroyed ? " and broken." : " and falls back; the siege is lifted.");
                    }
                }
                else
                {
                    foreach (var x in p.defenders.Concat(attSide).Where(x => !x.Destroyed)) x.foughtTurn = c.turn;
                    var victor = winners.FirstOrDefault(x => !x.Destroyed);
                    foreach (var l in losers.Where(x => !x.Destroyed).ToList())
                    {
                        if (l.siegeOf != null) Siege.Lift(l);
                        l.path.Clear(); l.destination = -1; l.movesLeft = 0;
                        // fewer than three in ten of the men it brought: the army is broken and gone
                        if (p.menBefore.TryGetValue(l, out int before) && l.units.Sum(u => u.men) < before * 0.3f) l.units.Clear();
                        if (l.units.Count == 0) CampaignAI.Scatter(c, l);
                        else CampaignAI.Retreat(c, l, victor);
                    }
                    var win = winners.FirstOrDefault(); var lose = losers.FirstOrDefault();
                    text = $"{win?.Label} ({win?.Faction?.Name}) defeated {lose?.Label} ({lose?.Faction?.Name}).";
                }
                foreach (var a2 in p.defenders.Concat(attSide).Where(x => !x.Destroyed && x.units.Count == 0 && x.siegeOf == null).ToList()) CampaignAI.Scatter(c, a2);
                bool good = b.won;
                Find.LetterStack.ReceiveLetter(good ? "Victory" : "Defeat", b.ResultTitle + ". " + text, good ? LetterDefOf.PositiveEvent : LetterDefOf.NegativeEvent);
            }
            catch (Exception e) { Log.Error("[Age of Migrations] writing back the battle failed: " + e); }
            Leave(p);
        }

        private static void Leave(PendingBattle p)
        {
            var b = CustomBattle.Get;
            if (b != null) b.active = false;
            current = null;
            CampaignUI.visiting = null;
            var map = p.map;
            try
            {
                if (map != null && Find.Maps.Contains(map))
                {
                    foreach (var t in map.listerThings.AllThings.Where(t => t is Pawn || t is Corpse).ToList())
                        if (!t.Destroyed) t.Destroy(DestroyMode.Vanish);
                    Current.Game.DeinitAndRemoveMap(map, false);
                }
                if (p.parent != null && !p.parent.Destroyed && !(p.parent is Settlement)) p.parent.Destroy();
                WorldComponent_Campaign.ClearCaravans();   // men who ran off the edge of the field
            }
            catch (Exception e) { Log.Warning("[Age of Migrations] clearing the battlefield: " + e.Message); }
            CameraJumper.TryShowWorld();
            var focus = p.town != null && !p.town.Destroyed ? (WorldObject)p.town : p.attacker != null && !p.attacker.Destroyed ? p.attacker : null;
            if (focus != null) CameraJumper.TryJumpAndSelect(focus);
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        }
    }

    /// <summary>Before the battle: the two sides, the balance of power, and the choice.</summary>
    public class Dialog_PreBattle : Window
    {
        private readonly PendingBattle p;
        private static readonly Color Bronze = UIStyle.Accent;
        private static readonly Texture2D Red = SolidColorMaterials.NewSolidColorTexture(new Color(0.72f, 0.2f, 0.16f));
        private static readonly Texture2D Blue = SolidColorMaterials.NewSolidColorTexture(new Color(0.22f, 0.38f, 0.72f));

        public Dialog_PreBattle(PendingBattle p)
        {
            this.p = p;
            forcePause = true; absorbInputAroundWindow = true; doCloseX = false; closeOnCancel = false; closeOnClickedOutside = false;
        }
        public override Vector2 InitialSize => new Vector2(980f, Mathf.Min(820f, UI.screenHeight - 40f));

        private WorldComponent_Campaign C => WorldComponent_Campaign.Get;
        private Approach cachedFor = (Approach)(-1);
        private float[] chances;
        private float cpa, cpd;
        private AutoResolve.Side cA, cD;

        /// <summary>Both sides weighed as auto-resolve will weigh them, with your approach and the enemy general's.</summary>
        private void Weigh(bool youAttack)
        {
            if (cachedFor == p.approach && chances != null) return;
            cachedFor = p.approach;
            var c = C;
            float pa, pd; AutoResolve.Side A, D;
            var allies = p.allies.Where(x => !x.Destroyed && x.units.Count > 0).ToList();
            var atts = new List<WorldObject_Army> { p.attacker }; atts.AddRange(allies);
            var defs = p.defenders.Where(d => !d.Destroyed && d.units.Count > 0).ToList();
            if (p.Assault) AutoResolve.Assault(c, p.attacker, allies, defs, p.garrison, Approach.Balanced, Approach.Balanced, out A, out D, out pa, out pd);
            else AutoResolve.Field(atts, defs, Approach.Balanced, Approach.Balanced, out A, out D, out pa, out pd);
            var aa = youAttack ? p.approach : AutoResolve.AIChoice(pa, pd, true);
            var ad = youAttack ? AutoResolve.AIChoice(pd, pa, false) : p.approach;
            if (p.Assault) AutoResolve.Assault(c, p.attacker, allies, defs, p.garrison, aa, ad, out cA, out cD, out cpa, out cpd);
            else AutoResolve.Field(atts, defs, aa, ad, out cA, out cD, out cpa, out cpd);
            chances = youAttack ? AutoResolve.Chances(cpa, cpd, aa, ad) : AutoResolve.Chances(cpd, cpa, ad, aa);
        }

        private static string Mix(AutoResolve.Side s)
        {
            var parts = new List<string>();
            string[] names = { "foot", "archers", "horse", "engines" };
            for (int k = 0; k < 4; k++) if (s.Share(k) >= 0.05f) parts.Add($"{Mathf.RoundToInt(s.Share(k) * 100f)}% {names[k]}");
            return parts.Count > 0 ? string.Join(" · ", parts) : "walls and militia";
        }

        public override void DoWindowContents(Rect inRect)
        {
            UIStyle.WindowBg(this, inRect, Margin);
            var c = C;
            bool youAttack = p.attacker.Faction == c.ruled;
            if (!p.Assault && (p.defenders.Count == 0 || p.defenders[0].Destroyed)) { Close(); return; }
            Weigh(youAttack);
            Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = UIStyle.Lit;
            string title = p.Assault ? (youAttack ? "Assault on " : "The enemy storms ") + p.town.Name
                : youAttack ? "Your army engages the enemy" : "You are under attack!";
            Widgets.Label(new Rect(0f, 0f, inRect.width, 40f), title);
            Text.Font = GameFont.Small; GUI.color = Bronze;
            string kind = p.Assault ? (Siege.Walled(c, p.town) ? "Siege battle: the town is walled" : "Assault on an unwalled settlement") : "Field battle";
            Widgets.Label(new Rect(0f, 38f, inRect.width, 24f), kind);
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;

            // the balance of power, as auto-resolve weighs it
            float sa = cpa, sd = Mathf.Max(1f, cpd);
            float share = sa / (sa + sd);
            var bar = new Rect(40f, 74f, inRect.width - 80f, 20f);
            GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * share, bar.height), Red);
            GUI.DrawTexture(new Rect(bar.x + bar.width * share, bar.y, bar.width * (1f - share), bar.height), Blue);
            GUI.color = UIStyle.Hair; Widgets.DrawBox(bar, 1); GUI.color = Color.white;
            Text.Anchor = TextAnchor.MiddleCenter; Text.Font = GameFont.Tiny;
            Widgets.Label(bar, "Balance of power (troop types counted)");
            Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft;

            float colW = (inRect.width - 60f) / 2f, sideH = inRect.height - 470f;
            Side(new Rect(20f, 106f, colW, sideH), "ATTACKER", p.attacker.Faction, new[] { p.attacker }.Concat(p.allies), null, sa, new Color(0.72f, 0.2f, 0.16f), Mix(cA));
            var garrison = p.Assault ? (p.garrison != null ? p.garrison.garrison : null) : null;
            Side(new Rect(40f + colW, 106f, colW, sideH), "DEFENDER", p.Assault ? p.town.Faction : p.defenders.FirstOrDefault()?.Faction, p.defenders, garrison, sd, new Color(0.22f, 0.38f, 0.72f), Mix(cD));

            // your approach, if the generals decide it
            float y = 106f + sideH + 16f;
            GUI.color = UIStyle.Red; Text.Font = GameFont.Tiny; Widgets.Label(new Rect(20f, y, 400f, 18f), "IF AUTO-RESOLVED, YOUR GENERAL FIGHTS"); Text.Font = GameFont.Small; GUI.color = Color.white;
            y += 22f;
            var apps = new[] {
                (Approach.Aggressive, "Aggressive", "Throw everything in. Hits harder and decides the battle either way: bigger wins and worse defeats, heavier losses on both sides."),
                (Approach.Balanced, "Balanced", "Fight it as it comes."),
                (Approach.Defensive, "Defensive", "Hold the line and spare the men. Weaker blows, lighter losses on both sides; no total victory, but no total defeat either.") };
            float aw = (inRect.width - 40f - 2 * 12f) / 3f;
            for (int i = 0; i < 3; i++)
            {
                var r = new Rect(20f + i * (aw + 12f), y, aw, 36f);
                bool on = p.approach == apps[i].Item1;
                if (UIStyle.Button(r, on ? "◆  " + apps[i].Item2 : apps[i].Item2)) p.approach = apps[i].Item1;
                if (on) Widgets.DrawBoxSolid(new Rect(r.x, r.yMax - 2f, r.width, 2f), UIStyle.Ember);
                TooltipHandler.TipRegion(r, apps[i].Item3);
            }
            y += 50f;

            // the likely outcome, from your side
            GUI.color = UIStyle.Red; Text.Font = GameFont.Tiny; Widgets.Label(new Rect(20f, y, 400f, 18f), "LIKELY OUTCOME"); Text.Font = GameFont.Small; GUI.color = Color.white;
            y += 20f;
            var ob = new Rect(20f, y, inRect.width - 40f, 22f);
            float x = ob.x;
            for (int k = 0; k < 7; k++)
            {
                float w = ob.width * chances[k];
                if (w > 0.5f) Widgets.DrawBoxSolid(new Rect(x, ob.y, w, ob.height), AutoResolve.ColorOf((Outcome)k) * new Color(1f, 1f, 1f, 0.85f));
                x += w;
            }
            GUI.color = UIStyle.Hair; Widgets.DrawBox(ob, 1); GUI.color = Color.white;
            y += 26f;
            float cw = ob.width / 7f;
            Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.UpperCenter;
            for (int k = 0; k < 7; k++)
            {
                var o = (Outcome)k;
                GUI.color = chances[k] > 0.005f ? AutoResolve.ColorOf(o) : new Color(0.5f, 0.48f, 0.45f);
                Widgets.Label(new Rect(ob.x + k * cw, y, cw, 18f), AutoResolve.Label(o));
                Widgets.Label(new Rect(ob.x + k * cw, y + 16f, cw, 18f), chances[k] < 0.005f ? "–" : Mathf.RoundToInt(chances[k] * 100f) + "%");
            }
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
            y += 40f;
            // what will decide it
            var notes = AutoResolve.Notes(cA, cD, youAttack ? "Your" : "The attackers'", youAttack ? "the enemy's" : "your");
            if (p.Assault && Siege.Walled(c, p.town)) notes.Add("Walls: archers on them count for more, horse is little use against them.");
            GUI.color = new Color(0.8f, 0.76f, 0.7f);
            foreach (var n in notes.Take(3)) { Widgets.Label(new Rect(24f, y, inRect.width - 48f, 20f), "·  " + n); y += 18f; }
            GUI.color = Color.white; Text.Font = GameFont.Small;

            // the choice
            float by = inRect.height - 52f;
            int nb = youAttack ? 3 : 2;
            float bw = 240f, gap = 20f, bx = (inRect.width - (nb * bw + (nb - 1) * gap)) / 2f;
            if (UIStyle.Button(new Rect(bx, by, bw, 48f), "Fight the battle"))
            {
                Close(); SoundDefOf.Tick_High.PlayOneShotOnCamera(); CampaignBattle.Fight(p);
            }
            TooltipHandler.TipRegion(new Rect(bx, by, bw, 48f), "Command the battle yourself on a battle map. The men who survive return to their armies.");
            if (UIStyle.Button(new Rect(bx + bw + gap, by, bw, 48f), "Auto-resolve"))
            {
                Close(); CampaignBattle.AutoResolve(p);
            }
            TooltipHandler.TipRegion(new Rect(bx + bw + gap, by, bw, 48f), "Let the generals decide it, with the approach chosen above. The chances are shown above the buttons.");
            if (youAttack && UIStyle.Button(new Rect(bx + 2 * (bw + gap), by, bw, 48f), p.Assault ? "Not yet" : "Withdraw"))
            {
                Close(); CampaignBattle.Withdraw(p);
            }
        }

        private void Side(Rect r, string head, Faction f, IEnumerable<WorldObject_Army> armies, List<ArmyUnit> garrison, float strength, Color tone, string mix)
        {
            Page_ChooseFaction.Panel(r);
            var inner = r.ContractedBy(12f);
            float y = inner.y;
            GUI.color = tone; Text.Font = GameFont.Tiny; Widgets.Label(new Rect(inner.x, y, inner.width, 18f), head); GUI.color = Color.white;
            y += 18f;
            if (f != null)
            {
                GUI.color = f.Color; GUI.DrawTexture(new Rect(inner.x, y, 36f, 36f), f.def.FactionIcon, ScaleMode.ScaleToFit); GUI.color = Color.white;
                Text.Font = GameFont.Medium; Widgets.Label(new Rect(inner.x + 44f, y + 2f, inner.width - 44f, 34f), f.Name); Text.Font = GameFont.Small;
            }
            y += 42f;
            GUI.color = Bronze; Widgets.Label(new Rect(inner.x, y, inner.width, 22f), $"Strength {Mathf.RoundToInt(strength)}"); GUI.color = Color.white;
            y += 22f;
            Text.Font = GameFont.Tiny; GUI.color = new Color(0.78f, 0.74f, 0.68f);
            Widgets.Label(new Rect(inner.x, y, inner.width, 18f), mix);
            Text.Font = GameFont.Small; GUI.color = Color.white;
            y += 22f;
            var rows = new List<(string, string)>();
            foreach (var a in armies.Where(x => x != null && !x.Destroyed))
            {
                bool first = rows.Count == 0;
                rows.Add(("§" + a.Label + "  ·  general " + a.General.name + (a.Faction != f ? $"  ({a.Faction.Name})" : ""), first ? "" : "joins"));
                foreach (var u in a.units) rows.Add((u.def.LabelCap, $"{u.men}/{u.def.men}"));
                if (a.rams + a.onagers > 0) rows.Add(("Siege engines", $"{a.rams} rams, {a.onagers} onagers"));
            }
            if (garrison != null && garrison.Count > 0)
            {
                rows.Add(("§Garrison of " + p.town.Name, ""));
                foreach (var u in garrison) rows.Add((u.def.LabelCap, $"{u.men}/{u.def.men}"));
            }
            else if (p.Assault && f != null && f != C.ruled && head == "DEFENDER") rows.Add(("§The town's garrison and militia", ""));
            if (p.Assault && head == "DEFENDER" && Siege.Walled(C, p.town)) rows.Add(("Walls and gate", Mathf.RoundToInt(p.attacker.wallDamage * 100f) + "% damaged"));
            foreach (var (name, men) in rows)
            {
                if (y > inner.yMax - 20f) break;
                bool header = name.StartsWith("§");
                GUI.color = header ? Bronze : Color.white;
                Widgets.Label(new Rect(inner.x + (header ? 0f : 10f), y, inner.width - 90f, 22f), header ? name.Substring(1) : name);
                Text.Anchor = TextAnchor.UpperRight;
                Widgets.Label(new Rect(inner.x, y, inner.width, 22f), men);
                Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
                y += 22f;
            }
        }
    }
}
