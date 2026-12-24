using System;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace AgeOfMigrations
{
    /// <summary>What is left of a razed city: a mark on the map, nothing more.</summary>
    public class WorldObject_Ruins : WorldObject
    {
        public string name;
        public override string Label => name.NullOrEmpty() ? "ruins" : "Ruins of " + name;
        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref name, "name");
        }
    }

    /// <summary>A town has fallen to you: what is to be done with it, as in Total War.</summary>
    public class Dialog_Conquest : Window
    {
        private readonly WorldComponent_Campaign c;
        private readonly WorldObject_Army army;
        private readonly Settlement s;
        private readonly Faction old;
        private readonly int basePlunder, level, buildings;
        private readonly string how;

        public Dialog_Conquest(WorldComponent_Campaign c, WorldObject_Army army, Settlement s, Faction old, int plunder, string how)
        {
            this.c = c; this.army = army; this.s = s; this.old = old; basePlunder = plunder; this.how = how;
            var t = AITowns.Of(c, s, false);
            level = t?.level ?? 3;
            buildings = t?.Built.Count() ?? 0;
            forcePause = true; absorbInputAroundWindow = true; doCloseX = false; closeOnCancel = false; closeOnAccept = false; closeOnClickedOutside = false;
        }
        public override Vector2 InitialSize => new Vector2(1080f, 480f);

        private int OccupyGold => Mathf.Max(basePlunder, 60 * level);        // even a quiet surrender yields a town chest
        private int LootGold => basePlunder * 2 + 150 * level;
        private int SackGold => basePlunder * 2 + 220 * level;
        private int RazeGold => basePlunder + 80 * level + buildings * 40;
        private const int OccupyUnrest = 3, LootUnrest = 6;
        private const float Wreck = 0.6f;
        private static string Wrecked => $"Buildings wrecked: {Mathf.RoundToInt((1f - Wreck) * 100)}% of their yield, repaired over {Mathf.CeilToInt(Wreck / 0.1f)} turns";

        public override void DoWindowContents(Rect inRect)
        {
            UIStyle.WindowBg(this, inRect, Margin);
            if (s == null || s.Destroyed) { Close(); return; }
            Text.Font = GameFont.Medium; GUI.color = UIStyle.Lit; Text.Anchor = TextAnchor.UpperCenter;
            Widgets.Label(new Rect(0f, 0f, inRect.width, 36f), $"{s.Name} has fallen");
            Text.Font = GameFont.Small; GUI.color = UIStyle.Bone;
            Widgets.Label(new Rect(0f, 38f, inRect.width, 44f),
                $"{army.Label} has {how} {s.Name}, a {CampaignUI.LevelName(level, c.Culture).ToLower()} of the {old?.Name ?? "enemy"} with {buildings} buildings. What is to be done with it?");
            Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;

            float top = 92f, gap = 12f, w = (inRect.width - gap * 3f) / 4f, ht = inRect.height - top;
            Option(new Rect(0f, top, w, ht), "OCCUPY", "Take the town as it stands.",
                new[] { "The town becomes yours", $"+{OccupyGold} gold", $"Public order -{OccupyUnrest}, fading by 1 a turn" }, () => Occupy(false));
            Option(new Rect((w + gap), top, w, ht), "OCCUPY & LOOT", "Take the town, and let the soldiers strip it first.",
                new[] { "The town becomes yours", $"+{LootGold} gold", $"Public order -{LootUnrest}, fading by 1 a turn", Wrecked }, () => Occupy(true));
            Option(new Rect((w + gap) * 2f, top, w, ht), "SACK", "Strip the town of everything that can be carried, and leave it to its masters.",
                new[] { $"The town stays with the {old?.Name ?? "enemy"}", $"+{SackGold} gold", Wrecked }, Sack);
            Option(new Rect((w + gap) * 3f, top, w, ht), "RAZE", "Pull the town down to the ground. Only ruins remain.",
                new[] { "The town is gone for ever", $"+{RazeGold} gold, from what can be carried off", "Its place on the map becomes ruins" }, Raze);
        }

        private void Option(Rect r, string title, string desc, string[] lines, Action act)
        {
            UIStyle.Panel(r);
            var inner = r.ContractedBy(12f);
            Text.Font = GameFont.Medium; GUI.color = UIStyle.Accent; Text.Anchor = TextAnchor.UpperCenter;
            Widgets.Label(new Rect(inner.x, inner.y, inner.width, 32f), title);
            Text.Font = GameFont.Small; GUI.color = UIStyle.Bone; Text.Anchor = TextAnchor.UpperLeft;
            float y = inner.y + 38f;
            float dh = Text.CalcHeight(desc, inner.width);
            Widgets.Label(new Rect(inner.x, y, inner.width, dh), desc); y += dh + 10f;
            UIStyle.Line(inner.x, y, inner.width); y += 8f;
            foreach (var l in lines)
            {
                bool good = l.StartsWith("+") || l.Contains("becomes yours");
                bool bad = l.Contains("order -") || l.Contains("wrecked") || l.Contains("gone") || l.Contains("ruins") || l.Contains("stays with");
                GUI.color = good ? new Color(0.75f, 0.9f, 0.55f) : bad ? new Color(0.95f, 0.6f, 0.5f) : UIStyle.Bone;
                float lh = Text.CalcHeight("·  " + l, inner.width);
                Widgets.Label(new Rect(inner.x, y, inner.width, lh), "·  " + l); y += lh + 4f;
            }
            GUI.color = Color.white;
            if (UIStyle.Button(new Rect(inner.x, inner.yMax - 38f, inner.width, 38f), title.ToLower().CapitalizeFirst()))
            {
                Close();
                act();
            }
        }

        private void Gold(int g, string what) { c.treasury += g; c.Book(g, $"{what} of {s.Name}"); }

        private void Occupy(bool loot)
        {
            int gold = loot ? LootGold : OccupyGold;
            s.SetFaction(army.Faction);
            army.Tile = s.Tile; army.at = s.Tile.tileId;
            Territory.Invalidate();
            c.SyncHoldings();
            Gold(gold, loot ? "Loot" : "Plunder");
            var h = c.HoldingOf(s);
            if (h != null)
            {
                h.unrest += loot ? LootUnrest : OccupyUnrest;
                if (loot) h.damage = Mathf.Max(h.damage, Wreck);
            }
            Find.LetterStack.ReceiveLetter((loot ? "Looted: " : "Victory at ") + s.Name,
                $"{army.Label} has {how} {s.Name} and occupies it. {(loot ? "The town has been looted" : "Plunder")}: {gold} gold. " +
                (loot ? $"Its buildings are wrecked, and the people hate you (order -{LootUnrest})." : $"The people are restless (order -{OccupyUnrest})."), LetterDefOf.PositiveEvent, s);
        }

        private void Sack()
        {
            Gold(SackGold, "Sack");
            var t = AITowns.Of(c, s);
            if (t != null) t.damage = Mathf.Max(t.damage, Wreck);
            army.foughtTurn = c.turn;
            Find.LetterStack.ReceiveLetter("Sack of " + s.Name, $"{army.Label} has sacked {s.Name} and carried off {SackGold} gold. The town is left wrecked in the hands of the {old?.Name ?? "enemy"}.", LetterDefOf.PositiveEvent, s);
        }

        private void Raze()
        {
            Gold(RazeGold, "Ruin");
            string name = s.Name;
            var tile = s.Tile;
            s.Destroy();
            var ruin = (WorldObject_Ruins)WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("LR_Ruins"));
            ruin.name = name;
            ruin.Tile = tile;
            Find.WorldObjects.Add(ruin);
            Territory.Invalidate();            // the army stays where it stood, so the ruins can be seen
            c.SyncHoldings();
            Find.LetterStack.ReceiveLetter(name + " razed", $"{army.Label} has pulled {name} down to the ground and carried off {RazeGold} gold. Only ruins are left where it stood.", LetterDefOf.NeutralEvent, ruin);
        }
    }
}
