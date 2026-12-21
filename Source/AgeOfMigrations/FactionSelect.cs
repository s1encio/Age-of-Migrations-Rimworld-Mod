using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Profile;
using Verse.Sound;

namespace AgeOfMigrations
{
    /// <summary>One playable faction on the campaign screen.</summary>
    public class CampaignEntry
    {
        public string group, scenario, faction, label, description;
        public int difficulty;
        public string[] traits;
        public CampaignEntry(string group, string scenario, string faction, string label, int difficulty, string description, params string[] traits)
        {
            this.group = group; this.scenario = scenario; this.faction = faction; this.label = label;
            this.difficulty = difficulty; this.description = description; this.traits = traits;
        }
    }

    [StaticConstructorOnStartup]
    public static class CampaignTex
    {
        public static readonly Texture2D Bg = ContentFinder<Texture2D>.Get("UI/LR_CampaignBg", false);
        public static readonly Texture2D Frame = ContentFinder<Texture2D>.Get("UI/LR_MinimapFrame", false);
        public static readonly Texture2D Plaque = ContentFinder<Texture2D>.Get("UI/LR_TopBar", false);
        private static readonly Dictionary<string, Texture2D> maps = new Dictionary<string, Texture2D>();
        public static Texture2D Map(string faction)
        {
            string key = faction ?? "All";
            if (!maps.TryGetValue(key, out var t))
            {
                t = ContentFinder<Texture2D>.Get("UI/Campaign/LR_Campaign_" + key, false) ?? ContentFinder<Texture2D>.Get("UI/Campaign/LR_Campaign_All", false);
                maps[key] = t;
            }
            return t;
        }
    }

    /// <summary>
    /// The Total War style start: pick a faction from the peoples of 395, a campaign difficulty, and begin. The world is
    /// generated with the standard settings, the settlement is placed inside the faction's lands, and the game starts.
    /// </summary>
    public class Page_ChooseFaction : Window
    {
        public static bool allowVanilla;

        private static readonly List<CampaignEntry> Entries = new List<CampaignEntry>
        {
            new CampaignEntry("Roman Empires", "LR_ScenarioRomans", "LR_WesternEmpire", "Western Roman Empire", 4,
                "Theodosius is dead and the empire is divided between his sons. In the West the boy Honorius reigns from Ravenna, but Stilicho, " +
                "the half-Vandal general, holds the real power. The frontiers on the Rhine and the Danube are thin, the treasury is strained, " +
                "and the barbarians are already within the gates.",
                "Roman research tree: engineering, law and the legions", "Legionaries, archers and cavalry in Roman arms",
                "Stone towns, city walls and roads", "Franks and Saxons on the Rhine, Vandals and Goths on the Danube"),
            new CampaignEntry("Roman Empires", "LR_ScenarioRomansEast", "LR_EasternEmpire", "Eastern Roman Empire", 2,
                "Arcadius rules from Constantinople, the richest city in the world, behind walls no enemy has ever breached. The East has gold, " +
                "the grain of Egypt and a trained army, but the Goths roam the Balkans, the Huns watch from the steppe, and Persia waits beyond the Euphrates.",
                "Roman research tree: engineering, law and the legions", "Wealthy lands from the Danube to Egypt",
                "Stone towns, city walls and roads", "Goths in the Balkans, Huns beyond the Danube, Persia in the east"),
            new CampaignEntry("Great Migrations", "LR_ScenarioVisigoths", "LR_Visigoths", "Visigoths", 3,
                "Alaric's Goths, settled south of the Danube as federates after their victory at Adrianople, are tired of broken Roman promises. " +
                "They are a people under arms, inside the empire: take land from Rome, or carve a kingdom from its ruins.",
                "Barbarian research tree", "Arian Christian warriors with spatha and rhomphaia",
                "Start deep inside Roman lands", "Every neighbour is the Eastern Empire"),
            new CampaignEntry("Great Migrations", "LR_ScenarioOstrogoths", "LR_Ostrogoths", "Ostrogoths", 4,
                "The Greuthungi Goths north of the Black Sea live under the heel of the Huns, and pay them in blood and tribute. " +
                "Endure, grow strong, and one day break free.",
                "Barbarian research tree", "Gothic spearmen and noble horsemen", "Hemmed in between the Huns and the empire"),
            new CampaignEntry("Great Migrations", "LR_ScenarioBarbarians", "LR_Vandals", "Vandals", 4,
                "The Vandals of the Silesian forests and the upper Tisza are restless. Within a few years they will cross the frozen Rhine; " +
                "within a generation they will rule Africa. Their story starts here.",
                "Barbarian research tree", "Fierce infantry with seax, axe and angon", "Germanic tribes to the west, Huns to the east"),
            new CampaignEntry("Barbarian Kingdoms", "LR_ScenarioFranks", "LR_Franks", "Franks", 3,
                "Franks of the lower Rhine: half Roman federates, half raiders. Their throwing axes are feared on both banks of the river, " +
                "and the rich towns of Gaul lie open before them.",
                "Barbarian research tree", "Throwing axes and angons", "The Western Empire just across the Rhine"),
            new CampaignEntry("Barbarian Kingdoms", "LR_ScenarioSaxons", "LR_Saxons", "Saxons", 3,
                "Saxon sea-raiders of the North Sea coast, who worship the old gods and look across the water to Britain. " +
                "The shores of the empire are poorly guarded.",
                "Barbarian research tree", "Seax, spear and round shield", "Pagan faith of the old gods", "Britain and Gaul across the sea"),
            new CampaignEntry("Nomadic Horde", "LR_ScenarioHuns", "LR_Huns", "Huns", 3,
                "The Huns have driven the Goths before them and now rule the great plain from the Volga to the Danube. " +
                "Their horse archers strike and vanish; every people of Europe fears them.",
                "Barbarian research tree", "Mounted horse archers, with Giddy-Up", "Herds of horses and felt tents",
                "Goths, Romans and Persians all within reach"),
            new CampaignEntry("Eastern Empire", "LR_ScenarioPersians", "LR_Sassanids", "Sasanian Persia", 2,
                "The King of Kings rules Eranshahr from Ctesiphon, the old rival of Rome. Armoured cavalry, war elephants and the sacred fire: " +
                "an ancient empire at the height of its power.",
                "Persian research tree", "Armoured cavalry and war elephants", "Zoroastrian faith and fire temples", "Rome to the west, the steppe to the north"),
            new CampaignEntry("Spectator", "LR_ScenarioFreeman", WorldComponent_Campaign.Spectator, "Spectator", 0,
                "Rule no one and watch the age of migrations unfold. Every people, the two empires and Persia among them, plays its own turns: " +
                "the Goths march, the Huns raid, Rome holds or falls. See every army and every battle; visit any town; let the seasons pass " +
                "one by one, or on their own.",
                "Every people is played by the AI", "You see the whole world", "End Turn, or let the turns go by on their own"),
        };

        private static readonly (string label, string def)[] Difficulties =
        {
            ("Easy", "Easy"), ("Normal", "Medium"), ("Hard", "Rough"), ("Legendary", "Hard"),
        };

        private CampaignEntry selected = Entries[0];
        private int difficulty = 1;
        private Vector2 listScroll, textScroll;

        public Page_ChooseFaction()
        {
            forcePause = true;
            doCloseX = false;
            doCloseButton = false;
            absorbInputAroundWindow = true;
            closeOnClickedOutside = false;
            closeOnAccept = false;
            closeOnCancel = true;
            preventCameraMotion = true;
        }

        public override Vector2 InitialSize => new Vector2(UI.screenWidth, UI.screenHeight);
        protected override float Margin => 0f;

        private static readonly Color Bronze = new Color(0.82f, 0.64f, 0.32f);
        private static readonly Color Ink = new Color(0.08f, 0.06f, 0.05f, 0.82f);

        internal static readonly Dictionary<string, Color> Colors = new Dictionary<string, Color>
        {
            { "LR_WesternEmpire", new Color(0.62f, 0.16f, 0.13f) }, { "LR_EasternEmpire", new Color(0.45f, 0.12f, 0.42f) },
            { "LR_Vandals", new Color(0.16f, 0.55f, 0.55f) }, { "LR_Visigoths", new Color(0.16f, 0.35f, 0.78f) },
            { "LR_Ostrogoths", new Color(0.12f, 0.2f, 0.5f) }, { "LR_Franks", new Color(0.47f, 0.78f, 0.24f) },
            { "LR_Saxons", new Color(0.16f, 0.55f, 0.16f) }, { "LR_Huns", new Color(0.55f, 0.34f, 0.16f) },
            { "LR_Sassanids", new Color(0.95f, 0.8f, 0.18f) },
        };

        internal static Color ColorOf(CampaignEntry e) =>
            e.faction != null && Colors.TryGetValue(e.faction, out var c) ? Color.Lerp(c, Color.white, 0.25f) : new Color(0.85f, 0.8f, 0.7f);

        private static FactionDef Def(CampaignEntry e) =>
            e.faction == WorldComponent_Campaign.Spectator ? null
            : e.faction != null ? DefDatabase<FactionDef>.GetNamedSilentFail(e.faction) : DefDatabase<FactionDef>.GetNamedSilentFail("LR_PlayerFreemen");

        internal static void Panel(Rect r)
        {
            Widgets.DrawBoxSolid(r, Ink);
            GUI.color = Bronze;
            Widgets.DrawBox(r, 2);
            GUI.color = new Color(Bronze.r, Bronze.g, Bronze.b, 0.35f);
            Widgets.DrawBox(r.ContractedBy(4f), 1);
            GUI.color = Color.white;
        }

        // ---- the look of the title screen: the same burning sky, plain Roman lettering, hairlines, an ember mark ----
        private static readonly Color Bone = new Color(0.80f, 0.76f, 0.70f, 0.9f), Lit = new Color(1f, 0.93f, 0.82f),
            Red = new Color(0.72f, 0.30f, 0.22f), Mark = new Color(0.84f, 0.47f, 0.24f), Hair = new Color(0.80f, 0.74f, 0.64f, 0.22f);
        private static readonly Texture2D Band = ContentFinder<Texture2D>.Get("UI/Menu/LR_MenuHoverBand", false);
        private static readonly Texture2D Disc = ContentFinder<Texture2D>.Get("UI/Select/LR_EmblemDisc", false);
        private static readonly Texture2D Ring = ContentFinder<Texture2D>.Get("UI/Select/LR_EmblemRing", false);
        private static readonly Dictionary<string, Texture2D> letters = new Dictionary<string, Texture2D>();

        /// <summary>Baked Cinzel lettering (Textures/UI/Select/T_*), drawn so its capitals are capH tall with their top at y.
        /// align: 0 left of x, 0.5 centred on x, 1 right of x. Falls back to the game font. Returns the width drawn.</summary>
        internal static float Letter(string text, float x, float y, float capH, Color c, float align = 0f, float maxW = 0f)
        {
            string key = System.Text.RegularExpressions.Regex.Replace(text.ToUpperInvariant(), "[^A-Z0-9]+", "_").Trim('_');
            if (!letters.TryGetValue(key, out var tex)) letters[key] = tex = ContentFinder<Texture2D>.Get("UI/Select/T_" + key, false);
            GUI.color = c;
            float w;
            if (tex != null)
            {
                float h = capH * 83f / 59f; w = h * tex.width / tex.height;
                if (maxW > 0f && w > maxW) { float k = maxW / w; y += capH * (1f - k) / 2f; capH *= k; h *= k; w = maxW; }
                GUI.DrawTexture(new Rect(x - w * align, y - capH * 6f / 59f, w, h), tex);
            }
            else
            {
                Text.Font = capH > 16f ? GameFont.Medium : GameFont.Small;
                w = Text.CalcSize(text.ToUpper()).x;
                Widgets.Label(new Rect(x - w * align, y - 4f, w + 4f, capH + 12f), text.ToUpper());
                Text.Font = GameFont.Small;
            }
            GUI.color = Color.white;
            return w;
        }

        private static void Line(float x, float y, float w) => Widgets.DrawBoxSolid(new Rect(x, y, w, 1f), Hair);

        /// <summary>The lit entry of the title screen: a dark band fading to the right, and the ember mark at its left.</summary>
        private static void LitRow(Rect r, bool mark = true)
        {
            if (Band != null) { GUI.color = Color.white; GUI.DrawTexture(r, Band); }
            if (mark) Widgets.DrawBoxSolid(new Rect(r.x, r.y + r.height * 0.25f, 3f, r.height * 0.5f), Mark);
        }

        /// <summary>A plain lettered button; lit on hover.</summary>
        private static bool Link(Rect r, string text, float capH, bool on = false, float align = 0.5f)
        {
            bool over = Mouse.IsOver(r);
            float x = align == 0f ? r.x + 14f : align == 1f ? r.xMax - 14f : r.center.x;
            Letter(text, x, r.center.y - capH / 2f, capH, over || on ? Lit : new Color(Bone.r, Bone.g, Bone.b, 0.7f), align, r.width - 12f);
            if (on) Widgets.DrawBoxSolid(new Rect(r.center.x - 14f, r.yMax - 4f, 28f, 2f), Mark);
            if (Widgets.ButtonInvisible(r)) { SoundDefOf.Click.PlayOneShotOnCamera(); return true; }
            return false;
        }

        public override void DoWindowContents(Rect inRect)
        {
            float sw = inRect.width, sh = inRect.height;
            if (MainMenuStyle.Ready) MainMenuStyle.Background();
            else if (CampaignTex.Bg != null) GUI.DrawTexture(inRect, CampaignTex.Bg, ScaleMode.ScaleAndCrop);
            else Widgets.DrawBoxSolid(inRect, new Color(0.1f, 0.09f, 0.08f));
            // the sky dimmed so the lettering reads, darker still behind the two columns
            Widgets.DrawBoxSolid(inRect, new Color(0f, 0f, 0f, 0.38f));
            if (Band != null && Event.current.type == EventType.Repaint)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.9f);
                GUI.DrawTexture(new Rect(0f, 0f, sw * 0.42f, sh), Band);
                GUI.DrawTextureWithTexCoords(new Rect(sw * 0.58f, 0f, sw * 0.42f, sh), Band, new Rect(1f, 0f, -1f, 1f));
                GUI.color = Color.white;
            }

            float pad = Mathf.Max(36f, sw * 0.028f);
            // the title, set like the one on the title screen
            float tw = Letter("Choose your faction", pad, pad, 30f, Lit);
            Line(pad, pad + 48f, tw);
            Letter("Anno Domini 395", pad + 2f, pad + 62f, 11f, Red);

            float top = pad + 110f, bottom = sh - pad;
            var left = new Rect(pad, top, 330f, bottom - top);
            float rw = Mathf.Clamp(sw * 0.22f, 360f, 440f);
            var right = new Rect(sw - pad - rw, pad, rw, sh - 2f * pad);
            var center = new Rect(left.xMax + 40f, top, right.x - left.xMax - 80f, bottom - top);
            DoList(left);
            DoMap(center);
            DoDetails(right);
            Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small; GUI.color = Color.white;
        }

        private void DoList(Rect r)
        {
            const float head = 44f, rowH = 40f;
            float h = 0f;
            string g = null;
            foreach (var e in Entries) { if (e.group != g) { h += head; g = e.group; } h += rowH; }
            var view = new Rect(0f, 0f, r.width - (h > r.height ? 16f : 0f), h);
            Widgets.BeginScrollView(r, ref listScroll, view);
            float y = 0f; g = null;
            foreach (var e in Entries)
            {
                if (e.group != g)
                {
                    g = e.group;
                    Letter(g, 2f, y + 18f, 10f, Red);
                    Line(0f, y + 36f, view.width * 0.8f);
                    y += head;
                }
                var row = new Rect(0f, y, view.width, rowH);
                bool over = Mouse.IsOver(row), on = e == selected;
                if (on) LitRow(row);
                var fd = Def(e);
                float x = row.x + 16f + (on ? 4f : 0f);
                if (fd != null)
                {
                    var c = ColorOf(e); c.a = on || over ? 1f : 0.75f;
                    GUI.color = c;
                    GUI.DrawTexture(new Rect(x - 1f, row.y + 6f, 28f, 28f), fd.FactionIcon, ScaleMode.ScaleToFit);
                    GUI.color = Color.white;
                }
                Letter(e.label, x + 36f, row.center.y - 6.5f, 13f, on ? Lit : over ? new Color(0.95f, 0.9f, 0.82f) : Bone);
                if (Widgets.ButtonInvisible(row) && !on) { selected = e; SoundDefOf.Tick_High.PlayOneShotOnCamera(); }
                y += rowH;
            }
            Widgets.EndScrollView();
        }

        private void DoMap(Rect r)
        {
            var map = CampaignTex.Map(selected.faction);
            float aspect = map != null ? (float)map.width / map.height : 1100f / 640f;
            float w = r.width, h = w / aspect;
            if (h > r.height * 0.68f) { h = r.height * 0.68f; w = h * aspect; }
            var mr = new Rect(r.x + (r.width - w) / 2f, r.y, w, h);
            // a plain print on the dark: a soft shadow and a hairline edge
            for (int i = 1; i <= 4; i++) Widgets.DrawBoxSolid(mr.ExpandedBy(i * 3f), new Color(0f, 0f, 0f, 0.12f));
            if (map != null) GUI.DrawTexture(mr, map);
            GUI.color = new Color(0.85f, 0.78f, 0.66f, 0.35f); Widgets.DrawBox(mr.ExpandedBy(6f), 1); GUI.color = Color.white;

            var tr = new Rect(mr.x, mr.yMax + 34f, mr.width, r.yMax - mr.yMax - 34f);
            Text.Font = GameFont.Small;
            float th = Text.CalcHeight(selected.description, tr.width - 16f);
            var view = new Rect(0f, 0f, tr.width - 16f, th);
            Widgets.BeginScrollView(tr, ref textScroll, view);
            GUI.color = new Color(0.88f, 0.84f, 0.77f);
            Widgets.Label(view, selected.description);
            GUI.color = Color.white;
            Widgets.EndScrollView();
        }

        private void DoDetails(Rect r)
        {
            float cx = r.center.x, y = r.y + 10f;
            var fd = Def(selected);
            if (fd != null)
            {
                // the emblem on a medallion: a dark disc, a fine beaded ring in the people's colour, and a slow glow
                var med = new Rect(cx - 86f, y - 6f, 172f, 172f);
                var col = ColorOf(selected);
                if (Disc != null) GUI.DrawTexture(med.ExpandedBy(18f), Disc);
                if (Ring != null) { GUI.color = new Color(col.r, col.g, col.b, 0.8f); GUI.DrawTexture(med, Ring); }
                float glow = 0.18f + 0.08f * Mathf.Sin(Time.realtimeSinceStartup * 1.3f);
                GUI.color = new Color(col.r, col.g, col.b, glow);
                GUI.DrawTexture(med.ContractedBy(30f).ExpandedBy(6f), fd.FactionIcon, ScaleMode.ScaleToFit);
                GUI.color = col;
                GUI.DrawTexture(med.ContractedBy(34f), fd.FactionIcon, ScaleMode.ScaleToFit);
                GUI.color = Color.white;
            }
            y += 186f;
            Letter(selected.label, cx, y, 21f, Lit, 0.5f);
            y += 38f;
            Letter(selected.group, cx, y, 10f, Red, 0.5f);
            y += 28f;
            if (selected.difficulty > 0)
            {
                string stars = new string('★', selected.difficulty) + new string('☆', 5 - selected.difficulty);
                Text.Font = GameFont.Small; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = new Color(0.86f, 0.7f, 0.45f);
                Widgets.Label(new Rect(r.x, y, r.width, 24f), stars);
                GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
                y += 30f;
            }
            Line(r.x + r.width * 0.15f, y, r.width * 0.7f);
            y += 18f;
            Text.Font = GameFont.Small; GUI.color = new Color(0.86f, 0.82f, 0.75f);
            foreach (string t in selected.traits)
            {
                float th = Text.CalcHeight(t, r.width - 22f);
                Widgets.DrawBoxSolid(new Rect(r.x + 4f, y + 8f, 4f, 4f), Mark);
                Widgets.Label(new Rect(r.x + 20f, y, r.width - 22f, th), t);
                y += th + 6f;
            }
            GUI.color = Color.white;

            // campaign difficulty and the way on
            float by = r.yMax - 220f;
            Line(r.x, by, r.width);
            Letter("Campaign difficulty", cx, by + 22f, 9f, Red, 0.5f);
            float bw = r.width / Difficulties.Length;
            for (int i = 0; i < Difficulties.Length; i++)
                if (Link(new Rect(r.x + i * bw, by + 44f, bw, 36f), Difficulties[i].label, 11f, i == difficulty)) difficulty = i;

            var begin = new Rect(r.x, by + 100f, r.width, 54f);
            bool ob = Mouse.IsOver(begin);
            if (ob) LitRow(begin);
            GUI.color = new Color(0.85f, 0.78f, 0.66f, ob ? 0.6f : 0.35f); Widgets.DrawBox(begin, 1); GUI.color = Color.white;
            Letter("Begin the campaign", begin.center.x, begin.center.y - 8f, 16f, ob ? Lit : new Color(0.95f, 0.9f, 0.82f), 0.5f);
            if (Widgets.ButtonInvisible(begin)) { SoundDefOf.Click.PlayOneShotOnCamera(); StartCampaign(); }

            float lw = r.width / 3f, ly = by + 172f;
            if (Link(new Rect(r.x, ly, lw, 36f), "Back", 10f)) Close();
            if (Link(new Rect(r.x + lw, ly, lw, 36f), "Custom battle", 10f))
            {
                Close();
                Find.WindowStack.Add(new Page_CustomBattle());
            }
            if (Link(new Rect(r.x + 2f * lw, ly, lw, 36f), "Custom game", 10f))
            {
                Close();
                allowVanilla = true;
                Find.WindowStack.Add(new Page_SelectScenario());
            }
        }

        private void StartCampaign()
        {
            var scenDef = DefDatabase<ScenarioDef>.GetNamedSilentFail(selected.scenario);
            if (scenDef == null) { Messages.Message("Scenario not found: " + selected.scenario, MessageTypeDefOf.RejectInput, false); return; }
            var entry = selected;
            var diff = DefDatabase<DifficultyDef>.GetNamedSilentFail(Difficulties[difficulty].def) ?? DefDatabase<DifficultyDef>.AllDefs.First();
            Close();
            try
            {
                Current.Game = new Game();
                Current.Game.InitData = new GameInitData();
                Current.Game.Scenario = scenDef.scenario.CopyForEditing();
                Current.Game.Scenario.PreConfigure();
                Current.Game.storyteller = new Storyteller(StorytellerDefOf.Cassandra, diff);

                // the standard world settings, as the world page would have them
                var wp = new Page_CreateWorldParams();
                wp.Reset();
                var t = Traverse.Create(wp);
                float coverage = t.Field("planetCoverage").GetValue<float>();
                string seed = GenText.RandomSeedString();
                var rain = t.Field("rainfall").GetValue<OverallRainfall>();
                var temp = t.Field("temperature").GetValue<OverallTemperature>();
                var pop = t.Field("population").GetValue<OverallPopulation>();
                var lm = t.Field("landmarkDensity").GetValue<LandmarkDensity>();
                var factions = t.Field("factions").GetValue<List<FactionDef>>();
                float pollution = wp.pollution;

                LongEventHandler.QueueLongEvent(delegate
                {
                    AccessTools.Method(typeof(GameInitData), "ResetWorldRelatedMapInitData")?.Invoke(Find.GameInitData, null);
                    Current.Game.World = WorldGenerator.GenerateWorld(coverage, seed, rain, temp, pop, lm, factions, pollution);
                    LongEventHandler.ExecuteWhenFinished(delegate
                    {
                        try
                        {
                            Find.World.renderer.RegenerateAllLayersNow();
                            MemoryUtility.UnloadUnusedUnityAssets();
                            FinishSetup(entry);
                        }
                        catch (Exception e) { Log.Error("[Age of Migrations] starting the campaign failed: " + e); GenScene.GoToMainMenu(); }
                    });
                }, "GeneratingWorld", true, null);
            }
            catch (Exception e) { Log.Error("[Age of Migrations] starting the campaign failed: " + e); }
        }

        /// <summary>After the world exists: settlement site, faith, colonists, then the map.</summary>
        private static void FinishSetup(CampaignEntry entry)
        {
            var init = Find.GameInitData;
            init.startingTile = TileFinder.RandomStartingTile();
            // ruling a faction: the game still needs a first map to start; it is a small one, cleared away at once
            WorldComponent_Campaign.pendingFaction = entry.faction;
            if (entry.faction != null) init.mapSize = 75;   // inside the faction's lands (Patch_RandomStartInOwnLands)

            if (ModsConfig.IdeologyActive && Faction.OfPlayer?.ideos != null)
            {
                Ideo ideo = null;
                var people = entry.faction != null ? Find.FactionManager.AllFactions.FirstOrDefault(f => f.def.defName == entry.faction) : null;
                ideo = people?.ideos?.PrimaryIdeo;
                if (ideo == null)   // freemen: the faith of the land they live in
                    ideo = Find.FactionManager.AllFactions.FirstOrDefault(f => f.def.defName == "LR_WesternEmpire")?.ideos?.PrimaryIdeo
                           ?? Find.IdeoManager.IdeosListForReading.FirstOrDefault();
                if (ideo != null) Faction.OfPlayer.ideos.SetPrimary(ideo);
            }
            var pawns = Traverse.Create(init).Field("startingAndOptionalPawns").GetValue<List<Pawn>>();
            if (ModsConfig.IdeologyActive || pawns.NullOrEmpty())
                Find.Scenario.PostIdeoChosen();
            PageUtility.InitGameStart();
        }
    }

    /// <summary>"New colony" opens the faction screen instead of the scenario list (unless "Custom game" was chosen there).</summary>
    [HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
    public static class Patch_NewColonyFactionScreen
    {
        public static bool Prefix(ref Window window)
        {
            if (!(window is Page_SelectScenario) || Current.ProgramState != ProgramState.Entry) return true;
            if (Page_ChooseFaction.allowVanilla) { Page_ChooseFaction.allowVanilla = false; return true; }
            if (!(AoMMod.Settings?.factionScreen ?? true)) return true;
            window = new Page_ChooseFaction();
            return true;
        }
    }
}
