using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace AgeOfMigrations
{
    // ------------------------------------------------------------------ the lands of each people

    /// <summary>
    /// Every land tile belongs to the faction of the nearest settlement (town, fort or camp) within reach.
    /// Recomputed when the settlements of the world change.
    /// </summary>
    public static class Territory
    {
        public const float ReachInTiles = 11f;
        private static World world;
        private static int signature;
        private static Faction[] owner = new Faction[0];

        private static int Signature()
        {
            unchecked
            {
                int h = 17;
                foreach (var s in Find.WorldObjects.Settlements)
                    if (Counts(s)) h = h * 31 + s.Tile.tileId * 7 + s.Faction.loadID;
                return h;
            }
        }

        private static bool Counts(Settlement s)
        {
            if (s?.Faction == null || s.Faction.IsPlayer || s.Faction.Hidden || !s.Tile.Valid || s.Tile.Layer == null || !s.Tile.Layer.IsRootSurface) return false;
            // in the campaign, the camps of migrating peoples claim no land: only towns they have taken do
            if (WorldComponent_Campaign.Active && WorldComponent_Campaign.Nomads.Contains(s.Faction.def.defName)
                && !GameComponent_RomanCapitals.IsCapital(s, out _) && SettlementKinds.TryGet(s, out bool camp, out _) && camp) return false;
            return true;
        }

        private static int[] seatOf = new int[0];
        private static List<Settlement> seatList = new List<Settlement>();

        /// <summary>The settlement whose region a tile belongs to.</summary>
        public static Settlement SeatOf(int tileId)
        {
            Owners();
            return tileId >= 0 && tileId < seatOf.Length && seatOf[tileId] >= 0 && seatOf[tileId] < seatList.Count ? seatList[seatOf[tileId]] : null;
        }

        /// <summary>Checks for captured or lost settlements and repaints the map when the lands changed.
        /// (The campaign keeps game time paused, so this cannot wait for a tick.)</summary>
        public static void RefreshIfChanged()
        {
            if (Find.World == null || Find.WorldGrid == null) return;
            if (world == Find.World && Signature() == signature) return;
            Owners();
            Find.WorldGrid.Surface?.SetDirty<WorldDrawLayer_Borders>();
        }

        public static Faction[] Owners()
        {
            if (Find.World == null || Find.WorldGrid == null) return owner;
            int sig = Signature();
            if (world == Find.World && sig == signature && owner.Length == Find.WorldGrid.Surface.TilesCount) return owner;
            world = Find.World; signature = sig;
            Recompute();
            return owner;
        }

        public static void Invalidate() => world = null;

        /// <summary>
        /// Every settlement owns a region: the land closest to it, measured over land (so regions do not leap across the sea).
        /// All land is shared out this way, so every people's country is painted whole and without gaps.
        /// Islands without a settlement go to the nearest one across the water.
        /// </summary>
        private static void Recompute()
        {
            var layer = Find.WorldGrid.Surface;
            int n = layer.TilesCount;
            owner = new Faction[n];
            seatOf = new int[n];
            var dist = new int[n];
            for (int i = 0; i < n; i++) { seatOf[i] = -1; dist[i] = int.MaxValue; }
            seatList = Find.WorldObjects.Settlements.Where(Counts).ToList();
            if (seatList.Count == 0) return;
            var q = new Queue<int>();
            for (int k = 0; k < seatList.Count; k++)
            {
                int t = seatList[k].Tile.tileId;
                if (t < 0 || t >= n || seatOf[t] >= 0) continue;
                seatOf[t] = k; dist[t] = 0; q.Enqueue(t);
            }
            var nb = new List<PlanetTile>();
            const int MaxSteps = 45;
            while (q.Count > 0)
            {
                int cur = q.Dequeue();
                if (dist[cur] >= MaxSteps) continue;
                layer.GetTileNeighbors(cur, nb);
                foreach (var x in nb)
                {
                    int id = x.tileId;
                    if (id < 0 || id >= n || dist[id] != int.MaxValue) continue;
                    var tile = layer[id];
                    if (tile == null || tile.WaterCovered) continue;
                    dist[id] = dist[cur] + 1; seatOf[id] = seatOf[cur]; q.Enqueue(id);
                }
            }
            // land the flood did not reach (islands, far shores): the nearest settlement in a straight line, within reach
            var seats = seatList.Select(s => layer.GetTileCenter(s.Tile)).ToList();
            float reach = ReachInTiles * layer.AverageTileSize, reach2 = reach * reach;
            for (int i = 0; i < n; i++)
            {
                if (seatOf[i] >= 0) continue;
                var tile = layer[i];
                if (tile == null || tile.WaterCovered) continue;
                var c = layer.GetTileCenter(i);
                float best = reach2; int bi = -1;
                for (int k = 0; k < seats.Count; k++) { float d = (seats[k] - c).sqrMagnitude; if (d < best) { best = d; bi = k; } }
                seatOf[i] = bi;
            }
            for (int i = 0; i < n; i++) owner[i] = seatOf[i] >= 0 ? seatList[seatOf[i]].Faction : null;
        }

        public static Faction OwnerOf(PlanetTile tile)
        {
            if (!tile.Valid || tile.Layer == null || !tile.Layer.IsRootSurface) return null;
            var o = Owners();
            return tile.tileId >= 0 && tile.tileId < o.Length ? o[tile.tileId] : null;
        }

        public static bool HasLands(FactionDef people) => people != null && Owners().Any(f => f != null && f.def == people);
    }

    /// <summary>Coloured lands and a border band along their edge, drawn over the planet surface.</summary>
    public class WorldDrawLayer_Borders : WorldDrawLayer
    {
        private static readonly Dictionary<Color, Material> Mats = new Dictionary<Color, Material>();
        private readonly List<Vector3> verts = new List<Vector3>();
        private readonly List<Vector3> nverts = new List<Vector3>();
        private readonly List<PlanetTile> neighbors = new List<PlanetTile>();

        public override bool Visible => base.Visible && (AoMMod.Settings?.showBorders ?? true);

        private static Material Mat(Color c)
        {
            if (!Mats.TryGetValue(c, out var m))
            {
                m = SolidColorMaterials.NewSolidColorMaterial(c, ShaderDatabase.WorldOverlayTransparentLit);
                m.renderQueue = WorldMaterials.DebugTileRenderQueue + 5;
                Mats[c] = m;
            }
            return m;
        }

        private static Vector3 Lift(Vector3 v, Vector3 origin, float h) => v + (v - origin).normalized * h;

        public override IEnumerable Regenerate()
        {
            foreach (object o in base.Regenerate()) yield return o;
            if (planetLayer == null || !planetLayer.IsRootSurface) yield break;
            Faction[] owners;
            try { owners = Territory.Owners(); }
            catch (Exception e) { Log.ErrorOnce("[Age of Migrations] borders: " + e, 81233); yield break; }
            var origin = planetLayer.Origin;
            int n = Math.Min(owners.Length, planetLayer.TilesCount);
            for (int i = 0; i < n; i++)
            {
                var f = owners[i];
                if (f == null) continue;
                var col = f.Color;
                var fill = GetSubMesh(Mat(new Color(col.r, col.g, col.b, WorldComponent_Campaign.Active ? 0.34f : 0.16f)));
                var line = GetSubMesh(Mat(new Color(col.r, col.g, col.b, 0.85f)));
                planetLayer.GetTileVertices(i, verts);
                if (verts.Count < 3) continue;
                var center = planetLayer.GetTileCenter(i);
                // fill
                int b0 = fill.verts.Count;
                for (int k = 0; k < verts.Count; k++) fill.verts.Add(Lift(verts[k], origin, 0.06f));
                for (int k = 1; k < verts.Count - 1; k++)
                {
                    fill.tris.Add(b0); fill.tris.Add(b0 + k + 1); fill.tris.Add(b0 + k);
                    fill.tris.Add(b0); fill.tris.Add(b0 + k); fill.tris.Add(b0 + k + 1);
                }
                // border band on every edge that faces another owner (or the sea, or no one)
                planetLayer.GetTileNeighbors(i, neighbors);
                string myProv = WorldComponent_Campaign.Active ? Provinces.Of(Territory.SeatOf(i)) : null;
                foreach (var nb in neighbors)
                {
                    if (nb.tileId >= 0 && nb.tileId < owners.Length && owners[nb.tileId] == f)
                    {
                        // inside one people's lands: a dark line where one province meets the next, a faint one between cities
                        if (myProv == null || nb.tileId < i) continue;
                        var otherSeat = Territory.SeatOf(nb.tileId);
                        if (otherSeat == null || otherSeat == Territory.SeatOf(i)) continue;
                        var otherProv = Provinces.Of(otherSeat);
                        bool provEdge = otherProv != null && otherProv != myProv;
                        planetLayer.GetTileVertices(nb.tileId, nverts);
                        Vector3? pa = null, pb = null;
                        foreach (var v in verts)
                            if (nverts.Any(w => (w - v).sqrMagnitude < 1e-4f)) { if (pa == null) pa = v; else { pb = v; break; } }
                        if (pa == null || pb == null) continue;
                        var pl = GetSubMesh(Mat(provEdge ? new Color(0.08f, 0.06f, 0.05f, 0.7f) : new Color(0.1f, 0.08f, 0.06f, 0.25f)));
                        var mid = (pa.Value + pb.Value) / 2f;
                        var off = (center - mid) * (provEdge ? 0.1f : 0.04f);
                        int q = pl.verts.Count;
                        pl.verts.Add(Lift(pa.Value + off, origin, 0.075f)); pl.verts.Add(Lift(pb.Value + off, origin, 0.075f));
                        pl.verts.Add(Lift(pb.Value - off, origin, 0.075f)); pl.verts.Add(Lift(pa.Value - off, origin, 0.075f));
                        pl.tris.Add(q); pl.tris.Add(q + 2); pl.tris.Add(q + 1); pl.tris.Add(q); pl.tris.Add(q + 3); pl.tris.Add(q + 2);
                        pl.tris.Add(q); pl.tris.Add(q + 1); pl.tris.Add(q + 2); pl.tris.Add(q); pl.tris.Add(q + 2); pl.tris.Add(q + 3);
                        continue;
                    }
                    planetLayer.GetTileVertices(nb.tileId, nverts);
                    Vector3? a = null, b = null;
                    foreach (var v in verts)
                        if (nverts.Any(w => (w - v).sqrMagnitude < 1e-4f)) { if (a == null) a = v; else { b = v; break; } }
                    if (a == null || b == null) continue;
                    var ai = Vector3.Lerp(a.Value, center, 0.22f);
                    var bi = Vector3.Lerp(b.Value, center, 0.22f);
                    int l0 = line.verts.Count;
                    line.verts.Add(Lift(a.Value, origin, 0.07f)); line.verts.Add(Lift(b.Value, origin, 0.07f));
                    line.verts.Add(Lift(bi, origin, 0.07f)); line.verts.Add(Lift(ai, origin, 0.07f));
                    line.tris.Add(l0); line.tris.Add(l0 + 2); line.tris.Add(l0 + 1);
                    line.tris.Add(l0); line.tris.Add(l0 + 3); line.tris.Add(l0 + 2);
                    line.tris.Add(l0); line.tris.Add(l0 + 1); line.tris.Add(l0 + 2);
                    line.tris.Add(l0); line.tris.Add(l0 + 2); line.tris.Add(l0 + 3);
                }
                if (i % 4000 == 0) yield return null;
            }
            FinalizeMesh(MeshParts.All);
        }
    }

    /// <summary>Redraws the borders when settlements are founded or destroyed; keeps an aligned player with their people.</summary>
    public class WorldComponent_Peoples : WorldComponent
    {
        private int lastSignature;
        public WorldComponent_Peoples(World world) : base(world) { }

        public override void WorldComponentTick()
        {
            if (Find.TickManager.TicksGame % 2000 != 0) return;
            try
            {
                int sig = Find.WorldObjects.Settlements.Count;
                if (sig != lastSignature)
                {
                    lastSignature = sig;
                    Territory.Invalidate();
                    Find.WorldGrid?.Surface?.SetDirty<WorldDrawLayer_Borders>();
                }
                if (Find.TickManager.TicksGame % 60000 == 0) ScenPart_People.Current?.KeepFaith();
            }
            catch (Exception e) { Log.ErrorOnce("[Age of Migrations] peoples: " + e, 81234); }
        }
    }

    // ------------------------------------------------------------------ scenarios: which people the player belongs to

    public class ScenPart_People : ScenPart
    {
        public FactionDef people;
        public bool ruleCity;

        // chosen on the start-site page: the city the player takes over
        public static string pendingCityName;
        public static string pendingLayout;

        public static ScenPart_People Current => Find.Scenario?.AllParts.OfType<ScenPart_People>().FirstOrDefault(p => p.people != null);

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Defs.Look(ref people, "people");
            Scribe_Values.Look(ref ruleCity, "ruleCity", false);
        }

        public override string Summary(Scenario scen) =>
            people == null ? null
            : ruleCity ? $"You rule one of the cities of the {people.label}: choose it on the world map. Your people are your allies."
            : $"You belong to the {people.label} and begin within their lands.";

        public override void PostMapGenerate(Map map)
        {
            base.PostMapGenerate(map);
            if (ruleCity && Find.TickManager.TicksGame < 5)
                CityStart.Build(map, people, pendingLayout);
        }

        public IEnumerable<Faction> Factions =>
            Find.FactionManager.AllFactions.Where(f => f.def == people && !f.IsPlayer && !f.defeated);

        public override void PostGameStart()
        {
            base.PostGameStart();
            try
            {
                var me = Faction.OfPlayer;
                var own = Factions.ToList();
                if (own.Count == 0) return;
                // the player shares the friends and foes of their people
                foreach (var other in Find.FactionManager.AllFactions)
                {
                    if (other == me || other.Hidden || other.def.permanentEnemy || own.Contains(other)) continue;
                    int target = own[0].GoodwillWith(other);
                    int delta = target - me.GoodwillWith(other);
                    if (delta != 0) me.TryAffectGoodwillWith(other, delta, false, false);
                }
                foreach (var f in own) me.TryAffectGoodwillWith(f, 200, false, false);
                if (ruleCity && !pendingCityName.NullOrEmpty() && Find.AnyPlayerHomeMap?.Parent is Settlement home)
                    home.Name = pendingCityName;
            }
            catch (Exception e) { Log.Error("[Age of Migrations] aligning the player with their people failed: " + e); }
        }

        /// <summary>Daily: the bond with your own people does not fade on its own.</summary>
        public void KeepFaith()
        {
            var me = Faction.OfPlayer;
            foreach (var f in Factions)
                if (!f.HostileTo(me) && f.GoodwillWith(me) < 90) me.TryAffectGoodwillWith(f, 5, false, false);
        }
    }

    [HarmonyPatch(typeof(Page_SelectStartingSite), "CanDoNext")]
    public static class Patch_StartInOwnLands
    {
        public static bool Prefix(ref bool __result)
        {
            try
            {
                var part = ScenPart_People.Current;
                if (part == null) return true;
                var tile = Find.WorldSelector.SelectedTile;
                if (part.ruleCity)
                {
                    var city = tile.Valid ? Find.WorldObjects.Settlements.FirstOrDefault(x => x.Tile.tileId == tile.tileId && x.Tile.Layer == tile.Layer) : null;
                    if (city == null || !CityStart.IsCityOf(city, part.people))
                    {
                        if (!CityStart.CitiesOf(part.people).Any()) return true;   // the people has no city left: settle anywhere
                        Messages.Message($"Choose one of the cities of the {part.people.label} on the map: you will rule it.", MessageTypeDefOf.RejectInput, false);
                        __result = false;
                        return false;
                    }
                    ScenPart_People.pendingCityName = city.Name;
                    ScenPart_People.pendingLayout = CityStart.LayoutFor(city);
                    city.Destroy();                      // the player takes it over: their own colony is founded on its site
                    Territory.Invalidate();
                    return true;
                }
                if (!Territory.HasLands(part.people)) return true;
                if (!tile.Valid) return true;
                if (Territory.OwnerOf(tile)?.def == part.people) return true;
                Messages.Message($"You belong to the {part.people.label}: choose a site inside their borders on the map.", MessageTypeDefOf.RejectInput, false);
                __result = false;
                return false;
            }
            catch (Exception e) { Log.ErrorOnce("[Age of Migrations] start site check: " + e, 81235); return true; }
        }
    }

    [HarmonyPatch(typeof(TileFinder), nameof(TileFinder.RandomStartingTile))]
    public static class Patch_RandomStartInOwnLands
    {
        public static void Postfix(ref PlanetTile __result)
        {
            try
            {
                var part = ScenPart_People.Current;
                if (part == null) return;
                if (part.ruleCity)
                {
                    var cities = CityStart.CitiesOf(part.people).ToList();
                    var capital = cities.FirstOrDefault(c => GameComponent_RomanCapitals.IsCapital(c, out _));
                    if (capital != null) { __result = capital.Tile; return; }
                    if (cities.Count > 0) { __result = cities.RandomElement().Tile; return; }
                }
                var owners = Territory.Owners();
                var layer = Find.WorldGrid.Surface;
                var lands = Enumerable.Range(0, owners.Length).Where(i => owners[i] != null && owners[i].def == part.people).ToList();
                if (lands.Count == 0) return;
                lands.Shuffle();
                foreach (int i in lands.Take(400))
                {
                    var t = new PlanetTile(i, layer);
                    if (TileFinder.IsValidTileForNewSettlement(t)) { __result = t; return; }
                }
            }
            catch (Exception e) { Log.ErrorOnce("[Age of Migrations] random start site: " + e, 81236); }
        }
    }

    // ------------------------------------------------------------------ starting as the ruler of a city

    public static class CityStart
    {
        private static readonly Dictionary<string, string> Prefix = new Dictionary<string, string>
        {
            { "LR_WesternEmpire", "West" }, { "LR_EasternEmpire", "East" }, { "LR_Sassanids", "Persian" },
            { "LR_Vandals", "Vandal" }, { "LR_Visigoths", "Goth" }, { "LR_Ostrogoths", "Ostro" },
            { "LR_Franks", "Frank" }, { "LR_Saxons", "Saxon" }, { "LR_Huns", "Hun" },
        };

        public static bool IsCityOf(Settlement s, FactionDef people)
        {
            if (s?.Faction == null || s.Faction.def != people) return false;
            GameComponent_RomanCapitals.Instance?.AssignCapitals();
            if (GameComponent_RomanCapitals.IsCapital(s, out _)) return true;
            return !SettlementKinds.TryGet(s, out bool camp, out _) || !camp;
        }

        public static IEnumerable<Settlement> CitiesOf(FactionDef people)
        {
            GameComponent_RomanCapitals.Instance?.AssignCapitals();   // capitals are normally picked when the game starts
            return Find.WorldObjects.Settlements.Where(s => IsCityOf(s, people)).ToList();
        }

        public static string LayoutFor(Settlement s)
        {
            if (GameComponent_RomanCapitals.IsCapital(s, out string side)) return $"LR_{side}_Capital";
            return GenericLayout(s.Faction.def);
        }

        public static string GenericLayout(FactionDef people)
        {
            if (people == null || !Prefix.TryGetValue(people.defName, out string p)) return null;
            bool town = p == "West" || p == "East" || p == "Persian";
            return $"LR_{p}_{(town ? "Oppidum" : "Village")}_{Rand.RangeInclusive(1, 3)}";
        }

        /// <summary>Builds the city on the player's starting map, owned by the player. Its NPC inhabitants are removed;
        /// the scenario's colonists are its new rulers. Uses VEF's structure generator through reflection.</summary>
        public static void Build(Map map, FactionDef people, string layoutName)
        {
            try
            {
                layoutName = layoutName ?? GenericLayout(people);
                var layoutType = AccessTools.TypeByName("KCSG.StructureLayoutDef");
                if (layoutType == null || layoutName == null) return;
                var layout = GenDefDatabase.GetDefSilentFail(layoutType, layoutName, false);
                if (layout == null) { Log.Warning("[Age of Migrations] city layout not found: " + layoutName); return; }
                var sizes = Traverse.Create(layout).Field("sizes").GetValue<IntVec2>();
                var rect = CellRect.CenteredOn(map.Center, sizes.x, sizes.z).ClipInsideMap(map);

                // keep the colonists and their animals out of the way while the city is built
                var ours = map.mapPawns.AllPawnsSpawned.Where(p => p.Faction == Faction.OfPlayer).ToList();
                foreach (var p in ours) p.DeSpawn();
                var before = new HashSet<Pawn>(map.mapPawns.AllPawnsSpawned);

                AccessTools.Method("KCSG.GenOption:GetAllMineableIn")?.Invoke(null, new object[] { rect, map });
                AccessTools.Method(AccessTools.TypeByName("KCSG.LayoutUtils"), "CleanRect", new[] { layoutType, typeof(Map), typeof(CellRect), typeof(bool) })
                    ?.Invoke(null, new object[] { layout, map, rect, false });
                AccessTools.Method(AccessTools.TypeByName("KCSG.LayoutUtils"), "Generate", new[] { layoutType, typeof(CellRect), typeof(Map), typeof(Faction), typeof(bool) })
                    ?.Invoke(null, new object[] { layout, rect, map, Faction.OfPlayer, false });

                // the layout's townsfolk and guards were placeholders for an NPC town
                foreach (var p in map.mapPawns.AllPawnsSpawned.ToList())
                    if (!before.Contains(p) && p.RaceProps.Humanlike) p.Destroy();
                foreach (var p in map.mapPawns.AllPawnsSpawned.Where(p => !before.Contains(p) && p.RaceProps.Animal).ToList())
                    if (p.Faction != Faction.OfPlayer) p.SetFaction(Faction.OfPlayer);
                // everything in the city is yours
                foreach (var c in rect)
                    foreach (var t in c.GetThingList(map).ToList())
                        if (t.def.category == ThingCategory.Item) t.SetForbidden(false, false);

                // the rulers arrive in the heart of their city
                foreach (var p in ours)
                {
                    if (!CellFinder.TryFindRandomCellNear(map.Center, map, 14, c => c.Standable(map) && c.GetRoom(map)?.PsychologicallyOutdoors != false, out IntVec3 cell)
                        && !CellFinder.TryFindRandomCellNear(map.Center, map, 40, c => c.Standable(map), out cell))
                        cell = CellFinder.RandomClosewalkCellNear(map.Center, map, 50);
                    GenSpawn.Spawn(p, cell, map);
                }
                FloodFillerFog.DebugRefogMap(map);
                Log.Message($"[Age of Migrations] built the player's city from {layoutName}.");
            }
            catch (Exception e) { Log.Error("[Age of Migrations] building the starting city failed: " + e); }
        }
    }

    // ------------------------------------------------------------------ barbarian and Hun raids

    public class RaidPeoples : DefModExtension
    {
        public List<FactionDef> peoples = new List<FactionDef>();
    }

    /// <summary>A raid by one of the listed peoples that is at war with you.</summary>
    public class IncidentWorker_PeopleRaid : IncidentWorker_RaidEnemy
    {
        private IEnumerable<Faction> Candidates(IncidentParms parms)
        {
            var ext = def.GetModExtension<RaidPeoples>();
            if (ext == null) return Enumerable.Empty<Faction>();
            return Find.FactionManager.AllFactions.Where(f => ext.peoples.Contains(f.def) && !f.defeated && !f.IsPlayer &&
                                                              f.HostileTo(Faction.OfPlayer) && FactionCanBeGroupSource(f, parms));
        }

        protected override bool CanFireNowSub(IncidentParms parms) => base.CanFireNowSub(parms) && Candidates(parms).Any();

        protected override bool TryResolveRaidFaction(IncidentParms parms)
        {
            var ext = def.GetModExtension<RaidPeoples>();
            if (parms.faction != null && ext != null && ext.peoples.Contains(parms.faction.def)) return true;
            if (!Candidates(parms).TryRandomElement(out var f)) return false;
            parms.faction = f;
            return true;
        }

        protected override string GetLetterLabel(IncidentParms parms) =>
            def.letterLabel.NullOrEmpty() ? base.GetLetterLabel(parms) : def.letterLabel;

        protected override string GetLetterText(IncidentParms parms, List<Pawn> pawns)
        {
            string b = base.GetLetterText(parms, pawns);
            if (def.letterText.NullOrEmpty() || parms.faction == null) return b;
            return def.letterText.Replace("{FACTION}", parms.faction.Name) + "\n\n" + b;
        }
    }

    // ------------------------------------------------------------------ Realism: no Anomaly, no insect hives, no ancient shrines

    [HarmonyPatch(typeof(Difficulty), nameof(Difficulty.AnomalyPlaystyleDef), MethodType.Getter)]
    public static class Patch_NoAnomaly
    {
        private static AnomalyPlaystyleDef disabled;

        public static void Postfix(ref AnomalyPlaystyleDef __result)
        {
            if (!(AoMMod.Settings?.removeAnomaly ?? false) || !ModsConfig.AnomalyActive) return;
            disabled = disabled ?? DefDatabase<AnomalyPlaystyleDef>.GetNamedSilentFail("Disabled");
            if (disabled != null) __result = disabled;
        }
    }

    [StaticConstructorOnStartup]
    public static class RealismMapGen
    {
        private static readonly HashSet<Type> Skip = new HashSet<Type>();

        static RealismMapGen()
        {
            try
            {
                if (!(AoMMod.Settings?.removeSciFiEvents ?? false)) return;
                var harmony = new Harmony("syneezvetik.ageofmigrations.realismmapgen");
                var patched = new HashSet<System.Reflection.MethodBase>();
                foreach (var name in new[] { "RimWorld.GenStep_ScatterShrines", "RimWorld.GenStep_CaveHives" })
                {
                    var t = AccessTools.TypeByName(name);
                    var m = t == null ? null : AccessTools.Method(t, "Generate", new[] { typeof(Map), typeof(GenStepParams) });
                    if (m == null) continue;
                    if (m.DeclaringType != null && m.DeclaringType != t)   // inherited: Harmony patches the declaring method
                        m = AccessTools.DeclaredMethod(m.DeclaringType, "Generate", new[] { typeof(Map), typeof(GenStepParams) }) ?? m;
                    Skip.Add(t);
                    if (patched.Add(m)) harmony.Patch(m, prefix: new HarmonyMethod(typeof(RealismMapGen), nameof(Prefix)));
                }
            }
            catch (Exception e) { Log.Error("[Age of Migrations] realism map generation: " + e); }
        }

        public static bool Prefix(GenStep __instance) => !Skip.Contains(__instance.GetType());
    }
}
