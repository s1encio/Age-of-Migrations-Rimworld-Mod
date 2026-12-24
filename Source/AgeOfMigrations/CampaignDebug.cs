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
    /// The campaign debug menu: for testing. Open with the "Debug" button at the top left of the campaign map
    /// (always in the spectator campaign; in a normal campaign when RimWorld's development mode is on).
    /// It works on what is selected on the world map: an army or a settlement.
    /// </summary>
    public class Dialog_CampaignDebug : Window
    {
        private Vector2 scroll;
        public override Vector2 InitialSize => new Vector2(760f, 640f);

        public Dialog_CampaignDebug()
        {
            doCloseX = true; draggable = true; preventCameraMotion = false; absorbInputAroundWindow = false;
            closeOnClickedOutside = false; forcePause = false; onlyOneOfTypeAllowed = true;
        }

        public static bool Allowed(WorldComponent_Campaign c) => c?.ruled != null && (c.spectator || Prefs.DevMode || Admin.On);

        private static WorldComponent_Campaign C => WorldComponent_Campaign.Get;
        private static WorldObject_Army SelArmy => Find.WorldSelector.SingleSelectedObject as WorldObject_Army;
        private static Settlement SelTown => Find.WorldSelector.SingleSelectedObject as Settlement;

        private static IEnumerable<Faction> Peoples => Find.FactionManager.AllFactionsListForReading
            .Where(f => !f.IsPlayer && !f.Hidden && !f.defeated && (CampaignAI.SettlementsOf(f).Any() || CampaignAI.AllArmies.Any(a => a.Faction == f)))
            .OrderBy(f => f.Name);

        private static void PickFaction(string title, Action<Faction> act, IEnumerable<Faction> from = null)
        {
            var opts = (from ?? Peoples).Select(f => new FloatMenuOption(f.Name, () => act(f), f.def.FactionIcon, f.Color)).ToList();
            if (opts.Count == 0) { Messages.Message("No people to choose.", MessageTypeDefOf.RejectInput, false); return; }
            Find.WindowStack.Add(new FloatMenu(opts, title));
        }

        private static void Done(string what) { Messages.Message("[Debug] " + what, MessageTypeDefOf.SilentInput, false); SoundDefOf.Tick_High.PlayOneShotOnCamera(); }

        private static Settlement HomeOf(Faction f, Settlement near = null)
        {
            var towns = CampaignAI.SettlementsOf(f).ToList();
            if (towns.Count == 0) return null;
            if (near == null) return towns.OrderByDescending(s => GameComponent_RomanCapitals.IsCapital(s, out _) ? 1 : 0).First();
            return towns.OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Tile, near.Tile)).First();
        }

        private float viewH = 900f;
        public override void DoWindowContents(Rect inRect)
        {
            UIStyle.WindowBg(this, inRect, Margin);
            var c = C;
            if (c == null) { Close(); return; }
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(0f, 0f, inRect.width, 34f), "Campaign debug");
            Text.Font = GameFont.Small;
            var sel = Find.WorldSelector.SingleSelectedObject;
            GUI.color = new Color(0.8f, 0.75f, 0.65f);
            Widgets.Label(new Rect(0f, 34f, inRect.width, 24f),
                $"Turn {c.turn + 1}, {c.Season} {c.Year} AD   ·   " + (c.spectator ? "Spectating" : "Ruling the " + c.ruled.Name) +
                "   ·   Selected: " + (sel == null ? "nothing (click an army or a town on the map)" : sel.LabelCap));
            GUI.color = Color.white;

            var outer = new Rect(0f, 64f, inRect.width, inRect.height - 64f);
            float colW = (outer.width - 30f) / 2f;
            var view = new Rect(0f, 0f, outer.width - 16f, Mathf.Max(outer.height, viewH));
            Widgets.BeginScrollView(outer, ref scroll, view);
            // one listing in two columns (two listings begun together nest inside each other, and the right one was
            // clipped away: an empty window)
            var left = new Listing_Standard { ColumnWidth = colW };
            left.Begin(new Rect(0f, 0f, view.width, 4000f));
            var right = left;

            // ---------------------------------------------------------------- turns
            if (!c.spectator)
            {
                left.Label("<b>Admin</b>");
                left.CheckboxLabeled("Instant research", ref Admin.instantResearch, "Whatever you choose to research is learned at once.");
                left.CheckboxLabeled("Instant building", ref Admin.instantBuild, "Buildings and town upgrades finish the moment you order them.");
                left.CheckboxLabeled("Instant training", ref Admin.instantTrain, "Recruits are ready the moment you order them.");
                left.CheckboxLabeled("Free building and training", ref Admin.free, "Buildings and recruits cost no gold or manpower.");
                left.CheckboxLabeled("Unlimited movement", ref Admin.endlessMoves, "Your armies never run out of moves.");
                left.CheckboxLabeled("The AI stands still", ref Admin.freezeAI, "The other peoples skip their turns: no marches, no wars, no building.");
                if (left.ButtonText("+1,000 gold")) { c.treasury += 1000; Done("+1,000 gold"); }
                if (left.ButtonText("+10,000 gold, +1,000 manpower")) { c.treasury += 10000; c.manpower += 1000; Done("gold and manpower"); }
                if (left.ButtonText("Learn every technology")) { foreach (var t in DefDatabase<CampaignTechDef>.AllDefsListForReading.Where(t => t.culture == c.Culture)) if (!c.known.Contains(t)) c.known.Add(t); c.researching = null; Done("all technologies known"); }
                if (left.ButtonText("Finish all building and training now")) { Admin.FinishAll(c); Done("all finished"); }
                if (left.ButtonText("All your armies: full and elite")) { foreach (var a in c.Armies) foreach (var u in a.units) { u.men = u.def.men; u.xp = ArmyUnit.MaxXp; } Done("armies full and elite"); }
                if (left.ButtonText("All your towns: enough people to grow a size")) { foreach (var h in c.holdings) h.population = Mathf.Max(h.population, h.NextPopulation); Done("towns grown"); }
                left.Gap(10f);
            }
            left.Label("<b>Turns</b>");
            if (left.ButtonText("End the turn now")) { if (!TurnCycle.Running) c.EndTurn(); }
            if (left.ButtonText("Run 5 turns, fast")) { c.debugTurns = 5; Done("running 5 turns"); }
            if (left.ButtonText("Run 20 turns, fast")) { c.debugTurns = 20; Done("running 20 turns"); }
            if (c.debugTurns > 0 && left.ButtonText($"Stop ({c.debugTurns} turns left)")) { c.debugTurns = 0; TurnCycle.debugFast = false; }
            left.CheckboxLabeled("Fast marches (do not show the AI moving)", ref TurnCycle.debugFast);
            if (c.spectator) left.CheckboxLabeled("Turns go by on their own (Auto)", ref c.autoTurns);
            left.Gap(8f);

            // ---------------------------------------------------------------- who you are
            left.Label("<b>Control</b>");
            if (left.ButtonText("Take control of a people...")) PickFaction("Rule which people?", f => { TakeControl(c, f); Done("you rule the " + f.Name); });
            if (!c.spectator && left.ButtonText("Back to spectating")) { TakeControl(c, null); Done("spectating"); }
            if (!c.spectator && left.ButtonText("+10,000 gold, +1,000 manpower")) { c.treasury += 10000; c.manpower += 1000; Done("gold and manpower"); }
            if (!c.spectator && left.ButtonText("Learn every technology"))
            {
                foreach (var t in DefDatabase<CampaignTechDef>.AllDefsListForReading) if (!c.known.Contains(t)) c.known.Add(t);
                c.researching = null; Done("all technologies known");
            }
            left.Gap(8f);

            // ---------------------------------------------------------------- peoples
            left.Label("<b>Peoples</b>");
            if (left.ButtonText("Give a people 5,000 gold...")) PickFaction("Gold for whom?", f => { CampaignAI.State(c, f).gold += 5000; Done($"5,000 gold to the {f.Name}"); });
            if (left.ButtonText("Raise an army for a people...")) PickFaction("An army for whom?", f =>
            {
                var home = SelTown != null && SelTown.Faction == f ? SelTown : HomeOf(f, SelTown);
                if (home == null) { Messages.Message($"The {f.Name} have no town to raise an army in.", MessageTypeDefOf.RejectInput, false); return; }
                var a = CampaignAI.Raise(c, f, home, WorldObject_Army.MaxUnits);
                if (a != null) { Find.WorldSelector.ClearSelection(); Find.WorldSelector.Select(a); Done($"army raised at {home.Name}"); }
            });
            if (left.ButtonText("Declare war: A on B...")) PickFaction("Who declares war?", a => PickFaction($"The {a.Name} declare war on...", b =>
            {
                if (b == c.ruled && !c.spectator) Diplomacy.DeclareWar(a); else if (a == c.ruled && !c.spectator) Diplomacy.DeclareWar(b);
                else WorldComponent_Campaign.DeclareWar(a, b);
                Done($"war: {a.Name} and {b.Name}");
            }, Peoples.Where(x => x != a).Concat(c.spectator ? Enumerable.Empty<Faction>() : new[] { c.ruled }).Distinct()),
                Peoples.Concat(c.spectator ? Enumerable.Empty<Faction>() : new[] { c.ruled }).Distinct());
            if (left.ButtonText("Make peace: A with B...")) PickFaction("Who makes peace?", a => PickFaction($"The {a.Name} make peace with...", b =>
            {
                if (!c.spectator && (a == c.ruled || b == c.ruled)) Diplomacy.MakePeace(a == c.ruled ? b : a);
                else { a.TryAffectGoodwillWith(b, 200, false, false); }
                Done($"peace: {a.Name} and {b.Name}");
            }, Peoples.Where(x => x != a && x.HostileTo(a)).Concat(!c.spectator && c.ruled.HostileTo(a) ? new[] { c.ruled } : Enumerable.Empty<Faction>())),
                Peoples.Concat(c.spectator ? Enumerable.Empty<Faction>() : new[] { c.ruled }).Distinct());
            if (left.ButtonText("Forget every people's aims (new goals)")) { foreach (var st in c.ai) st.goals = null; Done("aims redrawn"); }

            // ---------------------------------------------------------------- the selected army
            float leftH = left.CurHeight;
            left.NewColumn();
            right.Label("<b>Selected army</b>");
            var army = SelArmy;
            if (army == null) { GUI.color = Color.gray; right.Label("Select an army on the map."); GUI.color = Color.white; }
            else
            {
                if (right.ButtonText("Fill every battalion")) { foreach (var u in army.units) u.men = u.def.men; Done("battalions filled"); }
                if (right.ButtonText("Make every battalion elite (experience 5)")) { foreach (var u in army.units) u.xp = ArmyUnit.MaxXp; Done("elite"); }
                if (right.ButtonText("Make every battalion recruits (experience 1)")) { foreach (var u in army.units) u.xp = 1; Done("recruits"); }
                if (right.ButtonText("General +3 levels")) { army.General.level += 3; army.General.points += 3; Done("general promoted"); }
                if (right.ButtonText("Add a battalion of each kind it can recruit"))
                {
                    var cu = WorldComponent_Campaign.CultureOf(army.Faction.def);
                    foreach (var d in DefDatabase<CampaignUnitDef>.AllDefsListForReading.Where(d => d.culture == cu && (d.factions.NullOrEmpty() || d.factions.Contains(army.Faction.def))).Take(WorldObject_Army.MaxUnits - army.units.Count))
                        army.units.Add(new ArmyUnit(d));
                    Done("battalions added");
                }
                if (right.ButtonText($"Siege engines: {Siege.MaxRams} rams, {Siege.MaxOnagers} onagers")) { army.rams = Siege.MaxRams; army.onagers = Siege.MaxOnagers; Done("engines"); }
                if (right.ButtonText("Full moves this turn")) { army.movesLeft = -1; army.foughtTurn = -1; army.lostTurn = -99; Done("moves restored"); }
                if (right.ButtonText("Lose half its men")) { WorldComponent_Campaign.Bleed(army, 0.5f); Done("half lost"); }
                if (right.ButtonText("Fight the nearest enemy army (auto-resolve)"))
                {
                    var foe = CampaignAI.AllArmies.Where(o => o.Faction != army.Faction && o.Faction.HostileTo(army.Faction) && !o.Destroyed)
                        .OrderBy(o => Find.WorldGrid.ApproxDistanceInTiles(o.AtTile, army.AtTile)).FirstOrDefault();
                    if (foe == null) Messages.Message("No enemy army.", MessageTypeDefOf.RejectInput, false);
                    else { army.foughtTurn = foe.foughtTurn = -1; CampaignBattle.resolving = true; try { CampaignAI.Battle(c, army, foe); } finally { CampaignBattle.resolving = false; } Done("battle fought"); }
                }
                if (army.siegeOf == null && right.ButtonText("Besiege the nearest enemy town"))
                {
                    var town = Find.WorldObjects.Settlements.Where(s => s.Faction != null && s.Faction != army.Faction && s.Faction.HostileTo(army.Faction))
                        .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Tile, army.AtTile)).FirstOrDefault();
                    if (town == null) Messages.Message("No enemy town.", MessageTypeDefOf.RejectInput, false);
                    else
                    {
                        // set the army down beside the town
                        var nb = new List<PlanetTile>(); Find.WorldGrid.Surface.GetTileNeighbors(town.Tile.tileId, nb);
                        var spot = nb.FirstOrDefault(t => Pathing.Passable(Find.WorldGrid.Surface, t.tileId));
                        if (spot.Valid) { army.at = spot.tileId; army.Tile = spot; army.path.Clear(); army.destination = -1; }
                        Siege.Begin(c, army, town); Done("siege of " + town.Name);
                    }
                }
                if (army.siegeOf != null)
                {
                    var s = army.siegeOf;
                    if (right.ButtonText("Siege: one more turn")) { army.siegeTurns++; Done($"siege turn {army.siegeTurns}"); }
                    if (right.ButtonText("Siege: the food is gone")) { army.siegeTurns = Siege.Supplies(c, s) + 1; Done("starving"); }
                    if (right.ButtonText("Siege: the garrison is gone (annex)")) { army.siegeTurns = Siege.Life(c, s); Done("ready to annex"); }
                    if (right.ButtonText("Assault now")) Siege.Assault(c, army);
                }
                if (right.ButtonText("Destroy this army")) { army.units.Clear(); CampaignAI.Scatter(c, army); Done("destroyed"); }
            }
            right.Gap(8f);

            // ---------------------------------------------------------------- the selected settlement
            right.Label("<b>Selected settlement</b>");
            var town2 = SelTown;
            if (town2 == null) { GUI.color = Color.gray; right.Label("Select a town or camp on the map."); GUI.color = Color.white; }
            else
            {
                if (town2.Faction != c.ruled && !c.spectator && right.ButtonText("Capture it now"))
                {
                    town2.SetFaction(c.ruled); Territory.Invalidate(); c.SyncHoldings(); Done($"{town2.Name} is yours");
                }
                if (right.ButtonText("Give it to a people...")) PickFaction($"{town2.Name} goes to...", f =>
                {
                    town2.SetFaction(f); Territory.Invalidate(); c.SyncHoldings(); Done($"{town2.Name} now belongs to the {f.Name}");
                }, Peoples.Concat(c.spectator ? Enumerable.Empty<Faction>() : new[] { c.ruled }).Distinct());
                if (town2.Faction != null && right.ButtonText($"Raise an army here for the {town2.Faction.Name}"))
                {
                    var a = CampaignAI.Raise(c, town2.Faction, town2, WorldObject_Army.MaxUnits);
                    if (a != null) { Find.WorldSelector.ClearSelection(); Find.WorldSelector.Select(a); Done("army raised"); }
                }
                if (right.ButtonText("Visit it")) { Find.WindowStack.TryRemove(this); CampaignUI.VisitTown(town2); }
            }
            right.Gap(8f);

            // ---------------------------------------------------------------- the map
            right.Label("<b>Map</b>");
            if (right.ButtonText("Repaint the territories")) { Territory.Invalidate(); Territory.RefreshIfChanged(); Done("repainted"); }

            viewH = Mathf.Max(leftH, right.CurHeight) + 20f;
            left.End();
            Widgets.EndScrollView();
        }

        /// <summary>Rule another people (or nobody, to spectate again), keeping the campaign as it stands.</summary>
        public static void TakeControl(WorldComponent_Campaign c, Faction f)
        {
            var me = Faction.OfPlayer;
            c.ruled = f ?? me;
            c.spectator = f == null;
            c.holdings.Clear();
            c.SyncHoldings(true);
            c.startArmiesGiven = true;
            if (f != null && me != null && f != me)
            {
                me.TryAffectGoodwillWith(f, 200, false, false);
                foreach (var other in Find.FactionManager.AllFactions)
                {
                    if (other == me || other == f || other.Hidden || other.def.permanentEnemy) continue;
                    int delta = f.GoodwillWith(other) - me.GoodwillWith(other);
                    if (delta != 0) me.TryAffectGoodwillWith(other, delta, false, false);
                }
            }
            Territory.Invalidate();
        }
    }
}

namespace AgeOfMigrations
{
    /// <summary>Admin mode (mod settings): tools for testing the campaign. The switches last for the session.</summary>
    public static class Admin
    {
        public static bool On => AoMMod.Settings?.adminMode == true;
        public static bool instantResearch, instantBuild, instantTrain, free, endlessMoves, freezeAI;

        /// <summary>Every frame on the campaign map: what is switched on happens at once.</summary>
        public static void Tick(WorldComponent_Campaign c)
        {
            if (!On || c?.ruled == null || c.spectator) return;
            if (instantResearch && c.researching != null)
            {
                if (!c.known.Contains(c.researching)) c.known.Add(c.researching);
                Messages.Message($"Research complete: {c.researching.LabelCap}.", MessageTypeDefOf.PositiveEvent, false);
                c.researching = null; c.researchProgress = 0;
            }
            if (instantBuild || instantTrain) FinishAll(c, instantBuild, instantTrain);
            if (endlessMoves) foreach (var a in c.Armies) if (a.movesLeft >= 0 && a.movesLeft < a.Speed) a.movesLeft = -1;
        }

        public static void FinishAll(WorldComponent_Campaign c, bool build = true, bool train = true)
        {
            foreach (var h in c.holdings.Concat(c.Hordes).Where(x => x != null).ToList())
            {
                if (train)
                {
                    foreach (var o in h.recruiting) h.garrison.Add(new ArmyUnit(o.def));
                    h.recruiting.Clear();
                    if (h.settlement == null)
                    {
                        var ha = NomadHordes.ArmyOf(h);
                        while (ha != null && h.garrison.Count > 0 && ha.units.Count < WorldObject_Army.MaxUnits) { ha.units.Add(h.garrison[0]); h.garrison.RemoveAt(0); }
                    }
                }
                if (build)
                {
                    if (h.building != null)
                    {
                        h.EnsureSlots();
                        if (h.buildSlot >= 0 && h.buildSlot < h.slots.Count) h.slots[h.buildSlot] = h.building;
                        h.building = null; h.buildSlot = -1; h.turnsLeft = 0;
                    }
                    if (h.Upgrading) { h.upgradeTurns = 0; h.level = Mathf.Min(Holding.MaxLevel, h.level + 1); h.EnsureSlots(); }
                }
            }
        }

        /// <summary>In a battle: win or lose it on the spot.</summary>
        public static void BattleButtons()
        {
            if (!On || !CustomBattle.Active) return;
            var b = CustomBattle.Get;
            if (b == null || b.over) return;
            var w = new Rect((UI.screenWidth - 640f) / 2f - 160f, 8f, 150f, 28f);
            if (UIStyle.Button(w, "Admin: win")) Decide(b, true);
            if (UIStyle.Button(new Rect(w.x, w.yMax + 4f, w.width, w.height), "Admin: lose")) Decide(b, false);
        }

        private static void Decide(CustomBattle b, bool win)
        {
            // the beaten side falls where it stands, then the battle is called
            foreach (var u in b.units.Where(u => u.player != win).ToList())
                foreach (var p in u.men.Where(p => p != null && !p.Dead && !p.Destroyed).ToList())
                    p.Kill(null);
            b.Finish(win);
        }
    }
}

namespace AgeOfMigrations
{
    /// <summary>The History tab's mood graph averages the colonists' mood; a campaign has no colonists, so RimWorld
    /// threw an error every few seconds. With nobody to ask, the mood is simply 0.</summary>
    [HarmonyLib.HarmonyPatch(typeof(RimWorld.HistoryAutoRecorderWorker_ColonistMood), "PullRecord")]
    public static class Patch_NoColonistsNoMood
    {
        public static bool Prefix(ref float __result)
        {
            // averaged here over whoever has a mood at all: the game's own average failed when no colonist on the maps had one
            float sum = 0f; int n = 0;
            foreach (var p in PawnsFinder.AllMaps_FreeColonists)
            {
                var m = p?.needs?.mood;
                if (m == null) continue;
                sum += m.CurLevelPercentage * 100f; n++;
            }
            __result = n > 0 ? sum / n : 0f;
            return false;
        }
    }
}

namespace AgeOfMigrations
{
    /// <summary>The vanilla learning helper (tips about colonists, mounts and fishing) has nothing to teach in the campaign.</summary>
    [HarmonyLib.HarmonyPatch(typeof(RimWorld.LearningReadout), nameof(RimWorld.LearningReadout.LearningReadoutOnGUI))]
    public static class Patch_NoLearningHelperInCampaign
    {
        public static bool Prefix() => !WorldComponent_Campaign.Active;
    }
}

namespace AgeOfMigrations
{
    /// <summary>In the campaign the developer toolbar would sit on top of the treasury bar: it is hidden there
    /// (the Admin mode has its own button).</summary>
    [HarmonyLib.HarmonyPatch(typeof(Verse.DebugWindowsOpener), nameof(Verse.DebugWindowsOpener.DevToolStarterOnGUI))]
    public static class Patch_NoDevToolbarInCampaign
    {
        public static bool Prefix() => !WorldComponent_Campaign.Active || Event.current.shift;
    }
}
