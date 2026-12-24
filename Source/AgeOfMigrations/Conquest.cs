using System;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace AgeOfMigrations
{
    /// <summary>A town of yours has fallen to you: what is to be done with it, as in Total War.</summary>
    public class Dialog_Conquest : Window
    {
        private readonly WorldComponent_Campaign c;
        private readonly WorldObject_Army army;
        private readonly Settlement s;
        private readonly Holding h;
        private readonly Faction old;
        private readonly int basePlunder;
        private readonly string how;

        public Dialog_Conquest(WorldComponent_Campaign c, WorldObject_Army army, Settlement s, Holding h, Faction old, int plunder, string how)
        {
            this.c = c; this.army = army; this.s = s; this.h = h; this.old = old; basePlunder = plunder; this.how = how;
            forcePause = true; absorbInputAroundWindow = true; doCloseX = false; closeOnCancel = false; closeOnAccept = false; closeOnClickedOutside = false;
        }
        public override Vector2 InitialSize => new Vector2(860f, 470f);

        // what each choice brings
        private int OccupyGold => basePlunder;
        private int SackGold => basePlunder * 2 + 120 * h.level + h.population / 40;
        private int RazeGold => basePlunder + 60 * h.level + h.Built.Count() * 40;
        private const int OccupyUnrest = 3, SackUnrest = 6, RazeUnrest = 2;
        private const float SackDamage = 0.6f;

        public override void DoWindowContents(Rect inRect)
        {
            UIStyle.WindowBg(this, inRect, Margin);
            Text.Font = GameFont.Medium; GUI.color = UIStyle.Lit; Text.Anchor = TextAnchor.UpperCenter;
            Widgets.Label(new Rect(0f, 0f, inRect.width, 36f), $"{s.Name} has fallen");
            Text.Font = GameFont.Small; GUI.color = UIStyle.Bone;
            Widgets.Label(new Rect(0f, 38f, inRect.width, 44f),
                $"{army.Label} has {how} the {CampaignUI.LevelName(h.level, c.Culture).ToLower()} of {s.Name}, taken from the {old?.Name ?? "enemy"}. " +
                $"{h.population:N0} people, {h.Built.Count()} buildings. What is to be done with it?");
            Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;

            float top = 96f, gap = 14f, w = (inRect.width - gap * 2f) / 3f, ht = inRect.height - top;
            Option(new Rect(0f, top, w, ht), "OCCUPY", "Take the town as it stands. Its people resent you for a while.",
                new[] { $"+{OccupyGold} gold", $"Public order -{OccupyUnrest}, fading by 1 a turn", "The buildings and the people are kept" }, Occupy);
            Option(new Rect(w + gap, top, w, ht), "SACK", "Let the soldiers loose on the town, then hold what is left of it.",
                new[] { $"+{SackGold} gold", $"Public order -{SackUnrest}, fading by 1 a turn", $"Buildings wrecked: {Mathf.RoundToInt((1f - SackDamage) * 100)}% of their yield, repaired over {Mathf.CeilToInt(SackDamage / 0.1f)} turns", "A sixth of the people killed or carried off" }, Sack);
            Option(new Rect((w + gap) * 2f, top, w, ht), "RAZE", "Pull it down. What is left is a village, and yours.",
                new[] { $"+{RazeGold} gold, from what can be carried off", "Every building destroyed", $"The town falls to a {CampaignUI.LevelName(1, c.Culture).ToLower()}, with a few hundred people", $"Public order -{RazeUnrest}, fading by 1 a turn" }, Raze);
        }

        private void Option(Rect r, string title, string desc, string[] lines, Action act)
        {
            UIStyle.Panel(r);
            var inner = r.ContractedBy(14f);
            Text.Font = GameFont.Medium; GUI.color = UIStyle.Accent; Text.Anchor = TextAnchor.UpperCenter;
            Widgets.Label(new Rect(inner.x, inner.y, inner.width, 32f), title);
            Text.Font = GameFont.Small; GUI.color = UIStyle.Bone; Text.Anchor = TextAnchor.UpperLeft;
            float y = inner.y + 38f;
            float dh = Text.CalcHeight(desc, inner.width);
            Widgets.Label(new Rect(inner.x, y, inner.width, dh), desc); y += dh + 10f;
            UIStyle.Line(inner.x, y, inner.width); y += 8f;
            foreach (var l in lines)
            {
                GUI.color = l.StartsWith("+") ? new Color(0.75f, 0.9f, 0.55f) : l.Contains("-") || l.Contains("destroyed") || l.Contains("wrecked") || l.Contains("falls") || l.Contains("killed") ? new Color(0.95f, 0.6f, 0.5f) : UIStyle.Bone;
                float lh = Text.CalcHeight("·  " + l, inner.width);
                Widgets.Label(new Rect(inner.x, y, inner.width, lh), "·  " + l); y += lh + 4f;
            }
            GUI.color = Color.white;
            if (UIStyle.Button(new Rect(inner.x, inner.yMax - 38f, inner.width, 38f), title.ToLower().CapitalizeFirst()))
            {
                act();
                Close();
            }
        }

        private void Gold(int g, string what)
        {
            c.treasury += g; c.Book(g, $"{what} of {s.Name}");
        }

        private void Occupy()
        {
            Gold(OccupyGold, "Plunder");
            h.unrest += OccupyUnrest;
            Find.LetterStack.ReceiveLetter("Victory at " + s.Name, $"{army.Label} has {how} {s.Name} and occupies it. Plunder: {OccupyGold} gold. The people are restless (order -{OccupyUnrest}).", LetterDefOf.PositiveEvent, s);
        }

        private void Sack()
        {
            Gold(SackGold, "Sack");
            h.unrest += SackUnrest;
            h.damage = Mathf.Max(h.damage, SackDamage);
            h.population = Mathf.Max(100, h.population - h.population / 6);
            Find.LetterStack.ReceiveLetter("Sack of " + s.Name, $"{s.Name} has been sacked: {SackGold} gold carried off, its buildings wrecked, a sixth of its people gone. What is left is yours, and it hates you (order -{SackUnrest}).", LetterDefOf.PositiveEvent, s);
        }

        private void Raze()
        {
            Gold(RazeGold, "Ruin");
            for (int i = 0; i < h.slots.Count; i++) h.slots[i] = null;
            h.building = null; h.buildSlot = -1; h.turnsLeft = 0; h.upgradeTurns = 0;
            h.recruiting.Clear();
            h.damage = 0f;
            h.level = 1;
            h.population = Mathf.Min(h.population, 300 + Rand.Range(0, 150));
            h.slots = h.slots.Take(h.SlotCount).ToList(); h.EnsureSlots();
            h.unrest += RazeUnrest;
            Territory.Invalidate();
            Find.LetterStack.ReceiveLetter(s.Name + " razed", $"{s.Name} has been pulled down: {RazeGold} gold carried off, every building destroyed. A {CampaignUI.LevelName(1, c.Culture).ToLower()} of a few hundred people is all that is left, and it is yours.", LetterDefOf.NeutralEvent, s);
        }
    }
}
