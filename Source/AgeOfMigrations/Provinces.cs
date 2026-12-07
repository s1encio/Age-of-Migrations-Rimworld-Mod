using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace AgeOfMigrations
{
    /// <summary>
    /// Provinces, as in Total War: every settlement belongs to a historical province by where it lies; a province is the
    /// regions of its settlements together. Each settlement paints its own region in its owner's colour, so taking a city
    /// takes its region; holding every city of a province brings a bonus. Thin dark lines on the map divide the provinces.
    /// </summary>
    public static class Provinces
    {
        private struct Box
        {
            public string name; public float lon0, lon1, lat0, lat1; public bool civ;
            public Box(string n, float a, float b, float c, float d, bool civ) { name = n; lon0 = a; lon1 = b; lat0 = c; lat1 = d; this.civ = civ; }
            public bool Has(float lon, float lat) => lon >= lon0 && lon <= lon1 && lat >= lat0 && lat <= lat1;
        }

        // the order matters: the first box that holds a place wins
        private static readonly Box[] Boxes =
        {
            new Box("Britannia", -8f, 2f, 49.8f, 59f, true),
            new Box("Hispania", -10f, 3.5f, 35.8f, 44f, true),
            new Box("Mauretania", -10f, 7f, 29f, 37.5f, true),
            new Box("Africa", 7f, 20f, 29f, 38f, true),
            new Box("Aquitania", -2f, 6f, 42.5f, 46.5f, true),
            new Box("Gallia", -5f, 8.2f, 45.5f, 51.5f, true),
            new Box("Italia", 6.5f, 19f, 36.5f, 46.4f, true),
            new Box("Raetia", 8.2f, 15f, 46.4f, 48.8f, true),
            new Box("Pannonia", 15f, 21f, 44.5f, 48.8f, true),
            new Box("Dalmatia", 14f, 21f, 40.5f, 44.5f, true),
            new Box("Achaea", 19f, 25f, 34.5f, 40.5f, true),
            new Box("Macedonia", 21f, 25f, 40.5f, 42.5f, true),
            new Box("Thracia", 25f, 30.5f, 40.5f, 44f, true),
            new Box("Moesia", 21f, 25f, 42.5f, 44.5f, true),
            new Box("Dacia", 21f, 30f, 44.5f, 48.8f, false),
            new Box("Asia", 25f, 32f, 35.5f, 40.5f, true),
            new Box("Pontus", 32f, 41f, 39.5f, 42.5f, true),
            new Box("Cappadocia", 32f, 39f, 36.2f, 39.5f, true),
            new Box("Armenia", 39f, 47f, 37.5f, 41.5f, true),
            new Box("Syria", 34.5f, 40f, 33f, 37.2f, true),
            new Box("Palaestina", 33f, 38.5f, 28f, 33f, true),
            new Box("Aegyptus", 24f, 36f, 21f, 31.6f, true),
            new Box("Arabia", 36f, 50f, 15f, 30f, false),
            new Box("Mesopotamia", 40f, 48f, 29f, 37.5f, true),
            new Box("Media", 45f, 54f, 33.5f, 39.5f, true),
            new Box("Persis", 48f, 58f, 25f, 33.5f, true),
            new Box("Khorasan", 54f, 68f, 31f, 40f, true),
            new Box("Caucasia", 38f, 52f, 41.5f, 45f, false),
            new Box("Germania", 5f, 15.5f, 48.8f, 55.5f, false),
            new Box("Gothia", 15.5f, 30f, 48.8f, 56f, false),
            new Box("Scythia", 30f, 52f, 44f, 56f, false),
            new Box("Scandza", 4f, 31f, 55.5f, 71f, false),
            new Box("Sarmatia", 30f, 60f, 56f, 66f, false),
            new Box("the Steppe", 52f, 90f, 40f, 56f, false),
        };

        private static readonly Dictionary<int, int> cache = new Dictionary<int, int>();   // settlement ID → box index (-1: none)

        private static int Index(Settlement s)
        {
            if (s == null || !s.Tile.Valid) return -1;
            if (cache.TryGetValue(s.ID, out int i)) return i;
            i = -1;
            try
            {
                var ll = Find.WorldGrid.LongLatOf(s.Tile);
                for (int k = 0; k < Boxes.Length; k++) if (Boxes[k].Has(ll.x, ll.y)) { i = k; break; }
            }
            catch { }
            cache[s.ID] = i;
            return i;
        }

        public static string Of(Settlement s) { int i = Index(s); return i >= 0 ? Boxes[i].name : null; }
        public static bool Civilised(Settlement s) { int i = Index(s); return i >= 0 && Boxes[i].civ; }

        public static List<Settlement> Members(string province) =>
            province == null ? new List<Settlement>() :
            Find.WorldObjects.Settlements.Where(s => s.Faction != null && !s.Faction.Hidden && s.Tile.Valid && s.Tile.Layer != null && s.Tile.Layer.IsRootSurface && Of(s) == province).ToList();

        public static int Held(string province, Faction f) => Members(province).Count(s => s.Faction == f);

        public static bool HeldWhole(Settlement s, Faction f)
        {
            var p = Of(s);
            if (p == null || f == null) return false;
            var m = Members(p);
            return m.Count > 1 && m.All(x => x.Faction == f);
        }

        /// <summary>Province names on the map, in large spaced capitals, as Total War writes them.</summary>
        public static void DrawLabels()
        {
            var cam = Find.WorldCamera;
            if (cam == null) return;
            var camPos = cam.transform.position;
            var groups = new Dictionary<string, List<Vector3>>();
            foreach (var s in Find.WorldObjects.Settlements)
            {
                if (s.Faction == null || s.Faction.Hidden || !s.Tile.Valid || s.Tile.Layer == null || !s.Tile.Layer.IsRootSurface) continue;
                var p = Of(s);
                if (p == null) continue;
                if (!groups.TryGetValue(p, out var l)) groups[p] = l = new List<Vector3>();
                l.Add(Find.WorldGrid.GetTileCenter(s.Tile));
            }
            float dist = camPos.magnitude;
            float alpha = Mathf.Clamp01((dist - 160f) / 120f) * 0.8f;   // only when the camera is drawn back
            if (alpha <= 0.02f) return;
            Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.MiddleCenter;
            foreach (var kv in groups)
            {
                var c = Vector3.zero;
                foreach (var v in kv.Value) c += v;
                c /= kv.Value.Count;
                c = c.normalized * kv.Value[0].magnitude;
                if (Vector3.Dot(c.normalized, camPos.normalized) < 0.55f) continue;   // the far side of the world
                Vector2 ui = GenWorldUI.WorldToUIPosition(c);
                string label = string.Join(" ", kv.Key.ToUpper().ToCharArray());
                var r = new Rect(ui.x - 200f, ui.y - 16f, 400f, 32f);
                GUI.color = new Color(0f, 0f, 0f, alpha * 0.7f);
                Widgets.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), label);
                GUI.color = new Color(0.95f, 0.88f, 0.7f, alpha);
                Widgets.Label(r, label);
            }
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
        }
    }

    /// <summary>The interface icons, drawn in RimWorld's style.</summary>
    [StaticConstructorOnStartup]
    public static class Icons
    {
        private static Texture2D T(string n) => ContentFinder<Texture2D>.Get("UI/Icons/LR_Icon_" + n, false) ?? BaseContent.BadTex;
        public static readonly Texture2D Gold = T("Gold"), Income = T("Income"), Food = T("Food"), Manpower = T("Manpower"), Research = T("Research"),
            Order = T("Order"), Defence = T("Defence"), Population = T("Population"), Growth = T("Growth"), Year = T("Year");
        private static readonly Texture2D[] Settlements = { T("Settlement1"), T("Settlement2"), T("Settlement3"), T("Settlement4"), T("Settlement5"), T("Settlement6") };
        public static Texture2D Settlement(int level) => Settlements[Mathf.Clamp(level - 1, 0, 5)];
    }
}
