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
    /// The migrating peoples, as in Attila: the Huns, Vandals, Ostrogoths and Visigoths hold no towns at the start. They
    /// are hordes: armies that carry their camp with them, with its buildings, its people and its recruiting. The Huns
    /// ride as four hordes, the others as three. A horde fights, besieges and takes towns like any army.
    /// </summary>
    public static class NomadHordes
    {
        public static readonly Dictionary<string, int> Count = new Dictionary<string, int>
        {
            { "LR_Huns", 4 }, { "LR_Vandals", 3 }, { "LR_Ostrogoths", 3 }, { "LR_Visigoths", 3 },
        };

        public static bool IsNomad(Faction f) => f != null && Count.ContainsKey(f.def.defName);

        /// <summary>At the start of a campaign: every camp of a migrating people is struck, and its people gathered into hordes.</summary>
        public static void Convert(WorldComponent_Campaign c)
        {
            foreach (var f in Find.FactionManager.AllFactionsListForReading.Where(IsNomad).ToList())
            {
                var camps = Find.WorldObjects.Settlements.Where(s => s.Faction == f && !s.Destroyed).ToList();
                if (camps.Count == 0) continue;
                int n = Mathf.Min(Count[f.def.defName], camps.Count);
                // the hordes start spread over the people's lands: each far from the others
                var picks = new List<Settlement> { camps.OrderByDescending(s => GameComponent_RomanCapitals.IsCapital(s, out _) ? 1 : 0).First() };
                while (picks.Count < n)
                    picks.Add(camps.Where(s => !picks.Contains(s)).OrderByDescending(s => picks.Min(p => Find.WorldGrid.ApproxDistanceInTiles(s.Tile, p.Tile))).First());
                foreach (var home in picks)
                {
                    try { Make(c, f, home.Tile, home.Name, f.def.defName == "LR_Huns" ? 8 : 7); }
                    catch (Exception e) { Log.Error("[Age of Migrations] horde: " + e); }
                }
                foreach (var s in camps) if (!s.Destroyed) s.Destroy();
            }
            Territory.Invalidate();
        }

        public static WorldObject_Army Make(WorldComponent_Campaign c, Faction f, PlanetTile tile, string name, int battalions)
        {
            var def = DefDatabase<WorldObjectDef>.GetNamedSilentFail("LR_Horde") ?? DefDatabase<WorldObjectDef>.GetNamed("LR_Army");
            var a = (WorldObject_Army)WorldObjectMaker.MakeWorldObject(def);
            a.SetFaction(f);
            a.Tile = tile; a.at = tile.tileId;
            a.name = "Horde of " + name;
            var pool = c.UnitsFor(f).Where(u => u.requiresTech.NullOrEmpty() && u.barracksTier <= 1).ToList();
            if (pool.Count == 0) pool = c.UnitsFor(f).ToList();
            for (int i = 0; i < Mathf.Min(battalions, WorldObject_Army.MaxUnits) && pool.Count > 0; i++)
            {
                int role = i % 5 == 3 ? 1 : i % 5 == 4 ? 3 : i == 0 ? 4 : 2;
                var u = pool.FirstOrDefault(x => ArmyPanel.Role(x) == role) ?? pool.RandomElement();
                a.units.Add(new ArmyUnit { def = u, men = u.men });
            }
            // the camp it carries: its people, a stockade for training warriors, and its herds and fields
            ProvinceBuildingDef B(string n) => DefDatabase<ProvinceBuildingDef>.GetNamedSilentFail(n);
            var h = new Holding { level = 2, population = 1400 + Rand.Range(0, 900), campName = name };
            h.EnsureSlots();
            int k = 0;
            foreach (var b in new[] { B("LR_Prov_Barracks"), B("LR_Prov_Farms") })
                if (b != null && k < h.slots.Count) h.slots[k++] = b;
            a.horde = h;
            Find.WorldObjects.Add(a);
            return a;
        }

        /// <summary>The army a camp belongs to.</summary>
        public static WorldObject_Army ArmyOf(Holding h) => CampaignAI.AllArmies.FirstOrDefault(a => a.horde == h);

        /// <summary>Every turn for the others' hordes: their warriors come of age, the battalions fill, and new ones join.</summary>
        public static void AITurn(WorldComponent_Campaign c, Faction f, AIState st)
        {
            foreach (var a in CampaignAI.AllArmies.Where(x => x.Faction == f && x.IsHorde).ToList())
            {
                st.gold += 40 + a.horde.level * 10;
                foreach (var u in a.units) if (u.men < u.def.men) u.men = Mathf.Min(u.def.men, u.men + Mathf.Max(1, Mathf.CeilToInt(u.def.men * 0.15f)));
                if (a.units.Count < WorldObject_Army.MaxUnits && st.gold >= 260)
                {
                    var pool = c.UnitsFor(f).Where(u => u.requiresTech.NullOrEmpty() && u.barracksTier <= 1).ToList();
                    if (pool.Count == 0) continue;
                    var u = pool.RandomElement();
                    a.units.Add(new ArmyUnit { def = u, men = u.men });
                    st.gold -= 200;
                }
            }
        }
    }

    /// <summary>The camp of a horde, above its army panel: the camp itself, its building slots, and recruiting.</summary>
    [StaticConstructorOnStartup]
    public static class HordeCampUI
    {
        private static readonly Texture2D SlotTex = ContentFinder<Texture2D>.Get("UI/LR_SlotFrame", false);
        private static readonly Color Bronze = new Color(0.82f, 0.64f, 0.32f);

        public static void Draw(WorldComponent_Campaign c, WorldObject_Army a, Rect panel)
        {
            var h = a.horde;
            if (h == null) return;
            h.EnsureSlots();
            string culture = c.Culture;
            const float cs = 64f;
            int cells = 1 + h.slots.Count + 1;
            var r = new Rect(panel.xMax - cells * (cs + 4f) - 24f, panel.y - cs - 40f, cells * (cs + 4f) + 16f, cs + 36f);
            Widgets.DrawBoxSolid(r, new Color(0.09f, 0.08f, 0.06f, 0.92f));
            GUI.color = Bronze; Widgets.DrawBox(r, 1); GUI.color = Color.white;
            Text.Font = GameFont.Tiny; GUI.color = Bronze;
            Widgets.Label(new Rect(r.x + 8f, r.y + 2f, r.width - 16f, 18f),
                $"CAMP OF THE HORDE  ·  {h.population:N0} people  ·  +{h.Gold / 2} gold, {h.Food:+0;-0} food, +{h.Manpower} men a turn");
            Text.Font = GameFont.Small; GUI.color = Color.white;
            float x = r.x + 8f, y = r.y + 22f;
            ProvinceUI.ClosePopupOnClickOutside(h);
            var core = new Rect(x, y, cs, cs);
            if (SlotTex != null) GUI.DrawTexture(core, SlotTex);
            ProvinceUI.CoreCell(c, h, core, culture);
            TooltipHandler.TipRegion(core, $"The camp: level {h.level}. It grows with its people; raising it opens another building slot.");
            x += cs + 4f;
            for (int i = 0; i < h.slots.Count; i++)
            {
                var cell = new Rect(x, y, cs, cs);
                if (SlotTex != null) GUI.DrawTexture(cell, SlotTex);
                ProvinceUI.SlotCell(c, h, i, cell, culture);
                var d = h.slots[i];
                if (d != null) TooltipHandler.TipRegion(cell, d.LabelFor(culture) + "\n" + d.description);
                x += cs + 4f;
            }
            var rec = new Rect(x, y, cs, cs);
            if (SlotTex != null) GUI.DrawTexture(rec, SlotTex);
            ProvinceUI.GarrisonCell(h, rec);
            ProvinceUI.Popup(c, culture);
            GameComponent_TopBar.BlockClicks(r);
        }
    }
}
