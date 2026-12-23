using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace AgeOfMigrations
{
    /// <summary>The realm at a glance: every army and settlement you hold, and a click takes you to it.</summary>
    public class Dialog_Realm : Window
    {
        private Vector2 armyScroll, townScroll;
        public Dialog_Realm() { doCloseX = true; closeOnClickedOutside = true; absorbInputAroundWindow = true; forcePause = true; }
        public override Vector2 InitialSize => new Vector2(1000f, 680f);

        public override void DoWindowContents(Rect inRect)
        {
            UIStyle.WindowBg(this, inRect, Margin);
            var c = WorldComponent_Campaign.Get;
            if (c == null) { Close(); return; }
            var armies = c.Armies.OrderByDescending(a => a.Strength).ToList();
            var towns = c.holdings.Where(h => h.settlement != null).OrderByDescending(h => h.level).ThenByDescending(h => h.population).ToList();

            Text.Font = GameFont.Medium; GUI.color = UIStyle.Lit;
            Widgets.Label(new Rect(0f, 0f, inRect.width, 36f), "The realm");
            Text.Font = GameFont.Small; GUI.color = UIStyle.Bone;
            Widgets.Label(new Rect(0f, 36f, inRect.width, 24f),
                $"{armies.Count} armies, {armies.Sum(a => a.Men):N0} men in the field  ·  {towns.Count} settlements, {towns.Sum(h => h.population):N0} people  ·  click a row to go there");
            GUI.color = Color.white;

            float top = 70f, colW = (inRect.width - 16f) / 2f, h = inRect.height - top;
            Column(new Rect(0f, top, colW, h), "Armies", armies.Count, ref armyScroll, (i, r) => ArmyRow(armies[i], r));
            Column(new Rect(colW + 16f, top, colW, h), "Settlements", towns.Count, ref townScroll, (i, r) => TownRow(towns[i], r));
        }

        private const float RowH = 54f;

        private void Column(Rect r, string title, int n, ref Vector2 scroll, System.Action<int, Rect> row)
        {
            UIStyle.Panel(r);
            Text.Font = GameFont.Small; GUI.color = UIStyle.Accent;
            Widgets.Label(new Rect(r.x + 12f, r.y + 8f, r.width - 24f, 24f), title.ToUpper());
            GUI.color = Color.white;
            var outer = new Rect(r.x + 8f, r.y + 36f, r.width - 16f, r.height - 44f);
            var view = new Rect(0f, 0f, outer.width - 16f, Mathf.Max(outer.height, n * (RowH + 4f)));
            Widgets.BeginScrollView(outer, ref scroll, view);
            if (n == 0) { GUI.color = UIStyle.Bone; Widgets.Label(new Rect(4f, 4f, view.width, 24f), "None."); GUI.color = Color.white; }
            for (int i = 0; i < n; i++) row(i, new Rect(0f, i * (RowH + 4f), view.width, RowH));
            Widgets.EndScrollView();
        }

        private void ArmyRow(WorldObject_Army a, Rect r)
        {
            UIStyle.Slot(r);
            string doing = a.siegeOf != null ? $"besieging {a.siegeOf.Name} ({a.siegeTurns} turns)"
                : a.stance == ArmyStance.Encamped ? "encamped"
                : a.path.Count > 0 ? "on the march"
                : "standing";
            Text.Font = GameFont.Small; GUI.color = UIStyle.Lit;
            Widgets.Label(new Rect(r.x + 10f, r.y + 4f, r.width - 20f, 24f), a.LabelCap.Truncate(r.width - 140f));
            Text.Anchor = TextAnchor.UpperRight; GUI.color = UIStyle.Accent;
            Widgets.Label(new Rect(r.x, r.y + 4f, r.width - 10f, 24f), $"strength {a.Strength:0}");
            Text.Anchor = TextAnchor.UpperLeft;
            Text.Font = GameFont.Tiny; GUI.color = UIStyle.Bone;
            Widgets.Label(new Rect(r.x + 10f, r.y + 28f, r.width - 20f, 22f),
                ($"{a.General.name}  ·  {a.units.Count} battalions, {a.Men:N0} men  ·  {doing}  ·  moves {a.MovesLeft}").Truncate(r.width - 20f));
            Text.Font = GameFont.Small; GUI.color = Color.white;
            Go(r, a);
        }

        private void TownRow(Holding h, Rect r)
        {
            UIStyle.Slot(r);
            var c = WorldComponent_Campaign.Get;
            Text.Font = GameFont.Small; GUI.color = UIStyle.Lit;
            Widgets.Label(new Rect(r.x + 10f, r.y + 4f, r.width - 20f, 24f), h.settlement.Name + "  ·  " + CampaignUI.LevelName(h.level, c.Culture));
            Text.Anchor = TextAnchor.UpperRight; GUI.color = UIStyle.Accent;
            Widgets.Label(new Rect(r.x, r.y + 4f, r.width - 10f, 24f), $"{h.Gold:+0;-0} gold");
            Text.Anchor = TextAnchor.UpperLeft;
            string build = h.building != null ? $"building {h.building.label} ({h.turnsLeft} turns)" : "nothing being built";
            string rec = h.recruiting.Count > 0 ? $"  ·  training {h.recruiting.Count}" : "";
            Text.Font = GameFont.Tiny; GUI.color = h.building == null ? UIStyle.Ember : UIStyle.Bone;
            Widgets.Label(new Rect(r.x + 10f, r.y + 28f, r.width - 20f, 22f),
                ($"{h.population:N0} people  ·  garrison {h.garrison.Count}  ·  {build}{rec}").Truncate(r.width - 20f));
            Text.Font = GameFont.Small; GUI.color = Color.white;
            Go(r, h.settlement);
        }

        private void Go(Rect r, WorldObject o)
        {
            if (Mouse.IsOver(r)) Widgets.DrawHighlight(r);
            if (Widgets.ButtonInvisible(r))
            {
                Close();
                CameraJumper.TryJumpAndSelect(new GlobalTargetInfo(o));
            }
        }
    }
}
