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
    // Campaign research: a tree per culture. Points come in every turn from temples, markets and the realm itself.
    // =====================================================================================================================

    public class CampaignTechDef : Def
    {
        public string culture;               // Roman, Barbarian, Persian
        public string branch;                // Military or Civic: the band of the tree
        public int tier;                     // 0 the root, 1-4 the panels, 5 the capstone
        public int col;                      // column inside its tier panel (0 or 1)
        public string icon;                  // medallion texture
        private Texture2D iconTex;
        public Texture2D Icon => iconTex ?? (iconTex = (icon != null ? ContentFinder<Texture2D>.Get(icon, false) : null) ?? BaseContent.BadTex);
        public int cost = 50;
        public List<CampaignTechDef> prerequisites = new List<CampaignTechDef>();
        public List<string> unlocks = new List<string>();   // keys named by buildings and units
        public float goldPct, foodPct, manpowerPct, strengthPct, upkeepPct, siegePct, lossesPct, researchPct;
        public int order, growth, moveBonus;
        public int row;                      // row inside its band, 0 (top) to 4

        public string Effects()
        {
            var p = new List<string>();
            foreach (string k in unlocks)
            {
                var b = DefDatabase<ProvinceBuildingDef>.AllDefsListForReading.FirstOrDefault(d => d.requiresTech == k);
                if (b != null) p.Add("unlocks " + b.LabelFor(culture));
                foreach (var u in DefDatabase<CampaignUnitDef>.AllDefsListForReading.Where(u => u.requiresTech == k && u.culture == culture))
                    p.Add("unlocks " + u.label);
            }
            if (goldPct != 0) p.Add($"{goldPct:+0%;-0%} gold");
            if (foodPct != 0) p.Add($"{foodPct:+0%;-0%} food");
            if (manpowerPct != 0) p.Add($"{manpowerPct:+0%;-0%} manpower");
            if (strengthPct != 0) p.Add($"{strengthPct:+0%;-0%} army strength (in auto-resolve, and sharper soldiers on the battlefield)");
            if (upkeepPct != 0) p.Add($"{upkeepPct:+0%;-0%} army upkeep");
            if (siegePct != 0) p.Add($"{siegePct:+0%;-0%} strength when storming towns (with both siege studies, one more engine built a turn)");
            if (lossesPct != 0) p.Add($"{lossesPct:+0%;-0%} losses in battle (some of the fallen come back after a fight)");
            if (researchPct != 0) p.Add($"{researchPct:+0%;-0%} research");
            if (moveBonus != 0) p.Add($"{moveBonus * 10:+#;-#}% army movement");
            if (order != 0) p.Add($"{order:+#;-#} public order everywhere");
            if (growth != 0) p.Add($"{growth:+#;-#} growth everywhere");
            return string.Join(", ", p);
        }
    }

    // =====================================================================================================================
    // Units: a battalion stands for a much larger body of men (a cohort of hundreds is a battalion of 15), so a full
    // army of 10 battalions is at most ~150 men on a battle map.
    // =====================================================================================================================

    public class CampaignUnitDef : Def
    {
        public string culture;
        public List<FactionDef> factions;    // only these peoples, if set
        public string kind = "Infantry";     // Infantry, Missile, Cavalry
        public int men = 15;
        public int cost = 300, turns = 1, upkeep = 15;
        public float strength = 1f;          // per man
        public int barracksTier = 1;
        public string requiresTech;
        public PawnKindDef pawnKind;         // for battles fought on a map

        public string Summary => $"{men} men, {kind.ToLower()}, strength {Mathf.RoundToInt(men * strength * 10)}. {cost} gold, {men} manpower, {upkeep} upkeep a turn.";
    }

    public class ArmyUnit : IExposable
    {
        public CampaignUnitDef def;
        public int men;
        /// <summary>Experience, 1 to 5: fresh recruits are 1, and every battle the battalion lives through adds one.</summary>
        public int xp = 1;
        public const int MaxXp = 5;
        public ArmyUnit() { }
        public ArmyUnit(CampaignUnitDef d) { def = d; men = d.men; }
        /// <summary>Recruits fight at 90%, every level above adds 6%: elite battalions at 114%.</summary>
        public float XpFactor => 0.9f + 0.06f * (Mathf.Clamp(xp, 1, MaxXp) - 1);
        public float Strength => men * def.strength * 10f * XpFactor;
        public static string XpName(int x) => x <= 1 ? "Recruits" : x == 2 ? "Trained" : x == 3 ? "Seasoned" : x == 4 ? "Veterans" : "Elite";
        public void Blooded() { if (men > 0) xp = Mathf.Min(MaxXp, xp + 1); }
        public void ExposeData()
        {
            Scribe_Defs.Look(ref def, "def");
            Scribe_Values.Look(ref men, "men");
            Scribe_Values.Look(ref xp, "xp", 1);
            if (xp < 1) xp = 1;
        }
    }

    // =====================================================================================================================
    // Armies (and migrating hordes) on the world map
    // =====================================================================================================================

    /// <summary>As in Attila: the normal stance; forced march (further, but no attacking, and caught badly if attacked);
    /// encamped (no marching, but the battalions refill wherever the army stands, and it defends well).</summary>
    public enum ArmyStance { Normal, ForcedMarch, Encamped }

    public class WorldObject_Army : WorldObject
    {
        public ArmyStance stance;
        public static string StanceLabel(ArmyStance s) => s == ArmyStance.ForcedMarch ? "Forced march" : s == ArmyStance.Encamped ? "Encamped" : "Normal";
        public float StanceDefence => stance == ArmyStance.ForcedMarch ? 0.75f : stance == ArmyStance.Encamped ? 1.15f : 1f;
        public const int MaxUnits = 10;
        public string name;
        public List<ArmyUnit> units = new List<ArmyUnit>();
        public List<int> path = new List<int>();     // surface tiles still to walk, next first
        public int destination = -1;
        public Holding horde;                         // a migrating settlement, carried along
        public int movesLeft = -1;                    // tiles it may still walk this turn
        internal int animFrom = -1, animTo = -1;
        internal float animT;
        /// <summary>The tile the army stands on, kept by the army itself: the march never depends on the world's
        /// own bookkeeping of positions, which on some versions did not keep the new tile and snapped armies back.</summary>
        public int at = -1;
        public int At => at >= 0 ? at : Tile.tileId;
        public PlanetTile AtTile => new PlanetTile(At, Find.WorldGrid.Surface);

        // the general, and the siege this army is laying
        public General general;
        public General General => general ?? (general = General.Make(Faction));
        public Settlement siegeOf;
        public int siegeTurns, rams, onagers, buildRams, buildOnagers, buildProgress, builtTurn = -1, foughtTurn = -1, lostTurn = -99;
        public float wallDamage;

        public bool IsHorde => horde != null;
        public int Men => units.Sum(u => u.men);
        private bool Ours => Faction != null && Faction == WorldComponent_Campaign.Get?.ruled;
        public float Strength => units.Sum(u => u.Strength) * (1f + Techs.Strength(Faction)) * (1f + General.StrengthPct) * (1f + 0.08f * onagers);
        /// <summary>A horde lives off the land and its own herds: it costs only two fifths of what an army in pay costs.</summary>
        public int Upkeep => (IsHorde ? Mathf.RoundToInt(units.Sum(u => u.def.upkeep) * WorldComponent_Campaign.HordeUpkeepShare) : units.Sum(u => u.def.upkeep)) + onagers * 3;
        /// <summary>What a horde takes from the land it crosses each turn: forage, plunder, tribute from villages.</summary>
        public int Forage => !IsHorde ? 0 : Territory.OwnerOf(AtTile) == Faction ? 20 : 55;
        /// <summary>The share of its losses that stick: the general's skill, and its people's camps and physicians.</summary>
        public float LossFactor => General.LossFactor * Mathf.Max(0.5f, 1f + Techs.Losses(Faction));
        public int BaseSpeed => (IsHorde ? 25 : units.Count > 0 && units.All(u => u.def.kind == "Cavalry") ? 45 : 30) + Techs.Move(Faction) * 3 + General.Move;
        public int Speed => stance == ArmyStance.ForcedMarch ? Mathf.RoundToInt(BaseSpeed * 1.5f) : BaseSpeed;
        public int MovesLeft => stance == ArmyStance.Encamped ? 0 : movesLeft < 0 ? Speed : movesLeft;

        public void SetStance(ArmyStance s)
        {
            if (s == stance) return;
            int left = MovesLeft;
            var old = stance;
            stance = s;
            if (s == ArmyStance.Encamped) { path.Clear(); destination = -1; }
            else if (old == ArmyStance.Encamped) movesLeft = Speed / 2;                       // breaking camp takes half a day
            else if (s == ArmyStance.ForcedMarch) movesLeft = Mathf.RoundToInt(left * 1.5f);
            else movesLeft = Mathf.Min(left, Speed);
        }
        public bool Moving => animTo >= 0;
        public static bool InstantMarch;     // the others' armies far from you march without being shown
        public bool HasSteps => !Destroyed && (Moving || (path.Count > 0 && MovesLeft > 0));

        public override Vector3 DrawPos
        {
            get
            {
                var layer = Find.WorldGrid.Surface;
                if (animTo < 0) return at >= 0 ? layer.GetTileCenter(at) : base.DrawPos;
                Vector3 a = layer.GetTileCenter(animFrom), b = layer.GetTileCenter(animTo);
                return Vector3.Slerp(a, b, Mathf.SmoothStep(0f, 1f, animT));
            }
        }

        /// <summary>Called every frame: walks the planned route, one tile at a time, while movement remains.</summary>
        public void UpdateMarch(WorldComponent_Campaign c)
        {
            if (Destroyed) return;
            var layer = Find.WorldGrid.Surface;
            if (at < 0) at = Tile.tileId;
            if (Tile.tileId != at) Tile = new PlanetTile(at, layer);
            if (animTo >= 0)
            {
                animT += InstantMarch ? 1f : Time.deltaTime * 9f;
                if (animT < 1f) return;
                at = animTo;
                Tile = new PlanetTile(animTo, layer);
                animFrom = animTo = -1;
                animT = 0f;
                if (path.Count > 0) path.RemoveAt(0);
                movesLeft = MovesLeft - 1;
                if (path.Count == 0) destination = -1;
                return;
            }
            if (path.Count == 0 || MovesLeft <= 0) return;
            int next = path[0];
            bool mine = Faction == c.ruled;
            // an enemy army on the road: battle
            var army = CampaignAI.AllArmies.FirstOrDefault(o => o != this && o.At == next && o.Faction != Faction && o.Faction.HostileTo(Faction));
            var foe = Find.WorldObjects.Settlements.FirstOrDefault(x => x.Tile.tileId == next && x.Faction != null && x.Faction != Faction
                                                                       && (mine || x.Faction.HostileTo(Faction)));
            if ((army != null || foe != null) && stance == ArmyStance.ForcedMarch)
            {
                // on forced march the men are strung out on the road: no attacking
                path.Clear(); destination = -1;
                if (mine) Messages.Message($"{Label} is on forced march and cannot attack. Change its stance to Normal first.", MessageTypeDefOf.RejectInput, false);
                return;
            }
            if (army != null)
            {
                // one battle a turn: an army that has fought already halts before the enemy
                // nor does a beaten army (of the others) throw itself at the enemy again while it falls back
                if (foughtTurn == c.turn || army.foughtTurn == c.turn || (!mine && lostTurn >= c.turn - 1))
                {
                    path.Clear(); destination = -1; movesLeft = 0;
                    if (mine) Messages.Message($"{Label} has fought this turn already: it halts before {army.Label}.", MessageTypeDefOf.RejectInput, false);
                    return;
                }
                CampaignAI.Battle(c, this, army);
                return;
            }
            if (foe != null)
            {
                path.Clear(); destination = -1;
                Siege.Begin(c, this, foe);
                movesLeft = 0;
                return;
            }
            animFrom = at; animTo = next; animT = 0f;
        }


        public override string Label => name ?? base.Label;

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref name, "name");
            Scribe_Collections.Look(ref units, "units", LookMode.Deep);
            Scribe_Collections.Look(ref path, "path", LookMode.Value);
            Scribe_Values.Look(ref destination, "destination", -1);
            Scribe_Deep.Look(ref horde, "horde");
            Scribe_Values.Look(ref movesLeft, "movesLeft", -1);
            Scribe_Values.Look(ref at, "at", -1);
            Scribe_Deep.Look(ref general, "general");
            Scribe_References.Look(ref siegeOf, "siegeOf");
            Scribe_Values.Look(ref siegeTurns, "siegeTurns"); Scribe_Values.Look(ref rams, "rams"); Scribe_Values.Look(ref onagers, "onagers");
            Scribe_Values.Look(ref buildRams, "buildRams"); Scribe_Values.Look(ref buildOnagers, "buildOnagers"); Scribe_Values.Look(ref buildProgress, "buildProgress"); Scribe_Values.Look(ref builtTurn, "builtTurn", -1);
            Scribe_Values.Look(ref foughtTurn, "foughtTurn", -1); Scribe_Values.Look(ref lostTurn, "lostTurn", -99);
            Scribe_Values.Look(ref wallDamage, "wallDamage");
            Scribe_Values.Look(ref stance, "stance");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (units == null) units = new List<ArmyUnit>();
                if (path == null) path = new List<int>();
            }
        }

        // the game's own icon is the full badge; ArmyIcons repaints the field in the faction's colour on top of it
        public override Color ExpandingIconColor => Color.white;
        public override Texture2D ExpandingIcon => ArmyIcons.IconFor(this) ?? base.ExpandingIcon;
        public override Material Material => ArmyIcons.MatFor(this) ?? base.Material;

        public override string GetInspectString()
        {
            var lines = new List<string>();
            if (IsHorde) lines.Add($"A migrating people (level {horde.level}, {horde.Built.Count()} buildings carried along).");
            lines.Add($"{units.Count}/{MaxUnits} battalions, {Men} men, strength {Mathf.RoundToInt(Strength)}.");
            foreach (var g in units.GroupBy(u => u.def)) lines.Add($"  {g.Count()} × {g.Key.label} ({g.Sum(u => u.men)} men)");
            lines.Add($"Movement left this turn: {MovesLeft} of {Speed} tiles.");
            if (path.Count > 0) lines.Add($"Marching: {path.Count} tiles to go, about {Mathf.CeilToInt(Mathf.Max(0, path.Count - MovesLeft) / (float)Speed) + (path.Count > MovesLeft ? 1 : 0)} more turn(s).");
            else lines.Add("Right-click on the map to march.");
            return string.Join("\n", lines);
        }

        private void DrawRouteOnGlobe(bool selected)
        {
            if (path.Count == 0) return;
            var layer = Find.WorldGrid.Surface;
            Vector3 prev = DrawPos, last = prev, before = prev;
            for (int i = 0; i < path.Count; i++)
            {
                var p = layer.GetTileCenter(path[i]);
                GenDraw.DrawWorldLineBetween(prev, p, selected ? (i < MovesLeft ? 1.8f : 0.7f) : (i < MovesLeft ? 0.9f : 0.45f));
                before = prev; prev = p; last = p;
            }
            // the arrowhead, pointing along the last stretch of the road
            var d = (last - before);
            if (d.sqrMagnitude < 1e-6f) return;
            d.Normalize();
            var n = last.normalized;
            var side = Vector3.Cross(n, d).normalized;
            float L = Find.WorldGrid.AverageTileSize * (selected ? 1.1f : 0.8f);
            float w = selected ? 1.8f : 1f;
            GenDraw.DrawWorldLineBetween(last, last - d * L + side * L * 0.65f, w);
            GenDraw.DrawWorldLineBetween(last, last - d * L - side * L * 0.65f, w);
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (var g in base.GetGizmos()) yield return g;
            var c = WorldComponent_Campaign.Get;
            if (c == null || Faction != c.ruled) yield break;
            if (IsHorde)
                yield return new Command_Action
                {
                    defaultLabel = "Settle here",
                    defaultDesc = "Found a new settlement on this spot, with every building the people carried along.",
                    icon = ContentFinder<Texture2D>.Get("UI/Province/LR_Prov_Granary", false) ?? BaseContent.BadTex,
                    action = () => c.SettleHorde(this)
                };
            var here = Find.WorldObjects.Settlements.FirstOrDefault(s => s.Tile.tileId == Tile.tileId && s.Faction == c.ruled);
            if (here != null && !IsHorde)
                yield return new Command_Action
                {
                    defaultLabel = "Disband into garrison",
                    defaultDesc = $"The army joins the garrison of {here.Name}.",
                    icon = ContentFinder<Texture2D>.Get("UI/Province/LR_Prov_Barracks", false) ?? BaseContent.BadTex,
                    action = () => { c.HoldingOf(here)?.garrison.AddRange(units); units.Clear(); Destroy(); }
                };
            if (path.Count > 0)
                yield return new Command_Action
                {
                    defaultLabel = "Halt",
                    defaultDesc = "Stop marching and stay here.",
                    icon = ContentFinder<Texture2D>.Get("UI/Designators/Cancel", false) ?? BaseContent.BadTex,
                    action = () => { path.Clear(); destination = -1; }
                };
        }

        /// <summary>Plans a march to the tile: along land, around impassable mountains.</summary>
        public bool OrderMarch(int target)
        {
            if (Moving) return false;
            if (siegeOf != null) Siege.Lift(this);
            if (stance == ArmyStance.Encamped)
            {
                Messages.Message($"{Label} is encamped and does not move. Break camp first: choose the normal stance or a forced march.", MessageTypeDefOf.RejectInput, false);
                return false;
            }
            var p = Pathing.FindPath(At, target);
            if (p == null) { Messages.Message("There is no way to march there.", MessageTypeDefOf.RejectInput, false); return false; }
            path = p;
            destination = target;
            return true;
        }
    }

    /// <summary>A* over the land tiles of the surface; mountains cost more, impassable ones and water are closed.</summary>
    public static class Pathing
    {
        public static List<int> FindPath(int start, int goal)
        {
            var layer = Find.WorldGrid.Surface;
            if (start == goal) return new List<int>();
            if (!Passable(layer, goal)) return null;
            var open = new SortedSet<(float f, int id)>();
            var g = new Dictionary<int, float> { [start] = 0f };
            var came = new Dictionary<int, int>();
            var goalPos = layer.GetTileCenter(goal);
            float step = Mathf.Max(0.01f, layer.AverageTileSize);
            open.Add((0f, start));
            var nb = new List<PlanetTile>();
            int guard = 0;
            while (open.Count > 0 && guard++ < 60000)
            {
                var cur = open.Min; open.Remove(cur);
                if (cur.id == goal)
                {
                    var res = new List<int>();
                    int x = goal;
                    while (x != start) { res.Add(x); x = came[x]; }
                    res.Reverse();
                    return res;
                }
                layer.GetTileNeighbors(cur.id, nb);
                foreach (var n in nb)
                {
                    int id = n.tileId;
                    if (!Passable(layer, id)) continue;
                    var t = layer[id];
                    float cost = 1f + (t.hilliness == Hilliness.Mountainous ? 1.5f : t.hilliness == Hilliness.LargeHills ? 0.6f : 0f);
                    float ng = g[cur.id] + cost;
                    if (g.TryGetValue(id, out float old) && old <= ng) continue;
                    if (g.ContainsKey(id)) open.Remove((old + (layer.GetTileCenter(id) - goalPos).magnitude / step, id));
                    g[id] = ng; came[id] = cur.id;
                    open.Add((ng + (layer.GetTileCenter(id) - goalPos).magnitude / step, id));
                }
            }
            return null;
        }

        private static int[] land;
        private static World landWorld;

        /// <summary>True if one can walk from one tile to the other (the same landmass, no sea between).</summary>
        public static bool SameLand(int a, int b)
        {
            var layer = Find.WorldGrid.Surface;
            if (land == null || landWorld != Find.World || land.Length != layer.TilesCount)
            {
                landWorld = Find.World;
                int n = layer.TilesCount; land = new int[n];
                for (int i = 0; i < n; i++) land[i] = -1;
                var nb = new List<PlanetTile>(); var stack = new Stack<int>(); int id = 0;
                for (int i = 0; i < n; i++)
                {
                    if (land[i] >= 0 || !Passable(layer, i)) continue;
                    land[i] = id; stack.Push(i);
                    while (stack.Count > 0)
                    {
                        int t = stack.Pop();
                        layer.GetTileNeighbors(t, nb);
                        foreach (var x in nb) { int j = x.tileId; if (j >= 0 && j < n && land[j] < 0 && Passable(layer, j)) { land[j] = id; stack.Push(j); } }
                    }
                    id++;
                }
            }
            return a >= 0 && b >= 0 && a < land.Length && b < land.Length && land[a] >= 0 && land[a] == land[b];
        }

        public static bool Passable(PlanetLayer layer, int id)
        {
            var t = layer[id];
            return t != null && !t.WaterCovered && t.hilliness != Hilliness.Impassable;
        }
    }

    // =====================================================================================================================
    // Windows: recruitment and army raising for one settlement; the campaign research tree
    // =====================================================================================================================

    public class Dialog_Military : Window
    {
        private readonly Holding h;
        private Vector2 scroll;
        public Dialog_Military(Holding h)
        {
            this.h = h;
            doCloseX = true; draggable = true; preventCameraMotion = false; absorbInputAroundWindow = false; closeOnClickedOutside = false;
        }
        public override Vector2 InitialSize => new Vector2(720f, 560f);

        public override void DoWindowContents(Rect inRect)
        {
            UIStyle.WindowBg(this, inRect, Margin);
            var c = WorldComponent_Campaign.Get;
            bool camp = h.settlement == null;
            if (c == null || (camp ? NomadHordes.ArmyOf(h) == null : h.settlement.Destroyed)) { Close(); return; }
            string culture = c.Culture;
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, 0f, inRect.width, 34f), $"{h.Name}: recruitment");
            Text.Font = GameFont.Small;
            var barracks = h.Built.FirstOrDefault(b => b.chain == "Barracks");
            GUI.color = UIStyle.Accent;
            Widgets.Label(new Rect(0f, 34f, inRect.width, 24f),
                camp ? (barracks == null ? $"A horde can always call up its warriors; barracks in the camp open better troops. Treasury {c.treasury} gold, manpower {c.manpower}."
                              : $"{barracks.LabelFor(culture)} in the camp (tier {barracks.tier}). Treasury {c.treasury} gold, manpower {c.manpower}.")
                : barracks == null ? "Build barracks in this settlement to recruit troops." : $"{barracks.LabelFor(culture)} (tier {barracks.tier}). Treasury {c.treasury} gold, manpower {c.manpower}.");
            GUI.color = Color.white;

            // available units
            float y = 64f;
            var list = c.UnitsFor(c.ruled).ToList();
            var left = new Rect(0f, y, inRect.width * 0.56f, inRect.height - y);
            var view = new Rect(0f, 0f, left.width - 16f, list.Count * 62f);
            Widgets.BeginScrollView(left, ref scroll, view);
            float uy = 0f;
            foreach (var u in list)
            {
                var row = new Rect(0f, uy, view.width, 58f);
                Widgets.DrawBoxSolid(row, new Color(0f, 0f, 0f, 0.25f));
                Widgets.Label(new Rect(row.x + 8f, row.y + 4f, row.width - 120f, 24f), u.LabelCap);
                Text.Font = GameFont.Tiny;
                Widgets.Label(new Rect(row.x + 8f, row.y + 26f, row.width - 120f, 30f), u.Summary);
                Text.Font = GameFont.Small;
                string why = c.CanRecruit(h, u);
                var br = new Rect(row.xMax - 104f, row.y + 12f, 96f, 32f);
                if (why == null) { if (UIStyle.Button(br, "Recruit")) c.Recruit(h, u); }
                else { GUI.color = Color.gray; UIStyle.Button(br, "Recruit", true, true, false); GUI.color = Color.white; TooltipHandler.TipRegion(br, why); }
                TooltipHandler.TipRegion(row, u.description);
                uy += 62f;
            }
            Widgets.EndScrollView();

            // queue and garrison
            var right = new Rect(left.xMax + 12f, y, inRect.width - left.width - 12f, inRect.height - y);
            float ry = right.y;
            Widgets.Label(new Rect(right.x, ry, right.width, 24f), "Training:");
            ry += 24f;
            if (h.recruiting.Count == 0) { GUI.color = Color.gray; Widgets.Label(new Rect(right.x, ry, right.width, 24f), "  nothing"); GUI.color = Color.white; ry += 24f; }
            for (int i = 0; i < h.recruiting.Count; i++)
            {
                var q = h.recruiting[i];
                Widgets.Label(new Rect(right.x, ry, right.width - 30f, 24f), $"  {q.def.label} ({q.turns} turn{(q.turns == 1 ? "" : "s")})");
                if (UIStyle.Button(new Rect(right.xMax - 26f, ry, 24f, 22f), "×")) { c.CancelRecruit(h, i); break; }
                ry += 24f;
            }
            ry += 10f;
            Widgets.Label(new Rect(right.x, ry, right.width, 24f), $"Garrison: {h.garrison.Count} battalions, {h.garrison.Sum(g => g.men)} men");
            ry += 24f;
            foreach (var g in h.garrison.GroupBy(x => x.def))
            {
                Widgets.Label(new Rect(right.x, ry, right.width, 24f), $"  {g.Count()} × {g.Key.label}");
                ry += 22f;
            }
            ry += 10f;
            if (camp) { GUI.color = Color.gray; Widgets.Label(new Rect(right.x, ry, right.width, 66f), "The trained warriors join the horde when there is room in it. A new army can only be raised in a settlement."); GUI.color = Color.white; }
            else if (h.garrison.Count > 0 && UIStyle.Button(new Rect(right.x, ry, right.width, 34f), $"Raise an army ({Mathf.Min(h.garrison.Count, WorldObject_Army.MaxUnits)} battalions)"))
            {
                var army = c.RaiseArmy(h);
                Close();
                if (army != null) CameraJumper.TryJumpAndSelect(army);
            }
        }
    }

    /// <summary>The research screen, laid out like Attila's: a Military band and a Civic band, each a root medallion,
    /// four tier panels of medallions joined by arrows, and a capstone.</summary>
    [StaticConstructorOnStartup]
    public class Dialog_CampaignResearch : Window
    {
        private static readonly Texture2D TierTex = ContentFinder<Texture2D>.Get("UI/LR_TechTier", false);
        private static readonly Texture2D BandTex = ContentFinder<Texture2D>.Get("UI/LR_TechBand", false);
        private static readonly Texture2D RibbonMil = ContentFinder<Texture2D>.Get("UI/LR_RibbonMilitary", false);
        private static readonly Texture2D RibbonCiv = ContentFinder<Texture2D>.Get("UI/LR_RibbonCivic", false);
        private static readonly Texture2D BarTex = SolidColorMaterials.NewSolidColorTexture(new Color(0.85f, 0.68f, 0.3f));
        private static readonly Color Ink = new Color(0.84f, 0.8f, 0.72f);
        private static readonly Color GoldTint = new Color(1f, 0.82f, 0.42f);
        private static readonly Color Bronze = UIStyle.Accent;
        private static readonly string[] Numerals = { "", "I", "II", "III", "IV" };

        public Dialog_CampaignResearch()
        {
            doCloseX = true; forcePause = true; absorbInputAroundWindow = true; closeOnClickedOutside = true;
        }
        public override Vector2 InitialSize => new Vector2(Mathf.Min(UI.screenWidth - 30f, 1560f), Mathf.Min(UI.screenHeight - 30f, 920f));
        protected override float Margin => 12f;

        public override void DoWindowContents(Rect inRect)
        {
            UIStyle.WindowBg(this, inRect, Margin);
            var c = WorldComponent_Campaign.Get;
            if (c == null) { Close(); return; }
            string culture = c.Culture;
            var techs = DefDatabase<CampaignTechDef>.AllDefsListForReading.Where(t => t.culture == culture).ToList();

            // header: title, points a turn, what is being studied
            Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = Bronze;
            Widgets.Label(new Rect(0f, 0f, inRect.width, 36f), "TECHNOLOGY");
            Text.Font = GameFont.Small; Text.Anchor = TextAnchor.MiddleLeft; GUI.color = Color.white;
            GUI.DrawTexture(new Rect(8f, 4f, 28f, 28f), Icons.Research);
            Widgets.Label(new Rect(42f, 4f, 420f, 28f), $"Learning {c.ResearchPerTurn} (more is faster)   ·   {techs.Count(c.known.Contains)}/{techs.Count} known");
            var cur = new Rect(inRect.width - 470f, 8f, 420f, 22f);
            if (c.researching != null)
            {
                int tt = c.TurnsFor(c.researching);
                Widgets.FillableBar(cur, (float)c.researchProgress / Mathf.Max(1, tt), BarTex, BaseContent.BlackTex, false);
                Text.Anchor = TextAnchor.MiddleCenter;
                int rem = Mathf.Max(1, tt - c.researchProgress);
                Widgets.Label(cur, $"{c.researching.LabelCap}: {rem} turn{(rem == 1 ? "" : "s")} to go");
            }
            else { Text.Anchor = TextAnchor.MiddleRight; GUI.color = Bronze; Widgets.Label(cur, "Choose something to study."); }
            Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;

            float top = 44f, bandH = (inRect.height - top - 10f) / 2f;
            DrawBand(c, techs.Where(t => t.branch == "Military").ToList(), new Rect(0f, top, inRect.width, bandH - 6f), "MILITARY", RibbonMil);
            DrawBand(c, techs.Where(t => t.branch != "Military").ToList(), new Rect(0f, top + bandH + 4f, inRect.width, bandH - 6f), "CIVIC", RibbonCiv);
        }

        private static int Column(CampaignTechDef t) => t.tier <= 0 ? 0 : t.tier >= 5 ? 9 : (t.tier - 1) * 2 + 1 + t.col;

        private void DrawBand(WorldComponent_Campaign c, List<CampaignTechDef> techs, Rect band, string title, Texture2D ribbon)
        {
            UIStyle.Panel(band, false);

            var content = new Rect(band.x + 10f, band.y + 30f, band.width - 20f, band.height - 38f);
            const float side = 96f, gap = 14f;
            float pw = (content.width - 2f * side - 5f * gap) / 4f;
            float rowH = (content.height - 14f) / 5f;
            float d = Mathf.Clamp(rowH - 18f, 30f, 54f);
            bool labels = rowH - d >= 14f;

            // tier panels
            for (int i = 1; i <= 4; i++)
            {
                var pr = new Rect(content.x + side + gap + (i - 1) * (pw + gap), content.y - 4f, pw, content.height + 6f);
                if (TierTex != null) GUI.DrawTexture(pr, TierTex, ScaleMode.StretchToFill);
                else { Widgets.DrawBoxSolid(pr, new Color(0.86f, 0.8f, 0.68f)); Widgets.DrawBox(pr, 2); }
                var nr = new Rect(pr.x + 8f, pr.y + 7f, 34f, 22f);
                Widgets.DrawBoxSolid(nr, new Color(0.5f, 0.18f, 0.12f, 0.85f));
                Text.Anchor = TextAnchor.MiddleCenter; GUI.color = new Color(1f, 0.9f, 0.7f);
                Widgets.Label(nr, Numerals[i]);
                GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
            }

            // node centres
            Vector2 Pos(CampaignTechDef t)
            {
                float y = content.y + 4f + rowH * (t.row + 0.5f) - (labels ? 7f : 0f);
                if (t.tier <= 0) return new Vector2(content.x + side / 2f, y);
                if (t.tier >= 5) return new Vector2(content.xMax - side / 2f, y);
                float px = content.x + side + gap + (t.tier - 1) * (pw + gap);
                return new Vector2(px + pw * (t.col == 0 ? 0.3f : 0.72f), y);
            }
            float Size(CampaignTechDef t) => t.tier <= 0 || t.tier >= 5 ? d * 1.2f : d;
            var occupied = new HashSet<(int, int)>(techs.Select(t => (Column(t), t.row)));

            // arrows first, so the medallions sit on top of them
            foreach (var t in techs)
                foreach (var p in t.prerequisites.Where(techs.Contains))
                {
                    Vector2 a = Pos(p), b = Pos(t);
                    float x0 = a.x + Size(p) / 2f, x1 = b.x - Size(t) / 2f - 2f;
                    bool lit = c.known.Contains(p);
                    var col = lit ? new Color(0.84f, 0.47f, 0.24f, 0.9f) : new Color(Ink.r, Ink.g, Ink.b, 0.22f);
                    if (Mathf.Abs(a.y - b.y) < 1f) Widgets.DrawLine(new Vector2(x0, a.y), new Vector2(x1, b.y), col, 2f);
                    else
                    {
                        int g1 = Column(p), g2 = Column(t);
                        bool lateBlocked = Enumerable.Range(g1 + 1, Mathf.Max(0, g2 - g1 - 1)).Any(g => occupied.Contains((g, p.row)));
                        float xm = lateBlocked ? x0 + 12f : x1 - 12f;
                        Widgets.DrawLine(new Vector2(x0, a.y), new Vector2(xm, a.y), col, 2f);
                        Widgets.DrawLine(new Vector2(xm, a.y), new Vector2(xm, b.y), col, 2f);
                        Widgets.DrawLine(new Vector2(xm, b.y), new Vector2(x1, b.y), col, 2f);
                    }
                    Widgets.DrawLine(new Vector2(x1, b.y), new Vector2(x1 - 6f, b.y - 4f), col, 2f);
                    Widgets.DrawLine(new Vector2(x1, b.y), new Vector2(x1 - 6f, b.y + 4f), col, 2f);
                }

            // medallions
            foreach (var t in techs)
            {
                Vector2 ctr = Pos(t);
                float sz = Size(t);
                var r = new Rect(ctr.x - sz / 2f, ctr.y - sz / 2f, sz, sz);
                bool done = c.known.Contains(t), now = c.researching == t, avail = c.CanResearch(t);
                bool over = Mouse.IsOver(r);
                if (now)
                {
                    GUI.color = new Color(1f, 0.78f, 0.3f, 0.55f + 0.25f * Mathf.Sin(Time.realtimeSinceStartup * 4f));
                    GUI.DrawTexture(r.ExpandedBy(5f), t.Icon);
                }
                GUI.color = done ? GoldTint : now ? Color.white : avail ? new Color(0.95f, 0.93f, 0.9f) : new Color(0.6f, 0.58f, 0.55f, 0.75f);
                GUI.DrawTexture(over && (avail || done) ? r.ExpandedBy(2f) : r, t.Icon);
                GUI.color = Color.white;
                if (done && t.tier > 0)
                    GUI.DrawTexture(new Rect(r.xMax - 15f, r.yMax - 15f, 16f, 16f), Widgets.CheckboxOnTex);
                if (now)
                    Widgets.FillableBar(new Rect(r.x + 4f, r.yMax + 1f, r.width - 8f, 4f), (float)c.researchProgress / Mathf.Max(1, c.TurnsFor(t)), BarTex, BaseContent.BlackTex, false);
                if (labels && t.tier > 0 && t.tier < 5)
                {
                    Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.UpperCenter;
                    GUI.color = done ? new Color(0.95f, 0.78f, 0.5f) : avail || now ? Ink : new Color(Ink.r, Ink.g, Ink.b, 0.45f);
                    float lw = pw * 0.46f;
                    Widgets.Label(new Rect(ctr.x - lw / 2f, r.yMax + (now ? 4f : 1f), lw, 18f), t.LabelCap.Resolve().Truncate(lw));
                    GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
                }
                TooltipHandler.TipRegion(r, () => Tip(c, t), t.GetHashCode());
                if (avail && !now && Widgets.ButtonInvisible(r))
                {
                    c.researching = t; c.researchProgress = 0;
                    SoundDefOf.Tick_High.PlayOneShotOnCamera();
                }
            }

            // band ribbon on top of the frame
            var rb = new Rect(band.center.x - 130f, band.y - 3f, 260f, 34f);
            if (ribbon != null) GUI.DrawTexture(rb, ribbon);
            else Widgets.DrawBoxSolid(rb, new Color(0.3f, 0.1f, 0.08f));
            Text.Anchor = TextAnchor.MiddleCenter; GUI.color = new Color(1f, 0.92f, 0.75f);
            Widgets.Label(rb, title);
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
        }

        private static string Tip(WorldComponent_Campaign c, CampaignTechDef t)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(t.LabelCap.Resolve().Colorize(new Color(1f, 0.85f, 0.5f)));
            sb.AppendLine(t.description);
            string eff = t.Effects();
            if (!eff.NullOrEmpty()) { sb.AppendLine(); sb.AppendLine("Effects: " + eff); }
            sb.AppendLine();
            if (c.known.Contains(t)) sb.Append("Known.");
            else
            {
                int total = c.TurnsFor(t), left = Mathf.Max(1, total - (c.researching == t ? c.researchProgress : 0));
                sb.Append(c.researching == t ? $"Takes {total} turns: {left} to go." : $"Takes {total} turn{(total == 1 ? "" : "s")}.");
                var missing = t.prerequisites.Where(p => !c.known.Contains(p)).ToList();
                if (missing.Count > 0) sb.Append("\nNeeds first: " + string.Join(", ", missing.Select(p => p.label)));
                else if (c.researching != t) sb.Append("\nClick to study this next.");
                else sb.Append("\nBeing studied now.");
            }
            return sb.ToString();
        }
    }

    /// <summary>Right-click with one of your armies selected: march there. Runs before RimWorld's own world clicks.</summary>
    [HarmonyPatch(typeof(WorldSelector), "HandleWorldClicks")]
    public static class Patch_ArmyRightClick
    {
        public static bool Prefix()
        {
            var c = WorldComponent_Campaign.Get;
            if (c?.ruled == null || Event.current.type != EventType.MouseDown || Event.current.button != 1) return true;
            if (!(Find.WorldSelector.SingleSelectedObject is WorldObject_Army army) || army.Faction != c.ruled) return true;
            PlanetTile t = GenWorld.MouseTile(false);
            Event.current.Use();
            if (!t.Valid) return false;
            var foe = Find.WorldObjects.Settlements.FirstOrDefault(x => x.Tile.tileId == t.tileId && x.Faction != null && x.Faction != c.ruled);
            if (foe != null && !foe.Faction.HostileTo(c.ruled))
                Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation($"Attacking {foe.Name} means war with the {foe.Faction.Name}. Declare war?",
                    () => { WorldComponent_Campaign.DeclareWar(c.ruled, foe.Faction); army.OrderMarch(t.tileId); }, true));
            else if (army.OrderMarch(t.tileId)) SoundDefOf.Tick_High.PlayOneShotOnCamera();
            return false;
        }
    }

    // =====================================================================================================================
    // The army panel, Attila style: one card per battalion along the bottom of the screen
    // =====================================================================================================================

    [StaticConstructorOnStartup]
    public static class ArmyPanel
    {
        private static readonly Texture2D Card = ContentFinder<Texture2D>.Get("UI/LR_UnitCard", false);
        private static readonly Texture2D PanelTex = ContentFinder<Texture2D>.Get("UI/LR_ProvPanel", false);
        private static readonly Dictionary<string, Texture2D> Kind = new Dictionary<string, Texture2D>
        {
            { "Infantry", ContentFinder<Texture2D>.Get("UI/LR_Unit_Infantry", false) },
            { "Missile", ContentFinder<Texture2D>.Get("UI/LR_Unit_Missile", false) },
            { "Cavalry", ContentFinder<Texture2D>.Get("UI/LR_Unit_Cavalry", false) },
        };
        private static readonly Color Bronze = UIStyle.Accent;
        private static readonly Texture2D BarFull = SolidColorMaterials.NewSolidColorTexture(new Color(0.55f, 0.78f, 0.4f));
        private static readonly Texture2D BarMove = SolidColorMaterials.NewSolidColorTexture(new Color(0.85f, 0.7f, 0.35f));
        private static readonly Dictionary<string, Texture2D> Sym = new Dictionary<string, Texture2D>
        {
            { "Spear", ContentFinder<Texture2D>.Get("UI/LR_Sym_Spear", false) }, { "Sword", ContentFinder<Texture2D>.Get("UI/LR_Sym_Sword", false) },
            { "Bow", ContentFinder<Texture2D>.Get("UI/LR_Sym_Bow", false) }, { "Horse", ContentFinder<Texture2D>.Get("UI/LR_Sym_Horse", false) },
        };
        private static WorldObject_Army shown;

        // ---- the soldier shown on each card: a pawn of the right kind, in the right gear, generated once and kept
        private static readonly Dictionary<string, string> Prefix = new Dictionary<string, string>
        {
            { "LR_WesternEmpire", "West" }, { "LR_EasternEmpire", "East" }, { "LR_Sassanids", "Persian" }, { "LR_Vandals", "Vandal" },
            { "LR_Visigoths", "Goth" }, { "LR_Ostrogoths", "Ostro" }, { "LR_Franks", "Frank" }, { "LR_Saxons", "Saxon" }, { "LR_Huns", "Hun" },
        };
        private static readonly Dictionary<string, string[]> Kinds = new Dictionary<string, string[]>
        {   // levy, missile, line, cavalry, elite
            { "West", new[] { "LR_West_Lanciarius", "LR_West_Sagittarius", "LR_West_Legionarius", "LR_West_Eques", "LR_West_Centenarius" } },
            { "East", new[] { "LR_East_Lanciarius", "LR_East_Sagittarius", "LR_East_Legionarius", "LR_East_Eques", "LR_East_Centenarius" } },
            { "Persian", new[] { "LR_Persian_PaighanSpearman", "LR_Persian_Archer", "LR_Persian_Dailamite", "LR_Persian_Savaran", "LR_Persian_Immortal" } },
            { "Vandal", new[] { "LR_Vandal_Spearman", "LR_Vandal_Archer", "LR_Vandal_Warrior", "LR_Vandal_Raider", "LR_Vandal_NobleSwordsman" } },
            { "Goth", new[] { "LR_Goth_Spearman", "LR_Goth_Archer", "LR_Goth_Warrior", "LR_Goth_Rider", "LR_Goth_Comitatus" } },
            { "Ostro", new[] { "LR_Ostro_Spearman", "LR_Ostro_Archer", "LR_Ostro_Warrior", "LR_Ostro_Rider", "LR_Ostro_Comitatus" } },
            { "Frank", new[] { "LR_Frank_Spearman", "LR_Frank_Archer", "LR_Frank_Warrior", "LR_Frank_Rider", "LR_Frank_Antrustion" } },
            { "Saxon", new[] { "LR_Saxon_Spearman", "LR_Saxon_Archer", "LR_Saxon_Warrior", "LR_Saxon_Rider", "LR_Saxon_HearthGuard" } },
            { "Hun", new[] { "LR_Hun_SubjectSpearman", "LR_Hun_FootArcher", "LR_Hun_SubjectWarrior", "LR_Hun_HorseArcher", "LR_Hun_Noble" } },
        };
        private static readonly Dictionary<string, Pawn> Models = new Dictionary<string, Pawn>();
        private static readonly HashSet<string> Failed = new HashSet<string>();

        public static int Role(CampaignUnitDef u) =>
            u.kind == "Missile" ? 1 : u.kind == "Cavalry" ? 3 : u.barracksTier >= 3 ? 4 : u.barracksTier == 2 || u.requiresTech == "UnitLine2" ? 2 : 0;

        public static string Symbol(CampaignUnitDef u)
        {
            switch (Role(u)) { case 0: return "Spear"; case 1: return "Bow"; case 3: return "Horse"; default: return "Sword"; }
        }

        public static PawnKindDef KindFor(CampaignUnitDef u, Faction f)
        {
            if (u.pawnKind != null) return u.pawnKind;
            if (f == null || !Prefix.TryGetValue(f.def.defName, out string p) || !Kinds.TryGetValue(p, out var arr)) return null;
            return DefDatabase<PawnKindDef>.GetNamedSilentFail(arr[Role(u)]);
        }

        public static Pawn Model(CampaignUnitDef u, Faction f)
        {
            string key = u.defName + "|" + f?.def.defName;
            if (Models.TryGetValue(key, out var p) && p != null && !p.Destroyed) return p;
            if (Failed.Contains(key)) return null;
            try
            {
                var kind = KindFor(u, f);
                if (kind == null) { Failed.Add(key); return null; }
                p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, f, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true));
                Models[key] = p;
                return p;
            }
            catch (Exception e) { Failed.Add(key); Log.Warning("[Age of Migrations] unit portrait for " + u.defName + ": " + e.Message); return null; }
        }
        private static readonly HashSet<ArmyUnit> picked = new HashSet<ArmyUnit>();

        public static void Draw(WorldComponent_Campaign c, WorldObject_Army a)
        {
            if (shown != a) { shown = a; picked.Clear(); }
            picked.RemoveWhere(u => !a.units.Contains(u));
            const float W = 820f, H = 236f;
            var r = new Rect((UI.screenWidth - W) / 2f, UI.screenHeight - 96f - H, W, H);
            if (PanelTex != null) GUI.DrawTexture(r, PanelTex);
            else Widgets.DrawBoxSolid(r, new Color(0.1f, 0.09f, 0.08f, 0.92f));
            var inner = r.ContractedBy(16f);

            // header: emblem, name, numbers, movement
            if (a.Faction != null)
            {
                GUI.color = a.Faction.Color;
                GUI.DrawTexture(new Rect(inner.x, inner.y, 40f, 40f), a.Faction.def.FactionIcon, ScaleMode.ScaleToFit);
                GUI.color = Color.white;
            }
            Text.Font = GameFont.Medium;
            var nr = new Rect(inner.x + 48f, inner.y - 2f, 330f, 32f);
            Widgets.Label(nr, a.Label);
            if (Widgets.ButtonInvisible(nr)) Find.WindowStack.Add(new Dialog_NameArmy(a));
            TooltipHandler.TipRegion(nr, "Click to rename.");
            Text.Font = GameFont.Small;
            // the numbers, kept clear of the general's box
            const float GenW = 210f, MoveW = 200f;
            float statsW = inner.width - 48f - GenW - MoveW - 24f;
            var sr = new Rect(inner.x + 48f, inner.y + 30f, statsW, 20f);
            string stats = $"{a.units.Count}/{WorldObject_Army.MaxUnits} battalions  ·  {a.Men} men  ·  strength {Mathf.RoundToInt(a.Strength)}  ·  upkeep {a.Upkeep}";
            Text.Font = GameFont.Tiny; GUI.color = UIStyle.Accent;
            Widgets.Label(sr, stats.Truncate(sr.width));
            Text.Font = GameFont.Small; GUI.color = Color.white;
            TooltipHandler.TipRegion(sr, stats);
            var mv = new Rect(inner.xMax - MoveW, inner.y + 6f, MoveW, 16f);
            Widgets.FillableBar(mv, a.Speed > 0 ? (float)a.MovesLeft / a.Speed : 0f, BarMove);
            Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleCenter;
            Widgets.Label(mv, $"Movement {a.MovesLeft}/{a.Speed}");
            Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
            TooltipHandler.TipRegion(mv, "Tiles this army can still march this turn. Right-click on the map to march; End Turn restores it.");
            if (a.path.Count > 0)
            {
                GUI.color = Bronze;
                Widgets.Label(new Rect(inner.xMax - MoveW, inner.y + 26f, MoveW, 22f), $"Marching: {a.path.Count} tiles to go");
                GUI.color = Color.white;
            }
            // the general
            var g = a.General;
            var gr = new Rect(inner.xMax - MoveW - GenW - 12f, inner.y + 2f, GenW, 44f);
            UIStyle.Slot(gr);
            if (Mouse.IsOver(gr)) { GUI.color = UIStyle.HairLit; Widgets.DrawBox(gr, 1); GUI.color = Color.white; }
            Text.Font = GameFont.Tiny; GUI.color = new Color(0.8f, 0.75f, 0.65f);
            Widgets.Label(new Rect(gr.x + 8f, gr.y + 2f, gr.width - 16f, 16f), $"General · {g.Rank}, level {g.level}");
            Text.Font = GameFont.Small; GUI.color = new Color(0.95f, 0.88f, 0.7f);
            Widgets.Label(new Rect(gr.x + 8f, gr.y + 18f, gr.width - 16f, 24f), (g.name + (g.points > 0 && a.Faction == c.ruled ? $"  (+{g.points})" : "")).Truncate(gr.width - 16f));
            GUI.color = Color.white;
            if (g.points > 0 && a.Faction == c.ruled) { Widgets.DrawBoxSolid(new Rect(gr.xMax - 12f, gr.y + 5f, 7f, 7f), UIStyle.Ember); }
            TooltipHandler.TipRegion(gr, "The general's skills. Click to open.");
            if (Widgets.ButtonInvisible(gr)) Find.WindowStack.Add(new Dialog_General(a));

            // unit cards
            float cy = inner.y + 60f, cw = 68f, ch = 100f;
            for (int i = 0; i < WorldObject_Army.MaxUnits; i++)
            {
                var cr = new Rect(inner.x + i * (cw + 10f), cy, cw, ch);
                if (i >= a.units.Count)
                {
                    GUI.color = new Color(1f, 1f, 1f, 0.18f);
                    if (Card != null) GUI.DrawTexture(cr, Card);
                    GUI.color = Color.white;
                    continue;
                }
                var u = a.units[i];
                bool sel = picked.Contains(u);
                if (sel) Widgets.DrawBoxSolid(cr.ExpandedBy(3f), Bronze);
                if (Card != null) GUI.DrawTexture(cr, Card);
                var model = Model(u.def, a.Faction);
                var pr = new Rect(cr.x + 4f, cr.y + 4f, cw - 8f, ch - 26f);
                if (model != null)
                {
                    GUI.BeginGroup(pr);
                    GUI.DrawTexture(new Rect(-10f, -4f, pr.width + 20f, pr.height + 12f),
                        PortraitsCache.Get(model, new Vector2(pr.width + 20f, pr.height + 12f), Rot4.South, default(Vector3), 1.05f));
                    GUI.EndGroup();
                }
                else if (Kind.TryGetValue(u.def.kind, out var ic) && ic != null)
                    GUI.DrawTexture(new Rect(cr.x + 10f, cr.y + 10f, cw - 20f, cw - 20f), ic, ScaleMode.ScaleToFit);
                if (Sym.TryGetValue(Symbol(u.def), out var sym) && sym != null)
                    GUI.DrawTexture(new Rect(cr.xMax - 24f, cr.y + 4f, 20f, 20f), sym);
                if (u.def.barracksTier >= 3) { GUI.color = Bronze; Widgets.Label(new Rect(cr.x + 6f, cr.y + 2f, 20f, 20f), "★"); GUI.color = Color.white; }
                // experience: one chevron a level above the first, down the left edge
                for (int k = 1; k < u.xp; k++)
                {
                    float chy = cr.y + 24f + (k - 1) * 7f;
                    Widgets.DrawLine(new Vector2(cr.x + 5f, chy), new Vector2(cr.x + 9f, chy + 3f), UIStyle.Accent, 2f);
                    Widgets.DrawLine(new Vector2(cr.x + 9f, chy + 3f), new Vector2(cr.x + 13f, chy), UIStyle.Accent, 2f);
                }
                Widgets.FillableBar(new Rect(cr.x + 8f, cr.yMax - 15f, cw - 16f, 7f), (float)u.men / u.def.men, BarFull);
                Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.UpperCenter;
                Widgets.Label(new Rect(cr.x - 6f, cr.yMax + 1f, cw + 12f, 18f), u.def.LabelCap);
                Widgets.DrawBoxSolid(new Rect(cr.x + 14f, cr.yMax - 30f, cw - 28f, 14f), new Color(0f, 0f, 0f, 0.6f));
                Widgets.Label(new Rect(cr.x, cr.yMax - 31f, cw, 18f), $"{u.men}/{u.def.men}");
                Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
                TooltipHandler.TipRegion(cr, $"{u.def.LabelCap}\n{u.def.description}\n\n{u.men} of {u.def.men} men, strength {Mathf.RoundToInt(u.Strength)}, upkeep {u.def.upkeep}.\nExperience {u.xp}/{ArmyUnit.MaxXp}: {ArmyUnit.XpName(u.xp)} ({u.XpFactor:0%} strength; better aim, harder blows and steadier nerves in battle). Every battle it lives through adds a level.\nClick to select, shift-click for several.");
                if (Widgets.ButtonInvisible(cr))
                {
                    if (!Event.current.shift) { bool was = sel && picked.Count == 1; picked.Clear(); if (!was) picked.Add(u); }
                    else if (sel) picked.Remove(u); else picked.Add(u);
                }
            }

            // actions
            var here = Find.WorldObjects.Settlements.FirstOrDefault(s => s.Tile.tileId == a.At && s.Faction == c.ruled);
            var h = here != null ? c.HoldingOf(here) : null;
            var others = c.Armies.Where(o => o != a && o.At == a.At && !o.IsHorde).ToList();
            float bx = inner.x, by = inner.yMax - 28f, bw = 128f;
            bool Btn(string label, string tip, bool enabled = true)
            {
                var br = new Rect(bx, by, bw, 28f);
                bx += bw + 6f;
                TooltipHandler.TipRegion(br, tip);
                if (!enabled) { GUI.color = Color.gray; UIStyle.Button(br, label, true, true, false); GUI.color = Color.white; return false; }
                return UIStyle.Button(br, label);
            }
            if (h != null && !a.IsHorde)
            {
                int free = WorldObject_Army.MaxUnits - a.units.Count;
                if (Btn($"Take garrison ({h.garrison.Count})", "Battalions waiting in this settlement join the army.", h.garrison.Count > 0 && free > 0))
                {
                    int n = Mathf.Min(free, h.garrison.Count);
                    a.units.AddRange(h.garrison.Take(n)); h.garrison.RemoveRange(0, n);
                }
                if (Btn("Leave in garrison", "The selected battalions stay behind to defend this settlement.", picked.Count > 0))
                {
                    h.garrison.AddRange(picked); a.units.RemoveAll(picked.Contains); picked.Clear();
                    if (a.units.Count == 0) { a.Destroy(); return; }
                }
                if (Btn("Recruit", "Train new battalions in this settlement (they wait in the garrison).")) Find.WindowStack.Add(new Dialog_Military(h));
            }
            if (!a.IsHorde && Btn("Split off", "The selected battalions form a new army here.", picked.Count > 0 && picked.Count < a.units.Count))
            {
                var na = c.SplitArmy(a, picked.ToList());
                picked.Clear();
                if (na != null) Find.WorldSelector.Select(na);
            }
            if (others.Count > 0 && Btn("Merge", "Armies on this spot join this one (up to ten battalions).", a.units.Count < WorldObject_Army.MaxUnits))
                foreach (var o in others)
                {
                    int n = Mathf.Min(WorldObject_Army.MaxUnits - a.units.Count, o.units.Count);
                    a.units.AddRange(o.units.Take(n)); o.units.RemoveRange(0, n);
                    if (o.units.Count == 0) o.Destroy();
                }
            if (Btn("Disband", "Send the selected battalions home. Their men return to the manpower pool.", picked.Count > 0))
            {
                c.manpower += picked.Sum(u => u.men);
                a.units.RemoveAll(picked.Contains); picked.Clear();
                if (a.units.Count == 0 && !a.IsHorde) { a.Destroy(); return; }
            }
            if (a.IsHorde && Btn("Settle here", "Found a new settlement on this spot with everything the people carried.")) c.SettleHorde(a);
            GameComponent_TopBar.BlockClicks(r);
            if (a.siegeOf != null) SiegeUI.Draw(c, a, r);
            else if (a.Faction == c.ruled) Stances(a, r);
            if (a.siegeOf == null && a.Faction == c.ruled && a.IsHorde) HordeCampUI.Draw(c, a, r);
        }

        private static readonly (ArmyStance s, string tip)[] StanceList =
        {
            (ArmyStance.Normal, "Normal: the army marches and fights as usual."),
            (ArmyStance.ForcedMarch, "Forced march: +50% movement, but the army cannot attack or lay sieges, and fights at −25% if it is attacked."),
            (ArmyStance.Encamped, "Encamped: the army makes camp and does not move. Its battalions refill every turn wherever it stands (25% a turn, from your manpower), and it defends at +15%."),
        };

        private static void Stances(WorldObject_Army a, Rect panel)
        {
            var strip = new Rect(panel.x + 16f, panel.y - 34f, 3 * 132f + 2 * 6f + 12f, 34f);
            UIStyle.Panel(strip, false);
            float x = strip.x + 6f;
            foreach (var (s, tip) in StanceList)
            {
                var br = new Rect(x, strip.y + 4f, 132f, 26f);
                bool on = a.stance == s;
                if (on)
                {
                    // the chosen stance: lit, with the ember underline
                    Widgets.DrawBoxSolid(br, new Color(1f, 1f, 1f, 0.06f));
                    GUI.color = UIStyle.HairLit; Widgets.DrawBox(br, 1);
                    Widgets.DrawBoxSolid(new Rect(br.x, br.yMax - 2f, br.width, 2f), UIStyle.Ember);
                    GUI.color = UIStyle.Lit;
                }
                Text.Anchor = TextAnchor.MiddleCenter;
                if (on) { Widgets.Label(br, WorldObject_Army.StanceLabel(s)); GUI.color = Color.white; }
                else if (UIStyle.Button(br, WorldObject_Army.StanceLabel(s))) { a.SetStance(s); SoundDefOf.Tick_High.PlayOneShotOnCamera(); }
                Text.Anchor = TextAnchor.UpperLeft;
                TooltipHandler.TipRegion(br, tip);
                x += 138f;
            }
            GameComponent_TopBar.BlockClicks(strip);
        }
    }

    public class Dialog_NameArmy : Window
    {
        private readonly WorldObject_Army army;
        private string name;
        public Dialog_NameArmy(WorldObject_Army a) { army = a; name = a.Label; doCloseX = true; closeOnAccept = false; absorbInputAroundWindow = true; }
        public override Vector2 InitialSize => new Vector2(400f, 150f);
        public override void DoWindowContents(Rect inRect)
        {
            UIStyle.WindowBg(this, inRect, Margin);
            Widgets.Label(new Rect(0f, 0f, inRect.width, 26f), "Name of the army:");
            name = Widgets.TextField(new Rect(0f, 30f, inRect.width, 32f), name);
            if (UIStyle.Button(new Rect(inRect.width - 120f, inRect.height - 34f, 120f, 34f), "OK") || (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Return))
            {
                if (!name.NullOrEmpty()) army.name = name;
                Close();
            }
        }
    }
}

namespace AgeOfMigrations
{
    /// <summary>The marching orders of your armies, drawn on the screen over the map: the road ahead, chevrons along it
    /// pointing the way, and an arrowhead where it ends. The part the army walks this turn is bright, the rest faint.</summary>
    [StaticConstructorOnStartup]
    public static class ArmyRoutes
    {
        private static readonly Texture2D Arrow;
        static ArmyRoutes()
        {
            const int n = 64;
            Arrow = new Texture2D(n, n, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var px = new Color[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    // a triangle pointing right, with a soft edge
                    float fx = x / (float)(n - 1), fy = Mathf.Abs(y / (float)(n - 1) - 0.5f) * 2f;
                    float inside = (1f - fx) - fy;
                    float a = Mathf.Clamp01(inside * 18f);
                    px[y * n + x] = new Color(1f, 1f, 1f, a);
                }
            Arrow.SetPixels(px); Arrow.Apply();
        }

        private static bool Visible(Vector3 p)
        {
            var cam = Find.WorldCamera;
            if (cam == null) return true;
            return Vector3.Dot(p.normalized, (cam.transform.position - p).normalized) > 0.08f;
        }

        public static void Draw(WorldComponent_Campaign c)
        {
            if (Event.current.type != EventType.Repaint || c?.ruled == null) return;
            var layer = Find.WorldGrid.Surface;
            var bright = new Color(1f, 0.86f, 0.38f, 0.95f);
            var faint = new Color(1f, 0.86f, 0.38f, 0.6f);
            var shadow = new Color(0f, 0f, 0f, 0.6f);
            foreach (var a in c.Armies)
            {
                if (a.path == null || a.path.Count == 0 || a.Destroyed) continue;
                bool sel = Find.WorldSelector.IsSelected(a);
                float w = sel ? 4f : 3f;
                // the road through the tile centres, smoothed so it does not zig-zag across the hexes
                var raw = new List<Vector3> { a.DrawPos };
                foreach (int t in a.path) raw.Add(layer.GetTileCenter(t));
                var pts = new List<Vector3>(raw.Count);
                for (int i = 0; i < raw.Count; i++)
                {
                    if (i == 0 || i == raw.Count - 1) { pts.Add(raw[i]); continue; }
                    int lo = Mathf.Max(0, i - 2), hi = Mathf.Min(raw.Count - 1, i + 2);
                    var sum = Vector3.zero; for (int k = lo; k <= hi; k++) sum += raw[k];
                    pts.Add(sum / (hi - lo + 1));
                }
                int moves = a.MovesLeft;
                var scr = pts.Select(p => GenWorldUI.WorldToUIPosition(p)).ToList();
                var vis = pts.Select(Visible).ToList();
                // shadow first, then the line, so the shadow never crosses over the gold
                for (int pass = 0; pass < 2; pass++)
                    for (int i = 1; i < scr.Count; i++)
                    {
                        if (!vis[i] || !vis[i - 1]) continue;
                        if (pass == 0) Widgets.DrawLine(scr[i - 1] + new Vector2(1.5f, 2f), scr[i] + new Vector2(1.5f, 2f), shadow, w + 1.5f);
                        else Widgets.DrawLine(scr[i - 1], scr[i], i <= moves ? bright : faint, w);
                    }
                // chevrons at even spacing along the road, pointing the way
                float gap = sel ? 70f : 90f, run = gap * 0.5f;
                for (int i = 1; i < scr.Count; i++)
                {
                    if (!vis[i] || !vis[i - 1]) continue;
                    var d = scr[i] - scr[i - 1]; float len = d.magnitude;
                    if (len < 0.01f) continue;
                    float pos = 0f;
                    while (run + (len - pos) >= gap)
                    {
                        pos += gap - run; run = 0f;
                        if (i == scr.Count - 1 && len - pos < gap * 0.6f) break;   // not too near the arrowhead
                        var at = scr[i - 1] + d / len * pos;
                        Head(at - d / len, at + d / len * 5f, i <= moves ? bright : faint, sel ? 13f : 11f);
                    }
                    run += len - pos;
                }
                int n = scr.Count - 1;
                if (n >= 1 && vis[n])
                {
                    // the arrowhead: pointing along the last stretch of the road
                    int back = n; while (back > 0 && (scr[n] - scr[back]).magnitude < 12f) back--;
                    var to = scr[n] + (scr[n] - scr[back]).normalized * (sel ? 10f : 8f);
                    Head(scr[back], to, n <= moves ? bright : faint, sel ? 28f : 22f);
                }
            }
            GUI.color = Color.white;
        }

        private static void Head(Vector2 from, Vector2 to, Color col, float size)
        {
            var d = to - from;
            if (d.sqrMagnitude < 0.5f) return;
            float ang = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;
            var m = GUI.matrix;
            UI.RotateAroundPivot(ang, to);
            GUI.color = new Color(0f, 0f, 0f, 0.6f);
            GUI.DrawTexture(new Rect(to.x - size + 2f, to.y - size / 2f + 2f, size, size), Arrow);
            GUI.color = col;
            GUI.DrawTexture(new Rect(to.x - size, to.y - size / 2f, size, size), Arrow);
            GUI.matrix = m;
            GUI.color = Color.white;
        }
    }
}
