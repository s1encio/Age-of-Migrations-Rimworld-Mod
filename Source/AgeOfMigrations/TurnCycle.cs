using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace AgeOfMigrations
{
    /// <summary>
    /// The end of a turn as in Total War: when you end yours, every other people takes its turn, one after another. Its
    /// armies march where it sends them; those you can see from your lands or your armies are shown, the camera following
    /// them; those far away march unseen. When all have moved, the season ends and the camera comes back to you.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class TurnCycle
    {
        public static bool Running;
        public static Faction current;
        private static List<Faction> order = new List<Faction>();
        private static List<string> report;
        private static int idx;
        private static float phaseStart, lastProgress, pauseUntil;
        private static int lastSteps;
        private const float SeeRange = 80f, PhaseTimeout = 9f;
        public static bool skipAll;
        public static bool debugFast;        // the debug menu: the AI's marches are not shown

        public static void Start(WorldComponent_Campaign c, List<Faction> peoples, List<string> rep)
        {
            order = peoples ?? new List<Faction>();
            report = rep ?? new List<string>();
            idx = -1;
            skipAll = false;
            Running = true;
            Find.WorldSelector.ClearSelection();
            Next(c);
        }

        private static void Next(WorldComponent_Campaign c)
        {
            idx++;
            while (idx < order.Count && (order[idx] == null || order[idx].defeated || !CampaignAI.SettlementsOf(order[idx]).Any() && !CampaignAI.AllArmies.Any(a => a.Faction == order[idx])))
                idx++;
            if (idx >= order.Count) { Finish(c); return; }
            current = order[idx];
            try { CampaignAI.FactionMoves(c, current); } catch (Exception e) { Log.ErrorOnce("[Age of Migrations] AI turn: " + e, 77611); }
            phaseStart = lastProgress = Time.realtimeSinceStartup;
            lastSteps = -1;
            pauseUntil = 0f;
        }

        private static void Finish(WorldComponent_Campaign c)
        {
            Running = false;
            current = null;
            try { c.FinishTurn(report); } catch (Exception e) { Log.Error("[Age of Migrations] end of the season: " + e); }
            // back to you: your capital, or your first army
            var home = c.holdings.Select(h => h.settlement).FirstOrDefault(s => s != null && GameComponent_RomanCapitals.IsCapital(s, out _))
                       ?? c.holdings.Select(h => h.settlement).FirstOrDefault(s => s != null);
            WorldObject focus = home ?? (WorldObject)c.Armies.FirstOrDefault();
            if (focus != null) CameraJumper.TryJump(focus);
        }

        /// <summary>Whether you can see this army: near one of your towns or your armies.</summary>
        private static bool Seen(WorldComponent_Campaign c, WorldObject_Army a)
        {
            if (debugFast) return false;
            if (c.spectator) return true;          // the spectator sees everything
            var grid = Find.WorldGrid;
            foreach (var h in c.holdings) if (h.settlement != null && grid.ApproxDistanceInTiles(a.AtTile, h.settlement.Tile) < SeeRange) return true;
            foreach (var m in c.Armies) if (grid.ApproxDistanceInTiles(a.AtTile, m.AtTile) < SeeRange) return true;
            return false;
        }

        public static void Update(WorldComponent_Campaign c)
        {
            if (!Running) return;
            if (CampaignBattle.Busy) return;                         // a battle to decide or fight first
            if (Time.realtimeSinceStartup < pauseUntil) return;
            if (current == null) { Next(c); return; }
            var armies = CampaignAI.AllArmies.Where(a => a.Faction == current && a.HasSteps).ToList();
            // the unseen march at once
            var unseen = armies.Where(a => skipAll || !Seen(c, a)).ToList();
            if (unseen.Count > 0)
            {
                WorldObject_Army.InstantMarch = true;
                try
                {
                    for (int k = 0; k < 400 && unseen.Any(a => a.HasSteps) && !CampaignBattle.Busy; k++)
                        foreach (var a in unseen) if (a.HasSteps && !Seen(c, a)) a.UpdateMarch(c);
                }
                finally { WorldObject_Army.InstantMarch = false; }
                if (CampaignBattle.Busy) return;
            }
            // the seen march before your eyes, the camera following the first of them
            var seen = skipAll ? new List<WorldObject_Army>() : armies.Where(a => a.HasSteps && Seen(c, a)).ToList();
            // the others march at twice the pace of your own armies, so the turn does not drag
            foreach (var a in seen) { a.UpdateMarch(c); if (a.HasSteps) a.UpdateMarch(c); }
            var lead = seen.FirstOrDefault(a => !a.Destroyed);
            if (lead != null) Find.WorldCameraDriver.JumpTo(lead.DrawPos);
            int steps = seen.Sum(a => a.path.Count) + seen.Count(a => a.Moving);
            if (steps != lastSteps) { lastSteps = steps; lastProgress = Time.realtimeSinceStartup; }
            bool stuck = Time.realtimeSinceStartup - lastProgress > 2.5f;
            bool done = !CampaignAI.AllArmies.Any(a => a.Faction == current && a.HasSteps);
            if (done || stuck || Time.realtimeSinceStartup - phaseStart > PhaseTimeout)
            {
                if (seen.Count > 0 && done) { pauseUntil = Time.realtimeSinceStartup + 0.35f; current = null; return; }
                current = null;
            }
        }

        /// <summary>The banner at the top while the others move.</summary>
        public static void OnGUI()
        {
            if (!Running) return;
            var f = current;
            var r = new Rect((UI.screenWidth - 460f) / 2f, 92f, 460f, 52f);
            Widgets.DrawBoxSolid(r, new Color(0.08f, 0.07f, 0.06f, 0.88f));
            GUI.color = new Color(0.82f, 0.64f, 0.32f); Widgets.DrawBox(r, 2); GUI.color = Color.white;
            if (f != null)
            {
                GUI.color = f.Color; GUI.DrawTexture(new Rect(r.x + 10f, r.y + 8f, 36f, 36f), f.def.FactionIcon, ScaleMode.ScaleToFit); GUI.color = Color.white;
            }
            Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(r.x + 56f, r.y, r.width - 66f, r.height), f != null ? $"The {f.Name} take their turn" : "The season turns...");
            Text.Anchor = TextAnchor.UpperRight; Text.Font = GameFont.Tiny; GUI.color = new Color(0.8f, 0.75f, 0.65f);
            Widgets.Label(new Rect(r.x, r.yMax - 16f, r.width - 8f, 16f), $"{Mathf.Min(idx + 1, order.Count)} / {order.Count}");
            Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small; GUI.color = Color.white;
            var sk = new Rect(r.xMax + 8f, r.y + 10f, 110f, 32f);
            if (!skipAll && (Widgets.ButtonText(sk, "Skip (Space)") || (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Space)))
            {
                skipAll = true;
                if (Event.current.type == EventType.KeyDown) Event.current.Use();
            }
            TooltipHandler.TipRegion(sk, "Let the others finish their moves at once.");
        }
    }
}
