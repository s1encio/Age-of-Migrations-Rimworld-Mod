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
    /// The province screen, as in Total War: Attila. The province's name across the top; every settlement of the province
    /// side by side, each with its own grid of buildings (the settlement itself first); building choices rise in a column
    /// above the slot that was clicked; the building under the mouse is described in a panel at the bottom left.
    /// Edicts can be proclaimed in a province whose every settlement you hold.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class ProvinceUI
    {
        private static readonly Texture2D PanelTex = ContentFinder<Texture2D>.Get("UI/LR_ProvPanel", false);
        private static readonly Texture2D SlotTex = ContentFinder<Texture2D>.Get("UI/LR_ProvSlot", false);
        private static readonly Texture2D BarTex = SolidColorMaterials.NewSolidColorTexture(new Color(0.45f, 0.7f, 0.35f));
        private static readonly Color Bronze = UIStyle.Accent, Parch = new Color(0.93f, 0.86f, 0.7f);
        private static readonly Color Banner = new Color(0.42f, 0.12f, 0.1f), BannerOff = new Color(0.22f, 0.2f, 0.18f);

        // the open building menu, and what the mouse is over (for the info panel)
        private static Holding popupHolding; private static int popupSlot = -1;
        private static Rect popupRect, popupCell;
        private static ProvinceBuildingDef hoverDef; private static Holding hoverHolding; private static bool hoverCore;

        public static void Draw(WorldComponent_Campaign c, Holding sel)
        {
            hoverDef = null; hoverHolding = null; hoverCore = false;
            string culture = c.Culture;
            string prov = Provinces.Of(sel.settlement);
            var members = prov != null ? Provinces.Members(prov) : new List<Settlement>();
            if (!members.Contains(sel.settlement)) members.Insert(0, sel.settlement);
            members = members.OrderBy(s => s == sel.settlement ? 0 : s.Faction == c.ruled ? 1 : 2).ThenBy(s => s.ID).Take(4).ToList();
            bool whole = prov != null && Provinces.HeldWhole(sel.settlement, c.ruled);

            // close the building menu when clicking elsewhere
            var ev = Event.current;
            if (popupHolding != null && ev.type == EventType.MouseDown && !popupRect.Contains(ev.mousePosition) && !popupCell.Contains(ev.mousePosition))
                popupHolding = null;
            if (popupHolding != null && popupHolding != sel && !members.Any(m => c.HoldingOf(m) == popupHolding)) popupHolding = null;

            const float colW = 296f, H = 292f;
            float W = Mathf.Max(560f, members.Count * colW + 32f);
            var r = new Rect((UI.screenWidth - W) / 2f, UI.screenHeight - 96f - H, W, H);
            if (PanelTex != null) GUI.DrawTexture(r, PanelTex);
            else { Widgets.DrawBoxSolid(r, new Color(0.1f, 0.09f, 0.08f, 0.94f)); GUI.color = Bronze; Widgets.DrawBox(r, 2); GUI.color = Color.white; }

            // the province's name, on a plaque across the top edge
            var plaque = new Rect(r.center.x - 170f, r.y - 18f, 340f, 40f);
            if (CampaignTex.Plaque != null) GUI.DrawTexture(plaque, CampaignTex.Plaque);
            else Widgets.DrawBoxSolid(plaque, new Color(0.18f, 0.15f, 0.12f));
            Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = Parch;
            Widgets.Label(plaque, (prov ?? sel.settlement.Name).ToUpper());
            GUI.color = Color.white; Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft;
            if (prov != null)
            {
                int held = members.Count(m => m.Faction == c.ruled);
                TooltipHandler.TipRegion(plaque, $"The province of {prov}: you hold {held} of its {members.Count} settlement{(members.Count == 1 ? "" : "s")}." +
                    (whole ? "\nThe whole province is yours: you may proclaim an edict here." : "\nHold every settlement of the province to proclaim edicts."));
            }

            for (int i = 0; i < members.Count; i++)
            {
                var col = new Rect(r.x + 16f + i * colW, r.y + 26f, colW - 8f, H - 70f);
                var m = members[i];
                var h = m.Faction == c.ruled ? c.HoldingOf(m) : null;
                if (h == null && m.Faction == c.ruled) { c.SyncHoldings(); h = c.HoldingOf(m); }
                if (h != null) Column(c, h, col, h == sel, culture);
                else Foreign(c, m, col);
                if (i > 0) Widgets.DrawBoxSolid(new Rect(col.x - 5f, col.y + 6f, 2f, col.height - 12f), new Color(Bronze.r, Bronze.g, Bronze.b, 0.4f));
            }

            // the selected settlement's actions along the bottom
            float bx = r.x + 16f, by = r.yMax - 40f;
            bool Btn(string label, string tip, float w = 140f)
            {
                var br = new Rect(bx, by, w, 30f); bx += w + 8f;
                TooltipHandler.TipRegion(br, tip);
                return UIStyle.Button(br, label);
            }
            int g = sel.garrison.Count;
            if (Btn(g > 0 ? $"Troops ({g})" : "Troops", "Recruit battalions here and raise them into armies.")) Find.WindowStack.Add(new Dialog_Military(sel));
            if (Btn("Visit the town", "Walk the streets of " + sel.settlement.Name + ".")) CampaignUI.VisitTown(sel.settlement);
            if (c.CanMigrate && c.holdings.Count > 1 && Btn("Migrate", "Pack up the settlement and move on as a horde."))
                Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                    $"Pack up {sel.settlement.Name} and move? The settlement leaves the map and its people travel as a horde, " +
                    "carrying their buildings with them, until you settle again.", () => c.Migrate(sel)));
            // edicts, on the right
            var er = new Rect(r.xMax - 16f - 220f, by, 220f, 30f);
            var current = prov != null && c.edicts.TryGetValue(prov, out int ei) && ei >= 0 && ei < Provinces.Edicts.Length ? Provinces.Edicts[ei] : null;
            if (whole)
            {
                if (UIStyle.Button(er, current != null ? "Edict: " + current.name : "Proclaim an edict")) EdictMenu(c, prov);
                TooltipHandler.TipRegion(er, current != null ? $"{current.name}: {current.desc}\n{current.Effects()}\n\nClick to change." : "You hold the whole province: proclaim an edict over it.");
            }
            else
            {
                GUI.color = new Color(1f, 1f, 1f, 0.45f);
                UIStyle.Button(er, "Edicts (whole province)", true, false, false);
                GUI.color = Color.white;
                TooltipHandler.TipRegion(er, "Edicts can be proclaimed only in a province whose every settlement you hold.");
            }

            DrawPopup(c, culture);
            InfoPanel(c, sel, culture, prov, current, whole);
            GameComponent_TopBar.BlockClicks(r);
            GameComponent_TopBar.BlockClicks(plaque);
            if (popupHolding != null) GameComponent_TopBar.BlockClicks(popupRect);
        }

        private static void EdictMenu(WorldComponent_Campaign c, string prov)
        {
            var opts = new List<FloatMenuOption>();
            for (int i = 0; i < Provinces.Edicts.Length; i++)
            {
                int k = i; var e = Provinces.Edicts[i];
                opts.Add(new FloatMenuOption($"{e.name}: {e.Effects()}", () => { c.edicts[prov] = k; SoundDefOf.Tick_High.PlayOneShotOnCamera(); }));
            }
            if (c.edicts.ContainsKey(prov)) opts.Add(new FloatMenuOption("Revoke the edict", () => c.edicts.Remove(prov)));
            Find.WindowStack.Add(new FloatMenu(opts, "Edicts of " + prov));
        }

        // ------------------------------------------------------------------ one of your settlements
        private static void Column(WorldComponent_Campaign c, Holding h, Rect col, bool selected, string culture)
        {
            h.EnsureSlots();
            // the name banner
            var nb = new Rect(col.x, col.y, col.width, 28f);
            Widgets.DrawBoxSolid(nb, selected ? Banner : new Color(Banner.r * 0.7f, Banner.g * 0.7f, Banner.b * 0.7f));
            GUI.color = Bronze; Widgets.DrawBox(nb, 1); GUI.color = Color.white;
            Text.Anchor = TextAnchor.MiddleCenter; GUI.color = selected ? new Color(1f, 0.88f, 0.6f) : Parch;
            Widgets.Label(nb, h.settlement.Name);
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
            if (!selected && Widgets.ButtonInvisible(nb)) { Find.WorldSelector.ClearSelection(); Find.WorldSelector.Select(h.settlement); }
            TooltipHandler.TipRegion(nb, selected ? h.settlement.Name : "Click to select " + h.settlement.Name + ".");

            // its numbers
            float rate = h.GrowthRate(c);
            var stats = new (Texture2D icon, string val, Color col, string tip)[]
            {
                (Icons.Population, Short(h.population), Color.white, $"Population {h.population:N0}"),
                (Icons.Growth, $"{rate:+0.0;-0.0}%", rate >= 0 ? new Color(0.6f, 0.9f, 0.5f) : new Color(0.95f, 0.45f, 0.35f), "Growth a season"),
                (Icons.Gold, h.Gold.ToString("+#;-#;0"), h.Gold >= 0 ? new Color(0.95f, 0.85f, 0.5f) : new Color(0.95f, 0.45f, 0.35f), "Gold a season"),
                (Icons.Food, h.Food.ToString("+#;-#;0"), h.Food >= 0 ? Color.white : new Color(0.95f, 0.45f, 0.35f), "Food a season"),
                (Icons.Order, h.Order.ToString("+#;-#;0"), h.Order >= 0 ? Color.white : new Color(0.95f, 0.45f, 0.35f), "Public order"),
            };
            float sw = col.width / stats.Length;
            for (int i = 0; i < stats.Length; i++)
            {
                var sr = new Rect(col.x + i * sw, col.y + 32f, sw, 22f);
                GUI.DrawTexture(new Rect(sr.x + 2f, sr.y + 1f, 20f, 20f), stats[i].icon);
                Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleLeft; GUI.color = stats[i].col;
                Widgets.Label(new Rect(sr.x + 24f, sr.y, sw - 24f, sr.height), stats[i].val);
                GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
                TooltipHandler.TipRegion(sr, stats[i].tip);
            }
            // progress of the population toward the next size
            var pb = new Rect(col.x, col.y + 56f, col.width, 5f);
            int next = h.NextPopulation, prev = Holding.PopulationFor[h.level];
            Widgets.FillableBar(pb, h.level >= Holding.MaxLevel ? 1f : Mathf.Clamp01((h.population - prev) / (float)Mathf.Max(1, next - prev)), BarTex, BaseContent.BlackTex, false);

            // the grid: the settlement, then its buildings, four to a row
            float gap = 6f, cs = (col.width - 3 * gap) / 4f;
            for (int k = 0; k < 8; k++)
            {
                var cell = new Rect(col.x + (k % 4) * (cs + gap), col.y + 66f + (k / 4) * (cs + gap), cs, cs);
                if (SlotTex != null) GUI.DrawTexture(cell, SlotTex); else Widgets.DrawBoxSolid(cell, new Color(0f, 0f, 0f, 0.4f));
                if (k == 0) Core(c, h, cell, culture);
                else if (k == 7) Garrison(h, cell);
                else Slot(c, h, k - 1, cell, culture);
            }
        }

        private static void Core(WorldComponent_Campaign c, Holding h, Rect cell, string culture)
        {
            Widgets.DrawBoxSolid(cell.ContractedBy(3f), new Color(0.45f, 0.3f, 0.1f, 0.3f));
            GUI.DrawTexture(cell.ContractedBy(9f), Icons.Settlement(h.level), ScaleMode.ScaleToFit);
            Numeral(cell, h.level);
            if (h.Upgrading) Turns(cell, h.upgradeTurns);
            else if (h.CanGrowNow)
            {
                var ar = new Rect(cell.xMax - 20f, cell.y + 3f, 17f, 17f);
                Widgets.DrawBoxSolid(ar, new Color(0.3f, 0.6f, 0.25f));
                Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleCenter; Widgets.Label(ar, "▲"); Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
            }
            if (Mouse.IsOver(cell)) { Widgets.DrawHighlight(cell); hoverHolding = h; hoverCore = true; }
            if (Widgets.ButtonInvisible(cell))
            {
                if (h.Upgrading) c.CancelUpgrade(h);
                else if (h.CanGrowNow && c.treasury >= h.UpgradeCost) c.StartUpgrade(h);
                else Messages.Message(h.level >= Holding.MaxLevel ? "This settlement cannot grow larger." : !h.CanGrowNow ? $"{h.Name} needs {h.NextPopulation:N0} people first." : $"You need {h.UpgradeCost} gold.", MessageTypeDefOf.RejectInput, false);
            }
        }

        private static void Garrison(Holding h, Rect cell)
        {
            GUI.DrawTexture(cell.ContractedBy(12f), Icons.Manpower, ScaleMode.ScaleToFit);
            Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.LowerRight;
            Widgets.Label(new Rect(cell.x, cell.y, cell.width - 4f, cell.height - 2f), h.garrison.Count.ToString());
            Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
            TooltipHandler.TipRegion(cell, $"Garrison: {h.garrison.Count} battalion{(h.garrison.Count == 1 ? "" : "s")}" + (h.recruiting.Count > 0 ? $", {h.recruiting.Count} in training" : "") + ".\nClick to recruit.");
            if (Mouse.IsOver(cell)) Widgets.DrawHighlight(cell);
            if (Widgets.ButtonInvisible(cell)) Find.WindowStack.Add(new Dialog_Military(h));
        }

        private static void Slot(WorldComponent_Campaign c, Holding h, int slot, Rect cell, string culture)
        {
            bool open = slot < h.SlotCount;
            if (!open)
            {
                Widgets.DrawBoxSolid(cell.ContractedBy(3f), new Color(0f, 0f, 0f, 0.45f));
                GUI.color = new Color(1f, 1f, 1f, 0.3f);
                Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleCenter;
                Widgets.Label(cell, "Locked");
                Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small; GUI.color = Color.white;
                TooltipHandler.TipRegion(cell, $"Opens when the settlement becomes a {CampaignUI.LevelName(slot + 1, culture)} ({Holding.PopulationFor[slot + 1]:N0} people).");
                return;
            }
            var b = h.slots[slot];
            bool work = h.building != null && h.buildSlot == slot;
            var show = work ? h.building : b;
            if (show != null)
            {
                GUI.color = work ? new Color(1f, 1f, 1f, 0.5f) : Color.white;
                GUI.DrawTexture(cell.ContractedBy(8f), show.Icon, ScaleMode.ScaleToFit);
                GUI.color = Color.white;
                Numeral(cell, show.tier);
                if (work) Turns(cell, h.turnsLeft);
            }
            else
            {
                GUI.color = new Color(0.9f, 0.82f, 0.6f, Mouse.IsOver(cell) ? 0.95f : 0.45f);
                Text.Anchor = TextAnchor.MiddleCenter; Text.Font = GameFont.Medium;
                Widgets.Label(cell, "+");
                Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
            }
            if (popupHolding == h && popupSlot == slot) { GUI.color = new Color(1f, 0.85f, 0.4f); Widgets.DrawBox(cell, 2); GUI.color = Color.white; }
            if (Mouse.IsOver(cell)) { Widgets.DrawHighlight(cell); hoverDef = show; hoverHolding = h; }
            if (Widgets.ButtonInvisible(cell))
            {
                if (work) { c.CancelBuilding(h); return; }
                if (popupHolding == h && popupSlot == slot) popupHolding = null;
                else { popupHolding = h; popupSlot = slot; popupCell = cell; }
                SoundDefOf.Tick_High.PlayOneShotOnCamera();
            }
        }

        // the cells, for a horde's camp panel
        internal static void CoreCell(WorldComponent_Campaign c, Holding h, Rect cell, string culture) => Core(c, h, cell, culture);
        internal static void SlotCell(WorldComponent_Campaign c, Holding h, int slot, Rect cell, string culture) => Slot(c, h, slot, cell, culture);
        internal static void GarrisonCell(Holding h, Rect cell) => Garrison(h, cell);
        internal static void Popup(WorldComponent_Campaign c, string culture) => DrawPopup(c, culture);
        internal static void ClosePopupOnClickOutside(Holding h)
        {
            var ev = Event.current;
            if (popupHolding != null && ev.type == EventType.MouseDown && !popupRect.Contains(ev.mousePosition) && !popupCell.Contains(ev.mousePosition)) popupHolding = null;
            if (popupHolding != null && popupHolding != h) popupHolding = null;
        }

        private static void Numeral(Rect cell, int n)
        {
            string[] rn = { "", "I", "II", "III", "IV", "V", "VI" };
            var nr = new Rect(cell.x + 3f, cell.yMax - 18f, 26f, 15f);
            Widgets.DrawBoxSolid(nr, new Color(0f, 0f, 0f, 0.55f));
            Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = Parch;
            Widgets.Label(nr, rn[Mathf.Clamp(n, 0, 6)]);
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
        }

        private static void Turns(Rect cell, int turns)
        {
            var tr = new Rect(cell.x + 4f, cell.center.y - 10f, cell.width - 8f, 20f);
            Widgets.DrawBoxSolid(tr, new Color(0f, 0f, 0f, 0.65f));
            Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = new Color(1f, 0.9f, 0.6f);
            Widgets.Label(tr, $"⧗ {turns}");
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
        }

        // ------------------------------------------------------------------ the building menu, a column rising above the slot
        private static void DrawPopup(WorldComponent_Campaign c, string culture)
        {
            if (popupHolding == null) return;
            var h = popupHolding; int slot = popupSlot;
            if (slot < 0 || slot >= h.slots.Count) { popupHolding = null; return; }
            var current = h.slots[slot];
            var choices = current != null
                ? new[] { current.Next }.Where(d => d != null).ToList()
                : DefDatabase<ProvinceBuildingDef>.AllDefsListForReading.Where(d => d.tier == 1 && d.FitsIn(h) && !h.Built.Any(x => x.chain == d.chain)).ToList();
            int n = choices.Count + (current != null ? 1 : 0);
            if (n == 0) { popupHolding = null; return; }
            float cs = popupCell.width, gap = 4f;
            // stack upward; if it would leave the screen, use two columns
            int perCol = Mathf.Max(1, Mathf.FloorToInt((popupCell.y - 40f) / (cs + 22f + gap)));
            int cols = Mathf.CeilToInt(n / (float)perCol);
            popupRect = new Rect(popupCell.x - 4f, popupCell.y - Mathf.Min(n, perCol) * (cs + 22f + gap) - 6f, cols * (cs + gap) + 4f, Mathf.Min(n, perCol) * (cs + 22f + gap) + 4f);
            Widgets.DrawBoxSolid(popupRect, new Color(0.08f, 0.07f, 0.06f, 0.94f));
            GUI.color = Bronze; Widgets.DrawBox(popupRect, 1); GUI.color = Color.white;
            for (int i = 0; i < n; i++)
            {
                var r = new Rect(popupRect.x + 4f + (i / perCol) * (cs + gap), popupCell.y - (i % perCol + 1) * (cs + 22f + gap), cs, cs);
                var lr = new Rect(r.x - 2f, r.yMax, cs + 4f, 20f);
                if (SlotTex != null) GUI.DrawTexture(r, SlotTex); else Widgets.DrawBoxSolid(r, new Color(0.2f, 0.17f, 0.13f));
                if (i == choices.Count)
                {
                    // demolish
                    Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = new Color(0.95f, 0.45f, 0.35f);
                    Widgets.Label(r, "✕");
                    Text.Font = GameFont.Tiny; Widgets.Label(lr, "Demolish");
                    GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
                    TooltipHandler.TipRegion(r, $"Demolish the {current.LabelFor(culture)}.");
                    if (Mouse.IsOver(r)) Widgets.DrawHighlight(r);
                    if (Widgets.ButtonInvisible(r)) { h.slots[slot] = null; popupHolding = null; }
                    continue;
                }
                var d = choices[i];
                bool ok = c.CanBuild(h, slot, d, out string why);
                GUI.color = ok ? Color.white : new Color(1f, 1f, 1f, 0.4f);
                GUI.DrawTexture(r.ContractedBy(8f), d.Icon, ScaleMode.ScaleToFit);
                GUI.color = Color.white;
                Numeral(r, d.tier);
                Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = ok ? new Color(0.95f, 0.85f, 0.5f) : new Color(0.95f, 0.5f, 0.4f);
                Widgets.Label(lr, $"{d.cost}  ·  {d.turns}t");
                GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
                if (Mouse.IsOver(r)) { Widgets.DrawHighlight(r); hoverDef = d; hoverHolding = h; }
                // what it is and what it does, what it costs and how long it takes
                string eff = d.Effects();
                string tip = $"<b>{d.LabelFor(culture).CapitalizeFirst()}</b> (level {d.tier})\n{d.description}\n\n"
                           + (eff.Length > 0 ? $"Every turn: {eff}." : "")
                           + (d.gold > 0 ? " Building gold counts half again as income." : "")
                           + (d.chain == "Barracks" ? $"\nTrains the troops of level {d.tier} and below here." : "")
                           + (d.chain == "Walls" ? "\nWalls: the town can only be stormed with rams or a breach, and holds out longer under siege." : "")
                           + (d.chain == "Granary" ? "\nA besieged town with a granary holds out longer before it starves." : "")
                           + $"\n\nCost: {d.cost} gold, {d.turns} turns to build."
                           + (current != null ? $"\nReplaces the {current.LabelFor(culture)}." : "")
                           + "\n\n" + (ok ? "Click to build." : "<color=#e07a5f>" + why + "</color>");
                TooltipHandler.TipRegion(r, tip);
                if (ok && Widgets.ButtonInvisible(r)) { c.StartBuilding(h, slot, d); popupHolding = null; }
            }
        }

        // ------------------------------------------------------------------ a settlement held by someone else
        private static void Foreign(WorldComponent_Campaign c, Settlement s, Rect col)
        {
            var nb = new Rect(col.x, col.y, col.width, 28f);
            Widgets.DrawBoxSolid(nb, BannerOff);
            GUI.color = new Color(0.5f, 0.45f, 0.4f); Widgets.DrawBox(nb, 1); GUI.color = Color.white;
            Text.Anchor = TextAnchor.MiddleCenter; GUI.color = new Color(0.8f, 0.76f, 0.7f);
            Widgets.Label(nb, s.Name);
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
            var body = new Rect(col.x, col.y + 34f, col.width, col.height - 34f);
            Widgets.DrawBoxSolid(body, new Color(0f, 0f, 0f, 0.35f));
            var f = s.Faction;
            if (f != null)
            {
                GUI.color = f.Color;
                GUI.DrawTexture(new Rect(body.center.x - 36f, body.y + 18f, 72f, 72f), f.def.FactionIcon, ScaleMode.ScaleToFit);
                GUI.color = Color.white;
                Text.Anchor = TextAnchor.UpperCenter;
                Widgets.Label(new Rect(body.x, body.y + 98f, body.width, 22f), "Held by " + f.Name);
                GUI.color = f.HostileTo(c.ruled) ? new Color(0.95f, 0.45f, 0.35f) : new Color(0.7f, 0.85f, 0.6f);
                Widgets.Label(new Rect(body.x, body.y + 120f, body.width, 22f), f.HostileTo(c.ruled) ? "At war with you" : "At peace with you");
                GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
                // what its masters have built there
                var town = AITowns.Of(c, s);
                if (town != null)
                {
                    float x = body.x + 6f, y = body.y + 148f, sz = Mathf.Min(34f, (body.width - 12f) / 6f - 4f);
                    foreach (var b in town.Built)
                    {
                        var br = new Rect(x, y, sz, sz);
                        GUI.DrawTexture(br, b.Icon);
                        TooltipHandler.TipRegion(br, b.LabelFor(WorldComponent_Campaign.CultureOf(f.def)) + (b.tier > 1 ? $" (tier {b.tier})" : ""));
                        x += sz + 4f;
                        if (x + sz > body.xMax) { x = body.x + 6f; y += sz + 4f; }
                    }
                    if (town.building != null)
                    {
                        Text.Font = GameFont.Tiny; GUI.color = new Color(0.8f, 0.75f, 0.65f);
                        Widgets.Label(new Rect(body.x + 6f, y + sz + 4f, body.width - 12f, 20f), $"Building: {town.building.LabelFor(WorldComponent_Campaign.CultureOf(f.def))}");
                        GUI.color = Color.white; Text.Font = GameFont.Small;
                    }
                }
            }
            if (Mouse.IsOver(col)) Widgets.DrawHighlight(col);
            var aiT = AITowns.Of(c, s, false);
            string built = aiT == null ? "" : "\nBuilt: " + (aiT.Built.Any() ? string.Join(", ", aiT.Built.Select(b => b.LabelFor(WorldComponent_Campaign.CultureOf(f?.def)))) : "nothing yet");
            TooltipHandler.TipRegion(col, $"{s.Name} is held by the {f?.Name}. Take it to complete the province; what they built there becomes yours.{built}\nClick to look at it on the map.");
            if (Widgets.ButtonInvisible(col)) CameraJumper.TryJump(s);
        }

        // ------------------------------------------------------------------ the panel on the left: what the mouse is over
        private static void InfoPanel(WorldComponent_Campaign c, Holding sel, string culture, string prov, Edict edict, bool whole)
        {
            var r = new Rect(12f, UI.screenHeight - 96f - 372f, 270f, 372f);
            if (PanelTex != null) GUI.DrawTexture(r, PanelTex); else { Widgets.DrawBoxSolid(r, new Color(0.1f, 0.09f, 0.08f, 0.94f)); GUI.color = Bronze; Widgets.DrawBox(r, 2); GUI.color = Color.white; }
            GameComponent_TopBar.BlockClicks(r);
            var inner = r.ContractedBy(14f);
            float y = inner.y;
            void Title(string t)
            {
                Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.UpperCenter; GUI.color = Parch;
                Widgets.Label(new Rect(inner.x, y, inner.width, 32f), t);
                GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
                y += 34f;
            }
            void Picture(Texture2D tex)
            {
                var pr = new Rect(inner.x + (inner.width - 120f) / 2f, y, 120f, 120f);
                if (SlotTex != null) GUI.DrawTexture(pr, SlotTex);
                GUI.DrawTexture(pr.ContractedBy(12f), tex, ScaleMode.ScaleToFit);
                y += 128f;
            }
            void Line(Texture2D icon, string text, Color col)
            {
                if (icon != null) GUI.DrawTexture(new Rect(inner.x, y + 1f, 20f, 20f), icon);
                GUI.color = col; Widgets.Label(new Rect(inner.x + (icon != null ? 26f : 0f), y, inner.width - 26f, 44f), text); GUI.color = Color.white;
                y += Mathf.Max(22f, Text.CalcHeight(text, inner.width - 26f));
            }

            if (hoverDef != null)
            {
                var d = hoverDef;
                Title(d.LabelFor(culture));
                Picture(d.Icon);
                GUI.color = new Color(0.85f, 0.8f, 0.7f); Text.Font = GameFont.Tiny;
                float dh = Text.CalcHeight(d.description ?? "", inner.width);
                Widgets.Label(new Rect(inner.x, y, inner.width, dh), d.description ?? "");
                Text.Font = GameFont.Small; GUI.color = Color.white;
                y += dh + 6f;
                if (d.gold != 0) Line(Icons.Gold, $"{d.gold:+#;-#} gold", Bronze);
                if (d.food != 0) Line(Icons.Food, $"{d.food:+#;-#} food", Color.white);
                if (d.manpower != 0) Line(Icons.Manpower, $"{d.manpower:+#;-#} recruits", Color.white);
                if (d.research != 0) Line(Icons.Research, $"{d.research:+#;-#} research", Color.white);
                if (d.order != 0) Line(Icons.Order, $"{d.order:+#;-#} order", Color.white);
                if (d.defense != 0) Line(Icons.Defence, $"{d.defense:+#;-#} defence", Color.white);
                if (d.growth != 0) Line(Icons.Growth, $"{d.growth:+#;-#} growth", Color.white);
                if (d.upkeep != 0) Line(null, $"Upkeep {d.upkeep} gold", new Color(0.95f, 0.6f, 0.5f));
                return;
            }
            var h = hoverCore && hoverHolding != null ? hoverHolding : sel;
            Title(h.settlement.Name);
            Picture(Icons.Settlement(h.level));
            Text.Anchor = TextAnchor.UpperCenter; GUI.color = Bronze;
            Widgets.Label(new Rect(inner.x, y - 6f, inner.width, 22f), CampaignUI.LevelName(h.level, culture) + (prov != null ? "  ·  " + prov : ""));
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
            y += 20f;
            if (hoverCore)
            {
                if (h.Upgrading) Line(Icons.Growth, $"Being raised to a {CampaignUI.LevelName(h.level + 1, culture)}: {h.upgradeTurns} turn(s). Click to cancel.", new Color(1f, 0.9f, 0.6f));
                else if (h.level >= Holding.MaxLevel) Line(Icons.Growth, "As large as a settlement can be.", Color.white);
                else
                {
                    Line(Icons.Population, $"Next: {CampaignUI.LevelName(h.level + 1, culture)} at {h.NextPopulation:N0} people (now {h.population:N0}).", h.CanGrowNow ? new Color(0.6f, 0.9f, 0.5f) : Color.white);
                    Line(Icons.Gold, $"Costs {h.UpgradeCost} gold and {h.UpgradeTurns} turns. Opens a building slot.", Bronze);
                    if (h.CanGrowNow) Line(null, "Click to raise the settlement.", new Color(0.6f, 0.9f, 0.5f));
                }
                return;
            }
            Line(Icons.Population, $"{h.population:N0} people, {h.GrowthRate(c):+0.0;-0.0}% a season", Color.white);
            Line(Icons.Gold, $"{h.Gold:+#;-#;0} gold", Bronze);
            Line(Icons.Food, $"{h.Food:+#;-#;0} food", Color.white);
            Line(Icons.Manpower, $"{h.Manpower:+#;-#;0} recruits", Color.white);
            Line(Icons.Research, $"{h.Research:+#;-#;0} research", Color.white);
            Line(Icons.Order, $"{h.Order:+#;-#;0} order", Color.white);
            Line(Icons.Defence, $"{h.Defense} defence", Color.white);
            if (edict != null && whole) Line(null, $"Edict: {edict.name} ({edict.Effects()})", new Color(0.95f, 0.85f, 0.5f));
        }

        private static string Short(int n) => n >= 10000 ? (n / 1000f).ToString("0") + "k" : n >= 1000 ? (n / 1000f).ToString("0.0") + "k" : n.ToString();

        // ------------------------------------------------------------------ the numbers under each of your settlements on the map
        public static void MapLabels(WorldComponent_Campaign c)
        {
            var cam = Find.WorldCamera;
            if (cam == null) return;
            var camPos = cam.transform.position;
            if (camPos.magnitude > 420f) return;   // only when looking closely
            Text.Font = GameFont.Tiny;
            foreach (var h in c.holdings)
            {
                var s = h.settlement;
                if (s == null || s.Destroyed) continue;
                var pos = s.DrawPos;
                if (Vector3.Dot(pos.normalized, camPos.normalized) < 0.6f) continue;
                Vector2 ui = GenWorldUI.WorldToUIPosition(pos);
                var r = new Rect(ui.x - 78f, ui.y + 12f, 156f, 18f);
                if (UICover.Covers(r)) continue;
                Widgets.DrawBoxSolid(r, new Color(0.08f, 0.07f, 0.06f, 0.78f));
                GUI.color = new Color(Bronze.r, Bronze.g, Bronze.b, 0.6f); Widgets.DrawBox(r, 1); GUI.color = Color.white;
                float x = r.x + 3f;
                void Bit(Texture2D icon, string v, Color col)
                {
                    GUI.DrawTexture(new Rect(x, r.y + 2f, 14f, 14f), icon);
                    GUI.color = col; Widgets.Label(new Rect(x + 16f, r.y, 36f, r.height), v); GUI.color = Color.white;
                    x += 51f;
                }
                float rate = h.GrowthRate(c);
                Bit(Icons.Gold, h.Gold.ToString(), new Color(0.95f, 0.85f, 0.5f));
                Bit(Icons.Growth, $"{rate:0.0}%", rate >= 0 ? new Color(0.6f, 0.9f, 0.5f) : new Color(0.95f, 0.45f, 0.35f));
                Bit(Icons.Order, h.Order.ToString("+#;-#;0"), h.Order >= 0 ? Color.white : new Color(0.95f, 0.45f, 0.35f));
            }
            Text.Font = GameFont.Small;
        }
    }
}
