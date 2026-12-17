using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace AgeOfMigrations
{
    /// <summary>The main menu in the manner of Total War: Attila: a painted battle scene, the title, and a column of
    /// large entries down the left. The entries are vanilla's own (and other mods'), so every button still does what it did.</summary>
    [StaticConstructorOnStartup]
    public static class MainMenuStyle
    {
        private static readonly Texture2D Bg = ContentFinder<Texture2D>.Get("UI/Menu/LR_MenuBackground", false);
        private static readonly Texture2D Logo = ContentFinder<Texture2D>.Get("UI/Menu/LR_MenuLogo", false);
        private static readonly Texture2D Shade = ContentFinder<Texture2D>.Get("UI/Menu/LR_MenuShade", false);
        private static readonly Texture2D Hover = ContentFinder<Texture2D>.Get("UI/Menu/LR_MenuHover", false);
        private static readonly Dictionary<string, Texture2D> Labels = new Dictionary<string, Texture2D>();
        private static readonly Color Bone = new Color(0.86f, 0.82f, 0.74f), GoldC = new Color(1f, 0.82f, 0.45f);

        public static bool capturing;
        private static List<ListableOption> main;
        private static string hovered;

        public static bool Ready => Bg != null && Logo != null;

        public static void Capture(List<ListableOption> list)
        {
            if (list.Any(o => o is ListableOption_WebLink)) return;   // the web links are left out, as in Attila
            main = new List<ListableOption>(list);
        }

        private static Texture2D LabelTex(string key)
        {
            if (!Labels.TryGetValue(key, out var t)) Labels[key] = t = ContentFinder<Texture2D>.Get("UI/Menu/LR_Menu_" + key, false);
            return t;
        }

        /// <summary>Our picture for each vanilla entry, and entries we leave out.</summary>
        private static string KeyFor(string label)
        {
            if (label == "NewColony".Translate()) return "Campaign";
            if (label == "Custom battle") return "Battle";
            if (label == "LoadGame".Translate()) return "Load";
            if (label == "Options".Translate()) return "Options";
            if (label == "Mods".Translate()) return "Mods";
            if (label == "Credits".Translate()) return "Credits";
            if (label == "QuitToOS".Translate()) return "Quit";
            if (label == "Tutorial".Translate()) return "-";
            return null;
        }

        // the animation over the painted background: the town burns
        private const int FireFrames = 32;      // one loop every eight seconds, each frame blended into the next
        private static Texture2D[] fire;
        private static readonly Texture2D Glow = ContentFinder<Texture2D>.Get("UI/Menu/LR_MenuGlow", false);
        private static readonly Texture2D Ember = ContentFinder<Texture2D>.Get("UI/Menu/LR_MenuEmber", false);
        private struct Spark { public float x, y, vx, vy, life, max, size; }
        private static readonly List<Spark> sparks = new List<Spark>();
        private static float lastT = -1f;
        private static readonly System.Random rnd = new System.Random();

        public static void Background()
        {
            float sw = UI.screenWidth, sh = UI.screenHeight;
            GUI.DrawTexture(new Rect(0f, 0f, sw, sh), Bg, ScaleMode.ScaleAndCrop);
            // the picture is 1920 x 1080, scaled to cover the screen: where its points land
            float sc = Mathf.Max(sw / 1920f, sh / 1080f);
            float ox = (sw - 1920f * sc) / 2f, oy = (sh - 1080f * sc) / 2f;
            Rect R(float x, float y, float w, float h) => new Rect(ox + x * sc, oy + y * sc, w * sc, h * sc);
            float t = Time.realtimeSinceStartup;
            if (Event.current.type != EventType.Repaint) return;
            // the glow over the town, flickering
            if (Glow != null)
            {
                float fl = 0.6f + 0.22f * (Mathf.PerlinNoise(t * 0.9f, 0.3f) - 0.5f) + 0.12f * (Mathf.PerlinNoise(t * 2.3f, 4.1f) - 0.5f);
                GUI.color = new Color(1f, 1f, 1f, Mathf.Clamp01(fl) * 0.3f);
                GUI.DrawTexture(R(760f, 180f, 1180f, 640f), Glow);
                GUI.color = Color.white;
            }
            // the flames and the smoke: a loop of frames
            if (fire == null)
            {
                fire = new Texture2D[FireFrames];
                for (int i = 0; i < FireFrames; i++) fire[i] = ContentFinder<Texture2D>.Get("UI/Menu/LR_MenuFire_" + i, false);
            }
            float ft = t * 4f;
            int f0 = (int)ft % FireFrames, f1 = (f0 + 1) % FireFrames;
            float mix = ft - Mathf.Floor(ft);
            var fr = R(760f, 100f, 1120f, 620f);
            if (fire[f0] != null) GUI.DrawTexture(fr, fire[f0]);
            if (fire[f1] != null) { GUI.color = new Color(1f, 1f, 1f, mix); GUI.DrawTexture(fr, fire[f1]); GUI.color = Color.white; }
            // embers, rising from the town and drifting off on the wind
            float dt = lastT < 0f ? 0f : Mathf.Min(0.1f, t - lastT);
            lastT = t;
            if (Ember != null)
            {
                int want = 70;
                while (sparks.Count < want)
                {
                    float life = 5f + (float)rnd.NextDouble() * 7f;
                    sparks.Add(new Spark
                    {
                        x = 1000f + (float)rnd.NextDouble() * 820f, y = 540f + (float)rnd.NextDouble() * 110f,
                        vx = -6f - (float)rnd.NextDouble() * 22f, vy = -18f - (float)rnd.NextDouble() * 34f,
                        life = sparks.Count < want / 2 && lastT == t && dt == 0f ? (float)rnd.NextDouble() * life : 0f, max = life,
                        size = 2f + (float)rnd.NextDouble() * 4f,
                    });
                }
                for (int i = sparks.Count - 1; i >= 0; i--)
                {
                    var p = sparks[i];
                    p.life += dt;
                    if (p.life >= p.max) { sparks.RemoveAt(i); continue; }
                    p.x += (p.vx + Mathf.Sin(t * 0.7f + i) * 8f) * dt;
                    p.y += p.vy * dt;
                    p.vy *= 1f - 0.08f * dt;
                    sparks[i] = p;
                    float a = Mathf.Clamp01(p.life / 0.8f) * Mathf.Clamp01((p.max - p.life) / 2f) * (0.6f + 0.4f * Mathf.Sin(t * 3f + i * 1.7f));
                    GUI.color = new Color(1f, 0.75f, 0.4f, a);
                    GUI.DrawTexture(R(p.x - p.size / 2f, p.y - p.size / 2f, p.size, p.size), Ember);
                }
                GUI.color = Color.white;
            }
        }

        public static void Draw()
        {
            main = null;
            capturing = true;
            try
            {
                bool anyMapFiles = (bool)(AccessTools.Field(typeof(MainMenuDrawer), "anyMapFiles")?.GetValue(null) ?? true);
                // vanilla builds its list of entries far off screen, and hands it to us instead of drawing it
                MainMenuDrawer.DoMainMenuControls(new Rect(-8000f, -8000f, 400f, 1400f), anyMapFiles);
            }
            finally { capturing = false; }

            float sw = UI.screenWidth, sh = UI.screenHeight;
            if (Shade != null) GUI.DrawTexture(new Rect(0f, 0f, Mathf.Min(760f, sw * 0.5f), sh), Shade);

            float lw = Mathf.Min(620f, sw * 0.42f), lh = lw * 300f / 1100f;
            var logo = new Rect(40f, Mathf.Max(30f, sh * 0.07f), lw, lh);
            GUI.DrawTexture(logo, Logo, ScaleMode.ScaleToFit);

            if (main == null) return;
            // Load game: vanilla only offers it once it has looked for save files; offer it always, after the campaign
            if (!main.Any(o => o?.label == "LoadGame".Translate()))
            {
                int at = Mathf.Min(main.Count, Mathf.Max(0, main.FindIndex(o => o?.label == "Custom battle") + 1));
                if (at == 0) at = Mathf.Min(1, main.Count);
                main.Insert(at, new ListableOption("LoadGame".Translate(), () =>
                {
                    Find.WindowStack.Add(new Dialog_SaveFileList_Load());
                }));
            }
            float y = logo.yMax + Mathf.Max(30f, sh * 0.06f);
            float rowH = Mathf.Clamp(sh * 0.052f, 40f, 58f);
            string now = null;
            foreach (var o in main)
            {
                if (o?.label == null) continue;
                string key = KeyFor(o.label);
                if (key == "-") continue;
                var row = new Rect(40f, y, Mathf.Min(520f, sw * 0.36f), rowH);
                bool over = Mouse.IsOver(row);
                if (over)
                {
                    now = o.label;
                    if (Hover != null) GUI.DrawTexture(row, Hover);
                    Widgets.DrawBoxSolid(new Rect(row.x, row.y + 4f, 4f, row.height - 8f), new Color(0.9f, 0.7f, 0.35f));
                }
                var tex = key != null ? LabelTex(key) : null;
                GUI.color = over ? GoldC : Bone;
                if (tex != null)
                {
                    float th = rowH * 0.8f, tw = th * tex.width / tex.height;
                    GUI.DrawTexture(new Rect(row.x + 24f, row.y + (rowH - th) / 2f, tw, th), tex);
                }
                else
                {
                    Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.MiddleLeft;
                    Widgets.Label(new Rect(row.x + 26f, row.y, row.width - 30f, row.height), o.label.ToUpper());
                    Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
                }
                GUI.color = Color.white;
                if (Widgets.ButtonInvisible(row))
                {
                    SoundDefOf.Click.PlayOneShotOnCamera();
                    o.action?.Invoke();
                }
                y += rowH + 6f;
            }
            if (now != null && now != hovered) SoundDefOf.Mouseover_Standard.PlayOneShotOnCamera();
            hovered = now;

            Text.Font = GameFont.Tiny; GUI.color = new Color(0.7f, 0.65f, 0.58f, 0.8f);
            Widgets.Label(new Rect(44f, sh - 30f, 600f, 22f), "Age of Migrations  ·  a mod for RimWorld by Ludeon Studios");
            GUI.color = Color.white; Text.Font = GameFont.Small;
        }
    }

    [HarmonyPatch(typeof(MainMenuDrawer), nameof(MainMenuDrawer.MainMenuOnGUI))]
    public static class Patch_MainMenuStyle
    {
        public static bool Prefix()
        {
            if (Current.ProgramState != ProgramState.Entry || !MainMenuStyle.Ready) return true;
            try { MainMenuStyle.Draw(); return false; }
            catch (Exception e) { MainMenuStyle.capturing = false; Log.ErrorOnce("[Age of Migrations] main menu: " + e, 77401); return true; }
        }
    }

    [HarmonyPatch(typeof(UI_BackgroundMain), nameof(UI_BackgroundMain.BackgroundOnGUI))]
    public static class Patch_MenuBackground
    {
        public static bool Prefix()
        {
            if (!MainMenuStyle.Ready) return true;
            MainMenuStyle.Background();
            return false;
        }
    }
}
