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

        // ------------------------------------------------------------------ provinces: groups of about three neighbouring settlements
        private static readonly string[] Ordinals = { "Prima", "Secunda", "Tertia", "Quarta", "Quinta", "Sexta", "Septima", "Octava", "Nona", "Decima" };
        private static Dictionary<int, string> provOf = new Dictionary<int, string>();
        private static Dictionary<string, string> regionOfProv = new Dictionary<string, string>();
        public static string RegionOf(string province) => province != null && regionOfProv.TryGetValue(province, out var r) ? r : province;
        private static Dictionary<string, List<Settlement>> members = new Dictionary<string, List<Settlement>>();
        private static readonly HashSet<string> civ = new HashSet<string>();
        private static int signature = -1;
        private static World built;

        // every town counts, yours too: a province is the same land whoever holds it
        private static bool Counts(Settlement s) =>
            s?.Faction != null && !s.Faction.Hidden && s.Tile.Valid && s.Tile.Layer != null && s.Tile.Layer.IsRootSurface;

        private static string BaseOf(string province)
        {
            if (province == null) return null;
            int i = province.LastIndexOf(' ');
            return i > 0 && Ordinals.Contains(province.Substring(i + 1)) ? province.Substring(0, i) : province;
        }

        private static int BoxOf(Settlement s)
        {
            try
            {
                var ll = Find.WorldGrid.LongLatOf(s.Tile);
                for (int k = 0; k < Boxes.Length; k++) if (Boxes[k].Has(ll.x, ll.y)) return k;
            }
            catch { }
            return -1;
        }

        /// <summary>The provinces are drawn once, when the campaign begins, and kept in the save: a town keeps its province
        /// whoever takes it and however many towns fall or rise around it. A town founded later joins the province of its
        /// nearest neighbour in the same region.</summary>
        private static void Ensure()
        {
            if (Find.World == null) return;
            var all = Find.WorldObjects.Settlements.Where(Counts).OrderBy(s => s.ID).ToList();
            int sig = all.Count * 7919 + all.Sum(s => s.ID % 100000);
            if (built == Find.World && sig == signature) return;
            built = Find.World; signature = sig;
            var camp = WorldComponent_Campaign.Get;
            var saved = camp?.provinces;
            if (saved == null || saved.Count == 0)
            {
                saved = Draw(all);
                if (camp != null) camp.provinces = saved;
            }
            else
            {
                // towns that came after: the province of the nearest town of the same region
                foreach (var s in all.Where(x => !saved.ContainsKey(x.ID)).ToList())
                {
                    int box = BoxOf(s);
                    string baseName = box >= 0 ? Boxes[box].name : "Barbaricum";
                    var p = Find.WorldGrid.GetTileCenter(s.Tile);
                    var near = all.Where(o => o != s && saved.ContainsKey(o.ID) && BaseOf(saved[o.ID]) == baseName)
                                  .OrderBy(o => (Find.WorldGrid.GetTileCenter(o.Tile) - p).sqrMagnitude).FirstOrDefault();
                    saved[s.ID] = near != null ? saved[near.ID] : baseName;
                }
            }
            provOf = new Dictionary<int, string>(); members = new Dictionary<string, List<Settlement>>(); civ.Clear(); regionOfProv = new Dictionary<string, string>();
            foreach (var s in all)
            {
                if (!saved.TryGetValue(s.ID, out var name)) continue;
                provOf[s.ID] = name;
                string b = BaseOf(name);
                regionOfProv[name] = b;
                if (!members.TryGetValue(name, out var l)) members[name] = l = new List<Settlement>();
                l.Add(s);
                if (Boxes.Any(x => x.name == b && x.civ)) civ.Add(name);
            }
        }

        /// <summary>Groups of about three neighbouring towns in each region, named west to east.</summary>
        private static Dictionary<int, string> Draw(List<Settlement> all)
        {
            var result = new Dictionary<int, string>();
            foreach (var g in all.GroupBy(BoxOf))
            {
                string baseName = g.Key >= 0 ? Boxes[g.Key].name : "Barbaricum";
                var list = g.ToList();
                var pos = list.Select(s => Find.WorldGrid.GetTileCenter(s.Tile)).ToList();
                int k = Mathf.Max(1, Mathf.RoundToInt(list.Count / 3f));
                // farthest-point seeds, then a few rounds of k-means
                var centres = new List<Vector3> { pos[0] };
                while (centres.Count < k)
                    centres.Add(pos.OrderByDescending(p => centres.Min(c => (c - p).sqrMagnitude)).First());
                var assign = new int[list.Count];
                for (int it = 0; it < 10; it++)
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        int best = 0; float bd = float.MaxValue;
                        for (int c = 0; c < k; c++) { float d = (centres[c] - pos[i]).sqrMagnitude; if (d < bd) { bd = d; best = c; } }
                        assign[i] = best;
                    }
                    for (int c = 0; c < k; c++)
                    {
                        var m = Enumerable.Range(0, list.Count).Where(i => assign[i] == c).ToList();
                        if (m.Count > 0) { var v = Vector3.zero; foreach (int i in m) v += pos[i]; centres[c] = v / m.Count; }
                    }
                }
                // name them west to east by the middle of each group
                var used = Enumerable.Range(0, k).Where(c => assign.Contains(c)).ToList();
                var order = used.OrderBy(c => Find.WorldGrid.LongLatOf(list[Enumerable.Range(0, list.Count).First(i => assign[i] == c)].Tile).x).ToList();
                for (int i = 0; i < list.Count; i++)
                {
                    int rank = order.IndexOf(assign[i]);
                    result[list[i].ID] = order.Count == 1 ? baseName : baseName + " " + (rank < Ordinals.Length ? Ordinals[rank] : (rank + 1).ToString());
                }
            }
            return result;
        }

        public static string Of(Settlement s)
        {
            if (s == null) return null;
            Ensure();
            return provOf.TryGetValue(s.ID, out var p) ? p : null;
        }
        public static bool Civilised(Settlement s) { var p = Of(s); return p != null && civ.Contains(p); }

        public static List<Settlement> Members(string province)
        {
            Ensure();
            return province != null && members.TryGetValue(province, out var l) ? l.Where(s => !s.Destroyed).ToList() : new List<Settlement>();
        }

        public static int Held(string province, Faction f) => Members(province).Count(s => s.Faction == f);

        public static bool HeldWhole(Settlement s, Faction f)
        {
            var p = Of(s);
            if (p == null || f == null) return false;
            var m = Members(p);
            return m.Count > 0 && m.All(x => x.Faction == f);
        }

        // ------------------------------------------------------------------ edicts
        public static readonly Edict[] Edicts =
        {
            new Edict { name = "Tax collection", desc = "The collectors go from door to door.", goldPct = 0.25f, order = -1 },
            new Edict { name = "Grain dole", desc = "Free bread for the people of the province.", order = 3, growth = 0.6f, goldPct = -0.1f },
            new Edict { name = "Levy", desc = "Every household gives a son to the army.", manpowerPct = 0.5f, order = -1 },
            new Edict { name = "Patronage of learning", desc = "Schools, libraries and teachers paid from the treasury.", research = 3, goldPct = -0.05f },
            new Edict { name = "Martial law", desc = "Soldiers in the streets and a curfew at night.", order = 5, growth = -0.4f },
        };

        /// <summary>Province names on the map, in large spaced capitals, as Total War writes them.</summary>
        public static void DrawLabels()
        {
            var cam = Find.WorldCamera;
            if (cam == null) return;
            var camPos = cam.transform.position;
            var groups = new Dictionary<string, List<Vector3>>();
            bool near = camPos.magnitude < 300f;      // close in: provinces; drawn back: the great regions
            foreach (var s in Find.WorldObjects.Settlements)
            {
                if (s.Faction == null || s.Faction.Hidden || !s.Tile.Valid || s.Tile.Layer == null || !s.Tile.Layer.IsRootSurface) continue;
                var p = near ? Of(s) : RegionOf(Of(s));
                if (p == null) continue;
                if (!groups.TryGetValue(p, out var l)) groups[p] = l = new List<Vector3>();
                l.Add(Find.WorldGrid.GetTileCenter(s.Tile));
            }
            float alpha = 0.8f;
            Text.Font = GameFont.Small; Text.Anchor = TextAnchor.MiddleCenter;
            var taken = new List<Rect>();
            // the biggest provinces choose their place first
            foreach (var kv in groups.OrderByDescending(g => g.Value.Count))
            {
                var mid = Vector3.zero;
                foreach (var v in kv.Value) mid += v;
                mid /= kv.Value.Count;
                // the label sits by a real town of the province (the one nearest its middle), not in the empty middle
                // of a scattered group, which can fall in the sea or in the next province
                var anchor = kv.Value.OrderBy(v => (v - mid).sqrMagnitude).First();
                if (Vector3.Dot(anchor.normalized, camPos.normalized) < 0.55f) continue;   // the far side of the world
                Vector2 ui = GenWorldUI.WorldToUIPosition(anchor);
                string label = string.Join(" ", kv.Key.ToUpper().ToCharArray());
                float w = Text.CalcSize(label).x + 8f;
                Rect r = default; bool ok = false;
                foreach (float dy in new[] { 26f, -30f, 52f, -56f })
                {
                    r = new Rect(ui.x - w / 2f, ui.y + dy - 12f, w, 24f);
                    if (!taken.Any(t => t.Overlaps(r))) { ok = true; break; }
                }
                if (!ok) continue;                     // no room: leave it out rather than write over another
                taken.Add(r);
                GUI.color = new Color(0f, 0f, 0f, alpha * 0.7f);
                Widgets.Label(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), label);
                GUI.color = new Color(0.95f, 0.88f, 0.7f, alpha);
                Widgets.Label(r, label);
            }
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
        }
    }

    public class Edict
    {
        public string name, desc;
        public float goldPct, manpowerPct, growth;
        public int order, research;
        public string Effects()
        {
            var p = new List<string>();
            if (goldPct != 0) p.Add($"{goldPct * 100:+0;-0}% gold");
            if (manpowerPct != 0) p.Add($"{manpowerPct * 100:+0;-0}% recruits");
            if (research != 0) p.Add($"{research:+0;-0} research");
            if (order != 0) p.Add($"{order:+0;-0} order");
            if (growth != 0) p.Add($"{growth:+0.0;-0.0}% growth");
            return string.Join(", ", p);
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
