using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace AgeOfMigrations
{
    // =====================================================================================================================
    // Battles fought by units, as in Total War: Attila.
    //  - the men of a battalion are selected and ordered together; right-click-drag draws the line they form up on
    //  - formations: line, loose, shield wall, testudo (Romans), square, wedge (horse)
    //  - morale (eager, steady, wavering, routing, shattered), fatigue, the charge, generals with an aura and a rally
    //  - ammunition for missile troops, skirmish mode, run or walk
    //  - every unit on the field, yours or the AI's, is driven by the same code; the AI picks targets as a commander would
    // =====================================================================================================================

    public enum Formation { Line, Loose, ShieldWall, Testudo, Square, Wedge }

    public class BattleUnit : IExposable
    {
        public int id, side, size;
        public Faction faction, origin;
        public CampaignUnitDef def;
        public List<Pawn> men = new List<Pawn>();
        public bool player, general, run = true, skirmish;
        public Formation formation;
        public int order;            // 0 holding, 1 marching, 2 attacking
        public IntVec3 dest;
        public float dirX = 1f, dirZ;
        public int target = -1;
        public float morale = 70f, baseMorale = 70f, fatigue;
        public bool routing, shattered;
        public int rallies, routedAt, lastAlive, ammo, ammoMax, killsAtStart, chargeUntil, lastEngaged, rallyReady;
        public int rearHits;
        public int xp = 2;                   // the battalion's experience, 1 (recruits) to 5 (elite)                 // seconds in a row an enemy has been at the unit's back
        private int placedTick = -9999;      // when the men were last given new places (approach re-placing is throttled)
        public bool charged;
        public int slot = -1, slotUnit = -1;
        public IntVec3 anchor = IntVec3.Invalid;    // where the battalion was drawn up: a defender holds it    // which army and which of its units this is, in a campaign battle
        private int blockedTick = -999; private bool blocked;

        private Dictionary<Pawn, IntVec3> slots;
        private Vector3 slotsFor = new Vector3(-999f, 0f, -999f);
        public IEnumerable<IntVec3> Slots => slots?.Values ?? Enumerable.Empty<IntVec3>();

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id"); Scribe_Values.Look(ref side, "side"); Scribe_Values.Look(ref size, "size");
            Scribe_References.Look(ref faction, "faction"); Scribe_References.Look(ref origin, "origin");
            Scribe_Defs.Look(ref def, "def");
            Scribe_Collections.Look(ref men, "men", LookMode.Reference);
            Scribe_Values.Look(ref player, "player"); Scribe_Values.Look(ref general, "general");
            Scribe_Values.Look(ref anchor, "anchor", IntVec3.Invalid); Scribe_Values.Look(ref slot, "slot", -1); Scribe_Values.Look(ref slotUnit, "slotUnit", -1);
            Scribe_Values.Look(ref run, "run", true); Scribe_Values.Look(ref skirmish, "skirmish");
            Scribe_Values.Look(ref formation, "formation");
            Scribe_Values.Look(ref order, "order"); Scribe_Values.Look(ref dest, "dest");
            Scribe_Values.Look(ref dirX, "dirX", 1f); Scribe_Values.Look(ref dirZ, "dirZ");
            Scribe_Values.Look(ref target, "target", -1);
            Scribe_Values.Look(ref xp, "xp", 2); Scribe_Values.Look(ref morale, "morale", 70f); Scribe_Values.Look(ref baseMorale, "baseMorale", 70f);
            Scribe_Values.Look(ref fatigue, "fatigue");
            Scribe_Values.Look(ref routing, "routing"); Scribe_Values.Look(ref shattered, "shattered");
            Scribe_Values.Look(ref rallies, "rallies"); Scribe_Values.Look(ref routedAt, "routedAt");
            Scribe_Values.Look(ref lastAlive, "lastAlive"); Scribe_Values.Look(ref ammo, "ammo"); Scribe_Values.Look(ref ammoMax, "ammoMax");
            Scribe_Values.Look(ref killsAtStart, "killsAtStart"); Scribe_Values.Look(ref rallyReady, "rallyReady");
            if (Scribe.mode == LoadSaveMode.PostLoadInit) { if (men == null) men = new List<Pawn>(); men.RemoveAll(p => p == null); }
        }

        // ------------------------------------------------------------------------------------------------ state
        public static bool Standing(Pawn p) => p != null && !p.Dead && !p.Downed && p.Spawned;
        // the men still standing and their middle, worked out once a tick: they are asked for many times a tick
        private List<Pawn> aliveCache; private int aliveTick = -1;
        private Vector3 centerCache; private int centerTick = -1;
        public List<Pawn> Alive
        {
            get
            {
                int t = Find.TickManager?.TicksGame ?? 0;
                if (aliveCache == null || aliveTick != t)
                {
                    if (aliveCache == null) aliveCache = new List<Pawn>(men.Count); else aliveCache.Clear();
                    foreach (var p in men) if (Standing(p)) aliveCache.Add(p);
                    aliveTick = t; centerTick = -1;
                }
                return new List<Pawn>(aliveCache);
            }
        }
        private List<Pawn> AliveShared { get { var _ = Alive; return aliveCache; } }
        public int AliveCount { get { int t = Find.TickManager?.TicksGame ?? 0; if (aliveCache == null || aliveTick != t) { var _ = Alive; } return aliveCache.Count; } }
        public bool Gone => AliveCount == 0;
        public bool Broken => Gone || routing;
        public string Label => (general ? "General's guard: " : "") + (def?.LabelCap.ToString() ?? "Unit");
        public string ShortLabel => def?.LabelCap.ToString() ?? "Unit";
        public string Symbol => def != null ? ArmyPanel.Symbol(def) : "Sword";
        public bool HasAmmo => ammoMax > 0 && ammo > 0;
        public bool Ranged(Pawn p) => HasAmmo && p.equipment?.Primary?.def.IsRangedWeapon == true;
        public bool IsMissile => HasAmmo;
        public bool IsCavalry => def?.kind == "Cavalry";
        public bool IsInfantry => !IsCavalry && def?.kind != "Missile" && !IsEngine;
        public bool IsEngine => def?.kind == "Artillery";
        public Vector2 Dir => new Vector2(dirX, dirZ);

        public float Range
        {
            get
            {
                var p = Alive.FirstOrDefault(x => x.equipment?.Primary?.def.IsRangedWeapon == true);
                var v = p?.equipment?.Primary?.def.Verbs?.FirstOrDefault();
                return v?.range ?? 0f;
            }
        }

        public Vector3 Center
        {
            get
            {
                var a = AliveShared;
                if (centerTick == aliveTick) return centerCache;
                if (a.Count == 0) return men.FirstOrDefault()?.DrawPos ?? Vector3.zero;
                var v = Vector3.zero;
                foreach (var p in a) v += p.DrawPos;
                centerCache = v / a.Count; centerTick = aliveTick;
                return centerCache;
            }
        }
        public IntVec3 CenterCell => Center.ToIntVec3();

        public int Kills
        {
            get
            {
                int k = 0;
                foreach (var p in men) try { k += p?.records?.GetAsInt(RecordDefOf.KillsHumanlikes) ?? 0; } catch { }
                return Mathf.Max(0, k - killsAtStart);
            }
        }

        public string MoraleText => shattered ? "Shattered" : routing ? "Routing" : morale >= 70f ? "Eager" : morale >= 40f ? "Steady" : "Wavering";
        public Color MoraleColor => routing || shattered ? new Color(0.9f, 0.25f, 0.2f) : morale >= 70f ? new Color(0.45f, 0.85f, 0.4f)
            : morale >= 40f ? new Color(0.9f, 0.85f, 0.5f) : new Color(1f, 0.6f, 0.25f);
        public string FatigueText => fatigue < 0.25f ? "Fresh" : fatigue < 0.5f ? "Winded" : fatigue < 0.75f ? "Tired" : "Exhausted";

        public string OrderText(CustomBattle b)
        {
            if (Gone) return "Destroyed";
            if (shattered) return "Shattered, fleeing the field";
            if (routing) return "Routing";
            switch (order)
            {
                case 1: return run ? "Running" : "Marching";
                case 2:
                    if (b.siege && SiegeBattle.RamOf(b, this) != null) return "Pushing the ram to the gate";
                    var t = b.UnitById(target); return t != null ? (IsEngine ? "Shooting at " : "Attacking ") + t.ShortLabel : "Attacking";
                case 3: return "Bombarding the walls";
                default: return Engaged(b) ? "Fighting" : "Holding";
            }
        }

        public static IEnumerable<Formation> FormationsFor(BattleUnit u)
        {
            yield return Formation.Line;
            yield return Formation.Loose;
            if (u.IsInfantry)
            {
                yield return Formation.ShieldWall;
                if (u.def?.culture == "Roman") yield return Formation.Testudo;
                yield return Formation.Square;
            }
            if (u.IsCavalry) yield return Formation.Wedge;
        }

        public static string FormationLabel(Formation f)
        {
            switch (f)
            {
                case Formation.Loose: return "Loose order";
                case Formation.ShieldWall: return "Shield wall";
                case Formation.Testudo: return "Testudo";
                case Formation.Square: return "Square";
                case Formation.Wedge: return "Wedge";
                default: return "Line";
            }
        }

        public static string FormationTip(Formation f)
        {
            switch (f)
            {
                case Formation.Loose: return "ranks spread out: fewer men hit by arrows";
                case Formation.ShieldWall: return "two ranks, shields locked: better armour, slower";
                case Formation.Testudo: return "the tortoise: nearly proof against arrows, very slow";
                case Formation.Square: return "a ring facing out: cannot be flanked, slow";
                case Formation.Wedge: return "a triangle of horse: a much harder charge";
                default: return "the ordinary battle line";
            }
        }

        // ------------------------------------------------------------------------------------------------ formation geometry
        private float Spacing => (formation == Formation.Loose ? 2f : 1f) + (IsCavalry ? 1f : 0f);
        private int Ranks(int n)
        {
            if (n <= 4) return 1;
            if (formation == Formation.ShieldWall) return 2;
            return IsInfantry ? 3 : 2;
        }
        public float Width(int n)
        {
            if (formation == Formation.Testudo || formation == Formation.Square) return Mathf.Ceil(Mathf.Sqrt(n)) * 1.4f;
            if (formation == Formation.Wedge) return Mathf.Ceil(Mathf.Sqrt(n)) * 2f * Spacing;
            return Mathf.CeilToInt(n / (float)Ranks(n)) * Spacing;
        }

        /// <summary>Places for n men around a centre, facing dir. files: men in the front rank, or -1 for the formation's own.</summary>
        public List<Vector2> Shape(int n, Vector2 centre, Vector2 dir, int files = -1)
        {
            var res = new List<Vector2>();
            var right = new Vector2(dir.y, -dir.x);
            float sp = Spacing;
            switch (formation)
            {
                case Formation.Testudo:
                {
                    int f = Mathf.CeilToInt(Mathf.Sqrt(n));
                    for (int i = 0; i < n; i++) res.Add(centre + right * ((i % f) - (f - 1) / 2f) - dir * (i / f));
                    break;
                }
                case Formation.Square:
                {
                    float circ = n * 1.6f, r = Mathf.Max(1.5f, circ / (2f * Mathf.PI));
                    for (int i = 0; i < n; i++)
                    {
                        float a = i * 2f * Mathf.PI / n;
                        res.Add(centre + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r);
                    }
                    break;
                }
                case Formation.Wedge:
                {
                    int row = 0, placed = 0;
                    while (placed < n)
                    {
                        int inRow = row + 1;
                        for (int k = 0; k < inRow && placed < n; k++, placed++)
                            res.Add(centre + right * ((k - row / 2f) * sp) - dir * (row * sp));
                        row++;
                    }
                    break;
                }
                default:
                {
                    int ranks = Ranks(n);
                    int fl = files > 0 ? Mathf.Clamp(files, 1, n) : Mathf.CeilToInt(n / (float)ranks);
                    for (int i = 0; i < n; i++)
                        res.Add(centre + right * ((i % fl - (fl - 1) / 2f) * sp) - dir * ((i / fl) * sp));
                    break;
                }
            }
            return res;
        }

        public List<IntVec3> Cells(IntVec3 centre, Vector2 dir, Map map, int n, int files = -1)
        {
            var used = new HashSet<IntVec3>();
            var cells = new List<IntVec3>();
            foreach (var v in Shape(n, new Vector2(centre.x, centre.z), dir.normalized, files))
            {
                var c = new IntVec3(Mathf.RoundToInt(v.x), 0, Mathf.RoundToInt(v.y)).ClampInsideMap(map);
                if (!c.Standable(map) || used.Contains(c))
                    if (!CellFinder.TryFindRandomCellNear(c, map, 3, x => x.Standable(map) && !used.Contains(x), out c)) c = centre;
                used.Add(c); cells.Add(c);
            }
            return cells;
        }

        // ------------------------------------------------------------------------------------------------ orders
        public void OrderMove(IntVec3 centre, Vector2 dir, Map map, int files = -1)
        {
            if (Broken) return;
            if (dir.sqrMagnitude < 0.01f) dir = Dir;
            dir.Normalize();
            dirX = dir.x; dirZ = dir.y;
            dest = centre; order = 1; target = -1; charged = false;
            Place(centre, dir, map, files);
        }

        private void Place(IntVec3 centre, Vector2 dir, Map map, int files = -1)
        {
            var alive = Alive;
            if (alive.Count == 0) return;
            var cells = Cells(centre, dir, map, alive.Count, files);
            // each place goes to the nearest man still without one, so files do not cross
            slots = new Dictionary<Pawn, IntVec3>();
            var free = new List<Pawn>(alive);
            foreach (var c in cells)
            {
                int bi = 0, bd = int.MaxValue;
                for (int i = 0; i < free.Count; i++) { int d = free[i].Position.DistanceToSquared(c); if (d < bd) { bd = d; bi = i; } }
                var p = free[bi];
                free.RemoveAt(bi);
                slots[p] = c;
            }
            slotsFor = centre.ToVector3Shifted();
            placedTick = Find.TickManager?.TicksGame ?? 0;
            foreach (var kv in slots) Go(kv.Key, kv.Value, run ? LocomotionUrgency.Jog : LocomotionUrgency.Walk);
        }

        public void OrderAttack(BattleUnit foe)
        {
            if (foe == null || foe.Gone || Broken) return;
            if (target != foe.id) charged = false;
            target = foe.id; order = 2; slots = null; slotsFor = new Vector3(-999f, 0f, -999f);
        }

        public void OrderAttackNearest(CustomBattle b)
        {
            var c = Center;
            var foe = b.FoesOf(this).Where(u => !u.Broken).OrderBy(u => (u.Center - c).sqrMagnitude).FirstOrDefault();
            if (foe != null) OrderAttack(foe);
        }

        public void Halt()
        {
            if (Broken) return;
            order = 0; slots = null; target = -1;
            foreach (var p in Alive) if (p.jobs?.curJob != null) p.jobs.EndCurrentJob(JobCondition.InterruptForced);
        }

        public void SetFormation(Formation f, Map map)
        {
            if (formation == f) return;
            formation = f;
            ApplyHediffs();
            if (order == 1 && slots != null) Place(dest, Dir, map);
            else if (order == 0 && !Broken) { dest = CenterCell; order = 1; Place(dest, Dir, map); }
        }

        // ------------------------------------------------------------------------------------------------ jobs
        private static HediffDef paceDef;
        private static HediffDef PaceDef => paceDef ?? (paceDef = DefDatabase<HediffDef>.GetNamedSilentFail("LR_Pace"));

        /// <summary>The game ignores the pace of an ordered job for drafted men, so the pace is set on the men themselves:
        /// marching is slow, running is full speed, a charge a little more.</summary>
        internal static void Pace(Pawn p, LocomotionUrgency speed)
        {
            var def = PaceDef;
            if (def == null || p?.health?.hediffSet == null) return;
            float sev = speed == LocomotionUrgency.Sprint ? 0.9f : speed == LocomotionUrgency.Walk || speed == LocomotionUrgency.Amble ? 0.1f : 0.5f;
            var h = p.health.hediffSet.GetFirstHediffOfDef(def);
            if (h == null) { h = HediffMaker.MakeHediff(def, p); h.Severity = sev; p.health.AddHediff(h); }
            else if (Mathf.Abs(h.Severity - sev) > 0.01f) h.Severity = sev;
        }

        internal void Take(Pawn p, Job job)
        {
            if (job.def == JobDefOf.Goto || job.def == JobDefOf.AttackMelee) Pace(p, job.locomotionUrgency);
            job.playerForced = player;
            if (player && p.drafter != null) p.jobs.TryTakeOrderedJob(job, JobTag.DraftedOrder);
            else p.jobs.StartJob(job, JobCondition.InterruptForced);
        }

        internal void Go(Pawn p, IntVec3 c, LocomotionUrgency speed)
        {
            if (p.CurJobDef == JobDefOf.Goto && p.CurJob.targetA.Cell == c && p.CurJob.locomotionUrgency == speed) { Pace(p, speed); return; }   // the same order at another pace is a new order
            var job = JobMaker.MakeJob(JobDefOf.Goto, c);
            job.locomotionUrgency = speed;
            Take(p, job);
        }

        internal void Wait(Pawn p)
        {
            if (player) return;   // drafted men stand and fight by themselves
            if (p.CurJobDef == JobDefOf.Wait_Combat || p.CurJobDef == JobDefOf.AttackMelee || p.CurJobDef == JobDefOf.AttackStatic) return;
            var job = JobMaker.MakeJob(JobDefOf.Wait_Combat);
            job.expiryInterval = 240;
            Take(p, job);
        }

        /// <summary>Spreads the men over the enemy: each takes one of the nearest few foes with the fewest attackers.</summary>
        private void Strike(Pawn p, List<Pawn> foes, Dictionary<Pawn, int> load)
        {
            if (foes.Count == 0) return;
            var cur = p.CurJob?.targetA.Thing as Pawn;
            bool ranged = Ranged(p);
            var want = ranged ? JobDefOf.AttackStatic : JobDefOf.AttackMelee;
            if (p.CurJobDef == want && cur != null && Standing(cur) && cur.Position.DistanceToSquared(p.Position) < 900) { load[cur] = (load.TryGetValue(cur, out var n) ? n : 0) + 1; return; }
            // the four nearest foes, found in one pass, then the least beset of them
            Pawn t = null; int tLoad = int.MaxValue, tD = int.MaxValue;
            var near = new Pawn[4]; var nd = new int[4] { int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue };
            var pos = p.Position;
            foreach (var f in foes)
            {
                int d = f.Position.DistanceToSquared(pos);
                if (d >= nd[3]) continue;
                int i = 3; while (i > 0 && nd[i - 1] > d) { nd[i] = nd[i - 1]; near[i] = near[i - 1]; i--; }
                nd[i] = d; near[i] = f;
            }
            for (int i = 0; i < 4; i++)
            {
                if (near[i] == null) continue;
                int l = load.TryGetValue(near[i], out var n) ? n : 0;
                if (l < tLoad || (l == tLoad && nd[i] < tD)) { t = near[i]; tLoad = l; tD = nd[i]; }
            }
            if (t == null) return;
            load[t] = (load.TryGetValue(t, out var m) ? m : 0) + 1;
            var job = JobMaker.MakeJob(want, t);
            if (!ranged && run) job.locomotionUrgency = LocomotionUrgency.Sprint;
            Take(p, job);
        }

        public bool Engaged(CustomBattle b) => b.Tick - lastEngaged < 120;

        /// <summary>Keeps the men at their orders. Runs a few times a second for every unit on the field.</summary>
        public void Drive(CustomBattle b, Map map)
        {
            var alive = Alive;
            if (alive.Count == 0) return;
            if (routing) { Flee(map, alive); return; }
            if (player)
                foreach (var p in alive)
                    if (p.drafter != null && !p.drafter.Drafted && !p.InMentalState) p.drafter.Drafted = true;
            if (b.siege)
            {
                if (IsEngine) { SiegeBattle.DriveEngine(b, this, map, alive); return; }
                var ram = SiegeBattle.RamOf(b, this);
                if (ram != null) { SiegeBattle.DriveRam(b, this, ram, map, alive); return; }
            }

            if (order == 1)
            {
                if (slots == null) { Place(dest, Dir, map); return; }
                bool there = true;
                foreach (var p in alive)
                {
                    if (!slots.TryGetValue(p, out var c)) { there = false; continue; }
                    if (p.Position.DistanceTo(c) > 1.5f) { there = false; Go(p, c, run ? LocomotionUrgency.Jog : LocomotionUrgency.Walk); }
                    else Wait(p);
                }
                if (alive.Count != slots.Count) Place(dest, Dir, map);
                else if (there) { order = 0; slots = null; }
            }
            else if (order == 2)
            {
                var foe = b.UnitById(target);
                var foes = foe?.Alive;
                if (foes == null || foes.Count == 0 || foe.shattered) { order = 0; target = -1; slots = null; AutoEngage(b, map); return; }
                var c = Center; var fc = foe.Center;
                var to = new Vector2(fc.x - c.x, fc.z - c.z);
                float dist = to.magnitude;
                if (dist > 0.5f) { dirX = to.x / dist; dirZ = to.y / dist; }
                float reach = IsMissile ? Range * 0.85f : 9f;
                bool walled = b.siege && Blocked(b, map, alive[0], foes);
                if (walled && !IsMissile) { AssaultGate(b, map, alive); return; }
                if (dist > reach)
                {
                    // close in as a body: the formation marches to a point short of the enemy, recomputed as he moves
                    var aim = new Vector2(fc.x, fc.z) - Dir * (IsMissile ? reach * 0.9f : 3f);
                    var aimCell = new IntVec3(Mathf.RoundToInt(aim.x), 0, Mathf.RoundToInt(aim.y)).ClampInsideMap(map);
                    if (walled) aimCell.z = c.z < b.wallZ ? Mathf.Min(aimCell.z, b.wallZ - 4) : Mathf.Max(aimCell.z, b.wallZ + 3);
                    if (slots == null || ((aimCell.ToVector3Shifted() - slotsFor).magnitude > 4f && b.Tick - placedTick > 60)) Place(aimCell, Dir, map);
                    else foreach (var p in alive) if (slots.TryGetValue(p, out var sc) && p.Position.DistanceTo(sc) > 1.5f) Go(p, sc, run ? LocomotionUrgency.Jog : LocomotionUrgency.Walk);
                }
                else
                {
                    slots = null;
                    if (!IsMissile && !charged && dist < 7f)
                    {
                        charged = true;
                        chargeUntil = b.Tick + (IsCavalry ? 300 : 200);
                        ApplyHediffs(b);
                        foe.morale -= IsCavalry ? 12f : 5f;
                    }
                    var load = new Dictionary<Pawn, int>();
                    foreach (var p in alive) Strike(p, foes, load);
                }
            }
            else
            {
                foreach (var p in alive) Wait(p);
                AutoEngage(b, map);
            }
        }

        /// <summary>Whether the wall stands between these men and the enemy (checked every two seconds).</summary>
        private bool Blocked(CustomBattle b, Map map, Pawn p, List<Pawn> foes)
        {
            if (b.Tick - blockedTick < 120) return blocked;
            blockedTick = b.Tick;
            blocked = p.Spawned && !foes.Any(f => f.Spawned && map.reachability.CanReach(p.Position, f, PathEndMode.Touch, TraverseParms.For(p, Danger.Deadly, TraverseMode.ByPawn)));
            return blocked;
        }

        /// <summary>The wall is in the way: march on the gate and break it, the ram to the fore.</summary>
        private void AssaultGate(CustomBattle b, Map map, List<Pawn> alive)
        {
            if (!SiegeBattle.GateStands(b)) { foreach (var p in alive) Wait(p); return; }
            var c = Center;
            var front = SiegeBattle.GateFront(b, c);
            // while a ram is on its way, the foot waits behind it out of its road
            if (b.rams.Any(r => r.side == side && r.crew >= 0 && r.crew != id) && c.z < b.wallZ)
            {
                int lane = (id % 4) - 2; if (lane >= 0) lane++;
                var stage = new IntVec3(Mathf.Clamp(b.gateX + lane * 9, 4, map.Size.x - 5), 0, b.wallZ - 16);
                if ((Center - stage.ToVector3Shifted()).magnitude > 4f)
                {
                    if (slots == null || (stage.ToVector3Shifted() - slotsFor).magnitude > 3f) Place(stage, new Vector2(0f, 1f), map);
                    else foreach (var p in alive) if (slots.TryGetValue(p, out var sc) && p.Position.DistanceTo(sc) > 1.5f) Go(p, sc, run ? LocomotionUrgency.Jog : LocomotionUrgency.Walk);
                }
                else { slots = null; foreach (var p in alive) Wait(p); }
                return;
            }
            var to = new Vector2(front.x - c.x, front.z - c.z);
            float d = to.magnitude;
            if (d > 0.5f) { dirX = to.x / d; dirZ = to.y / d; }
            if (d > 7f)
            {
                if (slots == null || (front.ToVector3Shifted() - slotsFor).magnitude > 3f) Place(front, Dir, map);
                else foreach (var p in alive) if (slots.TryGetValue(p, out var sc) && p.Position.DistanceTo(sc) > 1.5f) Go(p, sc, run ? LocomotionUrgency.Jog : LocomotionUrgency.Walk);
                return;
            }
            slots = null;
            lastEngaged = b.Tick;
            foreach (var p in alive)
            {
                if (p.CurJobDef == JobDefOf.AttackMelee && p.CurJob.targetA.Thing == b.gate) continue;
                Take(p, JobMaker.MakeJob(JobDefOf.AttackMelee, b.gate));
            }
        }

        /// <summary>A holding unit fights back against an enemy unit that comes to grips with it, and skirmishers fall back.</summary>
        private void AutoEngage(CustomBattle b, Map map)
        {
            var c = Center;
            if (skirmish && IsMissile)
            {
                var threat = b.FoesOf(this).Where(u => !u.IsMissile && !u.Broken).OrderBy(u => (u.Center - c).sqrMagnitude).FirstOrDefault();
                if (threat != null && (threat.Center - c).magnitude < 10f)
                {
                    var away = new Vector2(c.x - threat.Center.x, c.z - threat.Center.z).normalized;
                    var to = new Vector2(c.x, c.z) + away * 12f;
                    OrderMove(new IntVec3(Mathf.RoundToInt(to.x), 0, Mathf.RoundToInt(to.y)).ClampInsideMap(map), -away, map);
                    return;
                }
            }
            if (IsMissile) return;
            var near = b.FoesOf(this).Where(u => !u.Broken).OrderBy(u => (u.Center - c).sqrMagnitude).FirstOrDefault();
            if (near != null && (near.Center - c).magnitude < 5f) { target = near.id; order = 2; charged = true; }
        }

        private void Flee(Map map, List<Pawn> alive)
        {
            var edge = side == 0 ? new IntVec3(0, 0, CenterCell.z) : new IntVec3(map.Size.x - 1, 0, CenterCell.z);
            if (CustomBattle.Get?.siege == true) edge = side == 0 ? new IntVec3(CenterCell.x, 0, 0) : new IntVec3(CenterCell.x, 0, map.Size.z - 1);
            edge = edge.ClampInsideMap(map);
            foreach (var p in alive)
            {
                if (p.CurJobDef == JobDefOf.Goto && p.CurJob.exitMapOnArrival) continue;
                if (!CellFinder.TryFindRandomCellNear(edge, map, 12, x => x.Standable(map) && x.OnEdge(map), out var spot)) spot = edge;
                var job = JobMaker.MakeJob(JobDefOf.Goto, spot);
                job.exitMapOnArrival = true;
                job.locomotionUrgency = LocomotionUrgency.Sprint;
                Take(p, job);
            }
        }

        // ------------------------------------------------------------------------------------------------ morale, fatigue
        /// <summary>Once a second: losses, flanks, the general, fatigue; a unit that breaks runs for its own edge of the field.</summary>
        public void Think(CustomBattle b, Map map)
        {
            int alive = AliveCount;
            if (alive == 0) return;
            int lost = Mathf.Max(0, lastAlive - alive);
            lastAlive = alive;
            var c = Center;
            float r = Mathf.Max(3f, Width(alive) * 0.6f) + 2f;

            // who is at grips with us, and from where
            bool front = false, flank = false, rear = false;
            foreach (var e in b.FoesOf(this))
            {
                if (e.Gone) continue;
                foreach (var p in e.Alive)
                {
                    var d = new Vector2(p.DrawPos.x - c.x, p.DrawPos.z - c.z);
                    if (d.magnitude > r) continue;
                    if (formation == Formation.Square) { front = true; continue; }
                    float dot = Vector2.Dot(d.normalized, Dir);
                    if (dot > 0.35f) front = true; else if (dot < -0.45f) rear = true; else flank = true;
                }
            }
            bool engaged = front || flank || rear;
            rearHits = rear ? rearHits + 1 : 0;
            if (engaged) lastEngaged = b.Tick;

            // fatigue
            bool moving = order == 1 || (order == 2 && !engaged);
            float df = moving ? (run ? 0.012f : 0.004f) : engaged ? 0.008f : -0.012f;
            if (moving && (formation == Formation.Testudo || formation == Formation.ShieldWall)) df += 0.004f;
            fatigue = Mathf.Clamp01(fatigue + df);

            // morale
            float lossFrac = 1f - alive / (float)Mathf.Max(1, size);
            float target = baseMorale - 35f * lossFrac - 12f * fatigue;
            if (flank) target -= 12f;
            if (rear) target -= 22f;
            var gen = b.GeneralOf(this);
            if (gen != null && !gen.Broken && gen != this && (gen.Center - c).magnitude < 25f) target += 10f;
            if (gen == null || gen.Gone || gen.routing) target -= 12f;
            float ours = b.SideStrength(side), theirs = b.SideStrength(1 - side);
            if (ours > theirs * 1.5f) target += 8f; else if (theirs > ours * 1.5f) target -= 8f;
            int routingNear = b.units.Count(u => u.side == side && u != this && u.routing && !u.Gone && (u.Center - c).magnitude < 20f);
            target -= 6f * routingNear;

            float shock = 35f * lost / Mathf.Max(1, size);
            if (routing)
            {
                bool safe = !b.FoesOf(this).Any(u => !u.Broken && (u.Center - c).magnitude < 16f);
                morale = Mathf.Min(100f, morale + (safe ? 2.5f : 0.3f));
                if (!shattered && safe && morale >= 45f && b.Tick - routedAt > 600 && lossFrac < 0.8f)
                {
                    routing = false; order = 0; slots = null;
                    foreach (var p in Alive) p.jobs?.EndCurrentJob(JobCondition.InterruptForced);
                    if (player) Messages.Message($"{ShortLabel} rally and return to the fight.", MessageTypeDefOf.PositiveEvent, false);
                }
                return;
            }
            morale = Mathf.Clamp(morale + (target - morale) * 0.12f - shock, 0f, 100f);
            // a unit runs only when four men in five are down; low morale, flanks and an enemy at its back make it
            // fight worse, but it holds its ground
            if (lossFrac >= 0.8f) { shattered = true; Rout(b); }
            ApplyHediffs(b);
        }

        public void Rout(CustomBattle b)
        {
            if (routing) return;
            routing = true; rallies++; routedAt = b.Tick; order = 0; slots = null; target = -1;
            if (rallies >= 3) shattered = true;
            morale = Mathf.Min(morale, 15f);
            var c = Center;
            foreach (var u in b.units)
                if (u != this && u.side == side && !u.Broken && (u.Center - c).magnitude < 20f) u.morale -= 8f;
            if (general)
                foreach (var u in b.units) if (u != this && u.side == side && u.origin == origin && !u.Broken) u.morale -= 15f;
            if (player) Messages.Message($"{ShortLabel} {(shattered ? "are shattered and flee the field!" : "are routing!")}", MessageTypeDefOf.NegativeEvent, false);
            else if (side != b.PlayerSide) Messages.Message($"The enemy's {ShortLabel} {(shattered ? "are shattered!" : "are routing!")}", MessageTypeDefOf.PositiveEvent, false);
        }

        /// <summary>The general's rally: wavering and routing units nearby take heart.</summary>
        public void Rally(CustomBattle b)
        {
            if (!general || Broken || b.Tick < rallyReady) return;
            rallyReady = b.Tick + 3600;
            var c = Center;
            foreach (var u in b.units)
            {
                if (u.side != side || u.Gone || u.shattered || (u.Center - c).magnitude > 30f) continue;
                u.morale = Mathf.Min(100f, u.morale + 25f);
                if (u.routing && 1f - u.AliveCount / (float)Mathf.Max(1, u.size) < 0.75f) { u.routing = false; u.order = 0; foreach (var p in u.Alive) p.jobs?.EndCurrentJob(JobCondition.InterruptForced); }
            }
            if (player) Messages.Message("The general rallies the men!", MessageTypeDefOf.PositiveEvent, false);
        }

        // ------------------------------------------------------------------------------------------------ hediffs
        private static HediffDef Def(string n) => DefDatabase<HediffDef>.GetNamedSilentFail(n);
        private static readonly string[] FormationHediffs = { null, null, "LR_ShieldWall", "LR_Testudo", "LR_Square", "LR_Wedge" };

        public void ApplyHediffs(CustomBattle b = null)
        {
            int tick = b?.Tick ?? Find.TickManager.TicksGame;
            var fat = Def("LR_Fatigue");
            var charge = Def(IsCavalry ? "LR_ChargeHorse" : "LR_Charge");
            foreach (var p in Alive)
            {
                for (int i = 0; i < FormationHediffs.Length; i++)
                {
                    if (FormationHediffs[i] == null) continue;
                    Set(p, Def(FormationHediffs[i]), (int)formation == i ? 1f : 0f);
                }
                Set(p, fat, fatigue >= 0.25f ? fatigue : 0f);
                Set(p, Def("LR_Mounted"), IsCavalry ? 1f : 0f);
                Set(p, charge, tick < chargeUntil ? 1f : 0f);
            }
        }

        private static void Set(Pawn p, HediffDef def, float sev)
        {
            if (def == null || p?.health == null) return;
            var h = p.health.hediffSet.GetFirstHediffOfDef(def);
            if (sev <= 0f) { if (h != null) p.health.RemoveHediff(h); return; }
            if (h == null) { h = HediffMaker.MakeHediff(def, p); h.Severity = sev; p.health.AddHediff(h); }
            else if (Mathf.Abs(h.Severity - sev) > 0.01f) h.Severity = sev;
        }

        // ------------------------------------------------------------------------------------------------ the AI commander
        /// <summary>For units the player does not command: hold or advance, pick a target as a commander would.</summary>
        public void Command(CustomBattle b, Map map)
        {
            if (Broken || IsEngine) return;
            var c = Center;
            var foes = b.FoesOf(this).Where(u => !u.Broken).ToList();
            if (foes.Count == 0) { if (order != 0) Halt(); return; }
            var nearest = foes.OrderBy(u => (u.Center - c).sqrMagnitude).First();
            float d = (nearest.Center - c).magnitude;
            bool defending = side == 1;
            if (general && b.units.Any(u => u.side == side && !u.Gone && (u.morale < 35f || u.routing) && (u.Center - c).magnitude < 30f)) Rally(b);
            if (b.siege && defending)
            {
                // the garrison: archers keep the wall; the foot stands to the inside of the wall and the gate, closes on
                // the breach or the gate when the enemy is at it, and falls on whoever gets in
                if (IsMissile) { skirmish = false; if (order != 0) Halt(); return; }
                var inside = foes.Where(u => u.Center.z > b.wallZ - 1f || (!SiegeBattle.Walled(b, map) && (u.Center - new Vector3(b.gateX, 0f, b.wallZ)).magnitude < 14f))
                    .OrderBy(u => (u.Center - c).sqrMagnitude).FirstOrDefault();
                // the heart of the town first: whoever stands in it or makes for it is driven out
                if (b.zone.IsValid)
                {
                    var zc = b.zone.ToVector3Shifted();
                    var taker = foes.Where(u => (u.Center - zc).magnitude < CustomBattle.ZoneRadius * 3f).OrderBy(u => (u.Center - zc).sqrMagnitude).FirstOrDefault();
                    if (taker != null && (IsCavalry || (taker.Center - c).magnitude < 45f || b.capture > 0))
                    { if (target != taker.id || order != 2) OrderAttack(taker); return; }
                }
                if (inside != null && (IsCavalry || (inside.Center - c).magnitude < 40f)) { if (target != inside.id || order != 2) OrderAttack(inside); return; }
                // where the enemy is about to come through: the gate under the ram, or the wall that is giving way
                IntVec3 post = anchor;
                bool gateThreat = !SiegeBattle.GateStands(b) || b.rams.Any(r => (new Vector3(r.pos.x, 0f, r.pos.z) - new Vector3(b.gateX, 0f, b.wallZ)).magnitude < 12f);
                bool breachThreat = !SiegeBattle.Walled(b, map);
                if (!IsCavalry && anchor.IsValid)
                {
                    if (breachThreat && Mathf.Abs(anchor.x - b.breachX) < 18) post = new IntVec3(b.breachX, 0, b.wallZ + 4);
                    else if (gateThreat && Mathf.Abs(anchor.x - b.gateX) < 18) post = new IntVec3(b.gateX, 0, b.wallZ + 5);
                }
                if (post.IsValid && (post - Center.ToIntVec3()).LengthHorizontal > 4f && (order != 1 || (dest - post).LengthHorizontal > 3f))
                    OrderMove(post.ClampInsideMap(map), new Vector2(0f, -1f), map);
                else if (order == 2) Halt();
                return;
            }

            if (defending && !b.siege)
            {
                // the defender holds his ground and meets the attacker there: it is for the attacker to come on
                HoldGround(b, map, foes, nearest, d);
                return;
            }
            // the attacker in a siege: once the way into the town is open, the foot makes for its heart
            if (b.siege && !IsMissile && !IsCavalry && b.zone.IsValid && (!SiegeBattle.GateStands(b) || !SiegeBattle.Walled(b, map)) && !Engaged(b))
            {
                var zc = b.zone.ToVector3Shifted();
                var guard = foes.Where(u => (u.Center - zc).magnitude < CustomBattle.ZoneRadius * 2.5f).OrderBy(u => (u.Center - c).sqrMagnitude).FirstOrDefault();
                if (guard != null) { if (target != guard.id || order != 2) OrderAttack(guard); return; }
                if (d > 10f)
                {
                    if (order != 1 || (dest - b.zone).LengthHorizontal > 3f) { run = true; OrderMove(b.zone, new Vector2(zc.x - c.x, zc.z - c.z), map); }
                    return;
                }
            }
            if (IsMissile)
            {
                // shoot at what is not already locked in a fight with our own men, so as not to hit them
                skirmish = true;
                var mark = foes.Where(u => !u.Engaged(b) && (u.Center - c).magnitude < Range * 1.3f).OrderBy(u => (u.Center - c).sqrMagnitude).FirstOrDefault() ?? nearest;
                if (target != mark.id || order != 2) OrderAttack(mark);
                return;
            }
            // the foot of the attacker goes forward as one line: a battalion far ahead of the others waits for them
            if (!b.siege && !IsCavalry && !general && !Engaged(b) && d > 16f)
            {
                var line = b.units.Where(u => u.side == side && u != this && !u.Broken && !u.IsMissile && !u.IsCavalry && !u.IsEngine && !u.general).ToList();
                if (line.Count > 0)
                {
                    float behind = line.Average(u => (u.Center - nearest.Center).magnitude);
                    if (d < behind - 12f) { if (order != 0) Halt(); Face(nearest); return; }
                }
            }
            if (IsCavalry && !Engaged(b))
            {
                // the horse waits on a flank until the foot is at grips, unless there are archers to ride down
                bool footIn = b.units.Any(u => u.side == side && !u.IsCavalry && !u.IsMissile && !u.IsEngine && u.Engaged(b));
                bool archersNear = foes.Any(u => u.IsMissile && (u.Center - c).magnitude < 40f);
                if (!footIn && !archersNear && d > 18f && b.units.Any(u => u.side == side && !u.IsCavalry && !u.IsMissile && !u.IsEngine && !u.Broken))
                {
                    if (order == 2) Halt();
                    return;
                }
            }
            if (IsCavalry)
            {
                // horse goes for archers first, then for whatever is already fighting
                var prey = foes.Where(u => u.IsMissile).OrderBy(u => (u.Center - c).sqrMagnitude).FirstOrDefault()
                        ?? foes.Where(u => u.Engaged(b)).OrderBy(u => (u.Center - c).sqrMagnitude).FirstOrDefault() ?? nearest;
                if (fatigue > 0.8f && !Engaged(b)) { if (order != 0) Halt(); return; }
                if (target != prey.id || order != 2) OrderAttack(prey);
                return;
            }
            if (general && d > 12f)
            {
                // the general stays behind the line
                var friends = b.units.Where(u => u.side == side && u != this && !u.Broken).ToList();
                if (friends.Count > 0)
                {
                    var mid = Vector3.zero; foreach (var f in friends) mid += f.Center; mid /= friends.Count;
                    var toFoe = new Vector2(nearest.Center.x - mid.x, nearest.Center.z - mid.z);
                    var back = new Vector2(mid.x, mid.z) - toFoe.normalized * 10f;
                    var cell = new IntVec3(Mathf.RoundToInt(back.x), 0, Mathf.RoundToInt(back.y)).ClampInsideMap(map);
                    if (order != 1 || (cell - dest).LengthHorizontal > 6f) OrderMove(cell, toFoe, map);
                    return;
                }
            }
            // the foot: help where our men are already fighting (to take the enemy in the flank) if it is not much further
            // than the nearest enemy; otherwise the nearest
            var help = Engaged(b) ? null : foes.Where(u => !u.IsCavalry && u.Engaged(b) && (u.Center - c).magnitude < d + 10f
                                                       && b.units.Count(fr => fr.side == side && fr != this && fr.target == u.id && !fr.Broken) < 2)
                                              .OrderBy(u => (u.Center - c).sqrMagnitude).FirstOrDefault();
            var mark2 = help ?? nearest;
            if (target != mark2.id || order != 2) OrderAttack(mark2);
        }

        /// <summary>A defending battalion: keep the line, shoot what comes into range, meet whoever closes, the horse falls on
        /// archers and on enemies already locked in fight; then back to the line.</summary>
        private void HoldGround(CustomBattle b, Map map, List<BattleUnit> foes, BattleUnit nearest, float d)
        {
            var c = Center;
            var home = anchor.IsValid ? anchor : CenterCell;
            float fromHome = (c - home.ToVector3Shifted()).magnitude;
            BattleUnit threat = null;
            if (IsMissile)
            {
                skirmish = false;
                if (d <= Range * 0.85f && fromHome < 10f) threat = nearest;
            }
            else if (IsCavalry)
            {
                threat = foes.Where(u => (u.IsMissile || u.Engaged(b)) && (u.Center - home.ToVector3Shifted()).magnitude < 32f)
                    .OrderBy(u => (u.Center - c).sqrMagnitude).FirstOrDefault();
                if (fatigue > 0.8f && !Engaged(b)) threat = null;
            }
            else
            {
                // whoever comes close, or falls on a battalion next to us
                threat = foes.Where(u => (u.Center - c).magnitude < 12f).OrderBy(u => (u.Center - c).sqrMagnitude).FirstOrDefault()
                    ?? foes.Where(u => u.Engaged(b) && (u.Center - home.ToVector3Shifted()).magnitude < 18f
                                       && b.units.Any(fr => fr.side == side && fr != this && fr.Engaged(b) && (fr.Center - u.Center).magnitude < 6f))
                        .OrderBy(u => (u.Center - c).sqrMagnitude).FirstOrDefault();
            }
            if (threat != null)
            {
                // do not chase far from the line
                if ((threat.Center - home.ToVector3Shifted()).magnitude > (IsCavalry ? 36f : 22f) && !Engaged(b)) threat = null;
                else { if (target != threat.id || order != 2) OrderAttack(threat); return; }
            }
            if (Engaged(b)) return;
            if (fromHome > 4f && (order != 1 || dest != home))
            {
                var face = new Vector2(nearest.Center.x - home.x, nearest.Center.z - home.z);
                OrderMove(home, face.sqrMagnitude > 1f ? face : Dir, map);
                return;
            }
            if (order == 2) Halt();
            if (order == 0) Face(nearest);
        }

        private void Face(BattleUnit foe)
        {
            var to = new Vector2(foe.Center.x - Center.x, foe.Center.z - Center.z);
            if (to.sqrMagnitude > 0.1f) { to.Normalize(); dirX = to.x; dirZ = to.y; }
        }
    }

    // =====================================================================================================================
    // The battle interface
    // =====================================================================================================================

    [StaticConstructorOnStartup]
    public static class BattleUI
    {
        private static readonly Texture2D CardTex = ContentFinder<Texture2D>.Get("UI/LR_UnitCard", false);
        private static readonly Texture2D PanelTex = ContentFinder<Texture2D>.Get("UI/LR_ProvPanel", false);
        private static readonly Texture2D TopTex = ContentFinder<Texture2D>.Get("UI/LR_TopBar", false);
        internal static readonly Dictionary<string, Texture2D> Sym = new Dictionary<string, Texture2D>
        {
            { "Spear", ContentFinder<Texture2D>.Get("UI/LR_Sym_Spear", false) }, { "Sword", ContentFinder<Texture2D>.Get("UI/LR_Sym_Sword", false) },
            { "Bow", ContentFinder<Texture2D>.Get("UI/LR_Sym_Bow", false) }, { "Horse", ContentFinder<Texture2D>.Get("UI/LR_Sym_Horse", false) },
        };
        private static readonly Texture2D Green = SolidColorMaterials.NewSolidColorTexture(new Color(0.42f, 0.72f, 0.32f));
        private static readonly Texture2D Red = SolidColorMaterials.NewSolidColorTexture(new Color(0.78f, 0.25f, 0.2f));
        private static readonly Texture2D Ally = SolidColorMaterials.NewSolidColorTexture(new Color(0.35f, 0.55f, 0.85f));
        private static readonly Texture2D Gold = SolidColorMaterials.NewSolidColorTexture(new Color(0.9f, 0.72f, 0.3f));
        private static readonly Texture2D Grey = SolidColorMaterials.NewSolidColorTexture(new Color(0.6f, 0.6f, 0.6f));
        private static readonly Color Bronze = UIStyle.Accent;

        /// <summary>The screen areas the battle interface covered last frame: map clicks there are not passed to the map.</summary>
        private static readonly List<Rect> covered = new List<Rect>(), covering = new List<Rect>();
        private static float lastCardClick; private static int lastCardId = -1;
        public static bool dragging; public static IntVec3 dragStart, dragEnd;
        /// <summary>Set when the right button goes down a second time in quick succession: the order is to run.</summary>
        public static bool dragRun;
        private static float lastDownTime = -9f; private static IntVec3 lastDownCell = IntVec3.Invalid;
        public static bool DoubleClick(Event e, IntVec3 cell)
        {
            float now = Time.realtimeSinceStartup;
            bool dbl = e.clickCount >= 2 || (now - lastDownTime < 0.5f && lastDownCell.IsValid && (cell - lastDownCell).LengthHorizontal < 5f);
            lastDownTime = dbl ? -9f : now; lastDownCell = cell;
            return dbl;
        }

        public static bool MouseOverUI()
        {
            var m = UI.MousePositionOnUIInverted;
            return covered.Any(r => r.Contains(m));
        }
        private static void Cover(Rect r) => covering.Add(r);

        public static List<BattleUnit> Selected(CustomBattle b) =>
            b.Mine.Where(u => !u.Gone && u.men.Any(p => p != null && Find.Selector.IsSelected(p))).ToList();

        public static void SelectUnit(BattleUnit u, bool add)
        {
            if (!add) Find.Selector.ClearSelection();
            Patch_SelectWholeUnit.busy = true;
            try { foreach (var p in u.Alive) if (!Find.Selector.IsSelected(p)) Find.Selector.Select(p, false); }
            finally { Patch_SelectWholeUnit.busy = false; }
        }

        public static BattleUnit UnitAt(CustomBattle b, IntVec3 c, Func<BattleUnit, bool> which)
        {
            BattleUnit best = null; float bd = 2.3f * 2.3f;
            foreach (var u in b.units.Where(which))
                foreach (var p in u.Alive)
                {
                    float d = (p.Position - c).LengthHorizontalSquared;
                    if (d < bd) { bd = d; best = u; }
                }
            return best;
        }

        public static void FormationMenu(CustomBattle b, List<BattleUnit> sel)
        {
            sel = sel.Where(u => !u.Broken).ToList();
            if (sel.Count == 0) return;
            var opts = new List<FloatMenuOption>();
            var common = BattleUnit.FormationsFor(sel[0]).Where(f => sel.All(u => BattleUnit.FormationsFor(u).Contains(f))).ToList();
            foreach (var f in common)
            {
                var ff = f;
                bool on = sel.All(u => u.formation == ff);
                opts.Add(new FloatMenuOption((on ? "✓ " : "") + BattleUnit.FormationLabel(ff) + "  —  " + BattleUnit.FormationTip(ff),
                    () => { foreach (var u in sel) u.SetFormation(ff, Find.CurrentMap); SoundDefOf.Tick_High.PlayOneShotOnCamera(); }));
            }
            Find.WindowStack.Add(new FloatMenu(opts, "Formation"));
        }

        // ------------------------------------------------------------------------------------------------ orders from the map
        /// <summary>Lays the selected units out along a line from a to e (a right-click drag), facing away from where they stand.
        /// A plain click places them side by side, facing the way they march.</summary>
        public static List<(BattleUnit unit, IntVec3 centre, Vector2 dir, int files)> Plan(CustomBattle b, List<BattleUnit> sel, IntVec3 a, IntVec3 e, Map map)
        {
            var res = new List<(BattleUnit, IntVec3, Vector2, int)>();
            if (sel.Count == 0) return res;
            var avg = Vector3.zero;
            foreach (var u in sel) avg += u.Center;
            avg /= sel.Count;
            var line = new Vector2(e.x - a.x, e.z - a.z);
            Vector2 dir, right; float len;
            var mid = new Vector2((a.x + e.x) / 2f, (a.z + e.z) / 2f);
            if (line.magnitude >= 3f)
            {
                len = line.magnitude;
                right = line.normalized;
                dir = new Vector2(right.y, -right.x);
                if (Vector2.Dot(new Vector2(avg.x, avg.z) - mid, dir) > 0f) { dir = -dir; right = -right; }
            }
            else
            {
                dir = new Vector2(e.x - avg.x, e.z - avg.z);
                if (dir.magnitude < 3f) dir = sel[0].Dir;
                dir.Normalize();
                right = new Vector2(dir.y, -dir.x);
                len = -1f;
            }
            var order = sel.OrderBy(u => Vector2.Dot(new Vector2(u.Center.x - avg.x, u.Center.z - avg.z), right)).ToList();
            int totalMen = order.Sum(u => u.AliveCount);
            float total = len > 0f ? len : order.Sum(u => u.Width(u.AliveCount) + 2f);
            float x = -total / 2f;
            foreach (var u in order)
            {
                int n = u.AliveCount;
                float w = len > 0f ? total * n / Mathf.Max(1, totalMen) : u.Width(n) + 2f;
                float sp = (u.formation == Formation.Loose ? 2f : 1f) + (u.IsCavalry ? 1f : 0f);
                int files = len > 0f ? Mathf.Max(1, Mathf.RoundToInt(w / sp)) : -1;
                var c = mid + right * (x + w / 2f);
                res.Add((u, new IntVec3(Mathf.RoundToInt(c.x), 0, Mathf.RoundToInt(c.y)).ClampInsideMap(map), dir, files));
                x += w;
            }
            return res;
        }

        private static float lastOrderTime = -9f;
        private static IntVec3 lastOrderCell = IntVec3.Invalid;

        public static void Command(CustomBattle b, List<BattleUnit> sel, IntVec3 a, IntVec3 e, Map map)
        {
            sel = sel.Where(u => !u.Broken).ToList();
            if (sel.Count == 0) return;
            // as in Total War: one right-click, the men walk; a double right-click, they run
            bool dbl = dragRun; dragRun = false;
            foreach (var u in sel) u.run = dbl;
            if ((e - a).LengthHorizontal < 3f && b.siege)
            {
                // a ram: the first infantry unit selected takes it
                var ram = SiegeBattle.RamAt(b, e);
                if (ram != null && ram.side == b.PlayerSide)
                {
                    var crew = sel.FirstOrDefault(u => u.IsInfantry && !u.general) ?? sel.FirstOrDefault(u => u.IsInfantry);
                    if (crew != null)
                    {
                        SiegeBattle.Assign(b, ram, crew);
                        Messages.Message(crew.ShortLabel + " take the battering ram. Right-click the gate or an enemy to push it to the gate.", MessageTypeDefOf.SilentInput, false);
                        SoundDefOf.Tick_High.PlayOneShotOnCamera();
                        return;
                    }
                }
                // the gate or the wall: onagers shoot at it, a ram crew pushes for the gate. A click near it is enough:
                // the gate within six cells, else the nearest piece of wall within four
                var ed = sel.Any(u => u.IsEngine) ? SiegeBattle.FortNear(b, e, map) : (e.InBounds(map) ? e.GetEdifice(map) : null);
                if (ed != null && SiegeBattle.IsFortification(ed) && ed.Faction != Faction.OfPlayer)
                {
                    bool any = false;
                    foreach (var u in sel)
                    {
                        var o = u.IsEngine ? SiegeBattle.OnagerOf(b, u) : null;
                        if (o != null) { u.Halt(); o.fireCell = ed.Position; u.order = 3; any = true; }
                        else if (SiegeBattle.RamOf(b, u) != null) { u.order = 2; u.target = -1; any = true; }
                    }
                    if (any) { SoundDefOf.Tick_High.PlayOneShotOnCamera(); return; }
                }
            }
            if ((e - a).LengthHorizontal < 3f)
            {
                var foe = UnitAt(b, e, u => u.side != b.PlayerSide && !u.Gone);
                if (foe != null) { foreach (var u in sel) u.OrderAttack(foe); SoundDefOf.Tick_High.PlayOneShotOnCamera(); return; }
                var own = UnitAt(b, e, u => u.player && !u.Gone);
                if (own != null && sel.Contains(own)) { FormationMenu(b, sel); return; }
            }
            foreach (var (u, c, d, f) in Plan(b, sel, a, e, map)) u.OrderMove(c, d, map, f);
            SoundDefOf.Tick_Low.PlayOneShotOnCamera();
        }

        /// <summary>Drawn on the map itself: where the selected units will stand, whom they attack, how far the archers shoot.</summary>
        public static void DrawWorld(CustomBattle b, Map map)
        {
            var sel = Selected(b);
            foreach (var u in sel)
            {
                var c = u.CenterCell;
                if (u.IsMissile)
                {
                    float r = Mathf.Min(u.Range, GenRadial.MaxRadialPatternRadius - 1f);
                    if (r > 1f) GenDraw.DrawRadiusRing(c, r, new Color(1f, 0.82f, 0.3f));
                }
                if (u.order == 1)
                {
                    var cells = u.Slots.ToList();
                    if (cells.Count > 0) GenDraw.DrawFieldEdges(cells, new Color(0.45f, 0.85f, 0.4f));
                }
                if (u.order == 2)
                {
                    var t = b.UnitById(u.target);
                    if (t != null && !t.Gone) GenDraw.DrawLineBetween(u.Center, t.Center, SimpleColor.Red);
                }
            }
            if (dragging && sel.Count > 0 && (dragEnd - dragStart).LengthHorizontal >= 3f)
            {
                var ghost = new List<IntVec3>();
                foreach (var (u, c, d, f) in Plan(b, sel, dragStart, dragEnd, map)) ghost.AddRange(u.Cells(c, d, map, u.AliveCount, f));
                GenDraw.DrawFieldEdges(ghost, Color.white);
            }
        }

        public static void OnGUI(CustomBattle b)
        {
            if (b == null) return;
            covering.Clear();
            try
            {
                if (Find.MainTabsRoot.OpenTab == MainButtonDefOf.Inspect) Find.MainTabsRoot.EscapeCurrentTab(false);
                var map = Find.CurrentMap;
                if (dragging) dragEnd = UI.MouseCell();
                if (map != null && !WorldRendererUtility.WorldRendered) Banners(b, map);
                TopBar(b);
                var sel = Selected(b);
                Cards(b, sel, map);
                Details(b, sel);
                TimeControls(b);
                Keys(b, sel, map);
                SiegeBattle.HoverInfo(b, map);
            }
            catch (Exception e) { Log.ErrorOnce("[Age of Migrations] battle interface: " + e, 77312); }
            covered.Clear(); covered.AddRange(covering);
        }

        // ------------------------------------------------------------------------------------------------ banners
        private static void Banners(CustomBattle b, Map map)
        {
            var sel = Selected(b);
            foreach (var u in b.units)
            {
                if (u.Gone) continue;
                var pos = u.Center; pos.z += 2.2f;
                Vector2 s = pos.MapToUIPosition();
                var r = new Rect(s.x - 13f, s.y - 34f, 26f, 30f);
                if (r.xMax < 0 || r.x > UI.screenWidth || r.yMax < 0 || r.y > UI.screenHeight) continue;
                bool mine = u.player, friend = u.side == b.PlayerSide;
                var col = (u.origin ?? u.faction)?.Color ?? Color.gray;
                Widgets.DrawBoxSolid(r, u.routing ? new Color(0.4f, 0.08f, 0.06f, 0.9f) : new Color(0.08f, 0.07f, 0.06f, 0.85f));
                Widgets.DrawBoxSolid(new Rect(r.x + 2f, r.y + 2f, r.width - 4f, 6f), col);
                if (Sym.TryGetValue(u.Symbol, out var st) && st != null) GUI.DrawTexture(new Rect(r.x + 3f, r.y + 8f, 20f, 20f), st);
                GUI.color = mine ? (sel.Contains(u) ? new Color(1f, 0.85f, 0.35f) : Bronze) : friend ? new Color(0.45f, 0.65f, 1f) : new Color(0.9f, 0.3f, 0.25f);
                Widgets.DrawBox(r, sel.Contains(u) ? 2 : 1);
                if (u.general) { Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleCenter; Widgets.Label(new Rect(r.x, r.y - 14f, r.width, 14f), "★"); Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small; }
                GUI.color = Color.white;
                Widgets.FillableBar(new Rect(r.x, r.yMax + 1f, r.width, 4f), (float)u.AliveCount / Mathf.Max(1, u.size), mine ? Green : friend ? Ally : Red, BaseContent.BlackTex, false);
                GUI.color = u.MoraleColor;
                Widgets.FillableBar(new Rect(r.x, r.yMax + 6f, r.width, 3f), u.morale / 100f, BaseContent.WhiteTex, BaseContent.BlackTex, false);
                GUI.color = Color.white;
                if (u.routing)
                {
                    Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.UpperCenter; GUI.color = new Color(1f, 0.45f, 0.35f);
                    Widgets.Label(new Rect(r.x - 30f, r.yMax + 9f, r.width + 60f, 16f), u.shattered ? "SHATTERED" : "ROUTING");
                    GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
                }
                var hit = new Rect(r.x, r.y, r.width, r.height + 9f);
                Cover(hit);
                var uu = u;
                TooltipHandler.TipRegion(hit, () => Tip(b, uu), u.id * 31 + 7);
                var e = Event.current;
                if (e.type == EventType.MouseDown && Mouse.IsOver(hit))
                {
                    if (e.button == 0 && mine) { SelectUnit(u, e.shift); e.Use(); }
                    else if (e.button == 1 && mine && sel.Contains(u)) { FormationMenu(b, sel); e.Use(); }
                    else if (e.button == 1 && !friend && sel.Count > 0) { bool run = BattleUI.DoubleClick(e, u.CenterCell); foreach (var m in sel) { m.run = run; m.OrderAttack(u); } SoundDefOf.Tick_High.PlayOneShotOnCamera(); e.Use(); }
                }
            }
        }

        private static string Tip(CustomBattle b, BattleUnit u)
        {
            var s = $"{u.Label}\n{(u.origin ?? u.faction)?.Name}\n\n{u.AliveCount}/{u.size} men  ·  {u.OrderText(b)}\nMorale: {u.MoraleText}  ·  {u.FatigueText}\nFormation: {BattleUnit.FormationLabel(u.formation)}";
            if (u.ammoMax > 0) s += $"\nAmmunition: {u.ammo}/{u.ammoMax}";
            s += $"\nKills: {u.Kills}";
            if (u.player) s += "\n\nClick to select. With it selected, right-click it for formations.";
            else if (u.side != b.PlayerSide) s += "\n\nRight-click with your units selected to attack it.";
            return s;
        }

        // ------------------------------------------------------------------------------------------------ balance of power
        private static void TopBar(CustomBattle b)
        {
            const float W = 620f, H = 62f;
            var r = new Rect((UI.screenWidth - W) / 2f, 4f, W, H);
            Cover(r);
            if (TopTex != null) GUI.DrawTexture(r, TopTex); else Page_ChooseFaction.Panel(r);
            float ours = b.SideStrength(b.PlayerSide), theirs = b.SideStrength(1 - b.PlayerSide);
            int menOurs = b.units.Where(u => u.side == b.PlayerSide && !u.routing).Sum(u => u.AliveCount);
            int menTheirs = b.units.Where(u => u.side != b.PlayerSide && !u.routing).Sum(u => u.AliveCount);
            var me = b.Mine.FirstOrDefault()?.origin;
            var foe = b.Enemies.FirstOrDefault()?.origin;
            if (me != null) { GUI.color = me.Color; GUI.DrawTexture(new Rect(r.x + 26f, r.y + 10f, 36f, 36f), me.def.FactionIcon, ScaleMode.ScaleToFit); }
            if (foe != null) { GUI.color = foe.Color; GUI.DrawTexture(new Rect(r.xMax - 62f, r.y + 10f, 36f, 36f), foe.def.FactionIcon, ScaleMode.ScaleToFit); }
            GUI.color = Color.white;
            var bar = new Rect(r.x + 76f, r.y + 22f, W - 152f, 14f);
            Widgets.DrawBoxSolid(bar, Color.black);
            float frac = ours + theirs > 0 ? ours / (ours + theirs) : 0.5f;
            GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * frac, bar.height), Green);
            GUI.DrawTexture(new Rect(bar.x + bar.width * frac, bar.y, bar.width * (1f - frac), bar.height), Red);
            GUI.color = Bronze; Widgets.DrawBox(bar, 1); GUI.color = Color.white;
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.MiddleLeft; Widgets.Label(new Rect(bar.x, bar.yMax, 200f, 22f), $"{menOurs} men");
            Text.Anchor = TextAnchor.MiddleRight; Widgets.Label(new Rect(bar.xMax - 200f, bar.yMax, 200f, 22f), $"{menTheirs} men");
            int secs = b.siege ? b.TimeLeft / 60 : Mathf.Max(0, (b.Tick - b.startTick) / 60);
            Text.Anchor = TextAnchor.MiddleCenter; GUI.color = b.siege && secs < 60 ? new Color(1f, 0.5f, 0.4f) : Bronze;
            Widgets.Label(new Rect(bar.x, bar.yMax, bar.width, 22f), b.siege ? $"{secs / 60}:{secs % 60:00} left" : $"{secs / 60}:{secs % 60:00}");
            if (b.siege && b.zone.IsValid)
            {
                // who holds the heart of the town
                var zr = new Rect(r.x + 150f, r.yMax + 2f, W - 300f, 20f);
                Widgets.DrawBoxSolid(zr, new Color(0f, 0f, 0f, 0.6f));
                float f = b.capture / (float)CustomBattle.CaptureNeed;
                GUI.DrawTexture(new Rect(zr.x + 2f, zr.y + 2f, (zr.width - 4f) * f, zr.height - 4f), b.playerAttacks ? Green : Red);
                GUI.color = Bronze; Widgets.DrawBox(zr, 1);
                Text.Font = GameFont.Tiny; GUI.color = Color.white;
                Widgets.Label(zr, f <= 0f ? "The heart of the town is held by its defenders" : $"The attackers are taking the heart of the town: {Mathf.RoundToInt(f * 100)}%");
                Text.Font = GameFont.Small;
                TooltipHandler.TipRegion(zr, "Attackers standing in the golden ring with no defender in it take the town bit by bit. Defenders in the ring win it back. If the time runs out while the garrison still stands, the town has held.");
            }
            Widgets.Label(new Rect(bar.x, r.y + 1f, bar.width, 22f), b.playerAttacks ? "You are attacking" : "You are defending");
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
            TooltipHandler.TipRegion(bar, "The balance of power: the strength and spirit of the units still fighting on each side.");
        }

        // ------------------------------------------------------------------------------------------------ unit cards and orders
        private static void Cards(CustomBattle b, List<BattleUnit> sel, Map map)
        {
            var mine = b.Mine.ToList();
            if (mine.Count == 0) return;
            const float cw = 76f, ch = 112f, gap = 6f;
            float pw = mine.Count * (cw + gap) - gap + 32f;
            var panel = new Rect((UI.screenWidth - pw) / 2f, UI.screenHeight - ch - 30f, pw, ch + 26f);
            Cover(panel);
            if (PanelTex != null) GUI.DrawTexture(panel, PanelTex); else Page_ChooseFaction.Panel(panel);
            for (int i = 0; i < mine.Count; i++)
            {
                var u = mine[i];
                var r = new Rect(panel.x + 16f + i * (cw + gap), panel.y + 12f, cw, ch);
                if (CardTex != null) GUI.DrawTexture(r, CardTex); else Widgets.DrawBoxSolid(r, new Color(0.2f, 0.17f, 0.13f));
                var face = u.Alive.FirstOrDefault() ?? u.men.FirstOrDefault();
                if (face != null)
                    GUI.DrawTexture(new Rect(r.x + 4f, r.y + 6f, cw - 8f, cw - 2f), PortraitsCache.Get(face, new Vector2(cw - 8f, cw - 2f), Rot4.South, default(Vector3), 1.05f));
                if (Sym.TryGetValue(u.Symbol, out var st) && st != null) GUI.DrawTexture(new Rect(r.xMax - 24f, r.y + 3f, 21f, 21f), st);
                if (u.general) { Text.Font = GameFont.Small; GUI.color = new Color(1f, 0.85f, 0.35f); Widgets.Label(new Rect(r.x + 5f, r.y + 2f, 20f, 22f), "★"); GUI.color = Color.white; }
                Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.UpperCenter;
                Widgets.Label(new Rect(r.x + 1f, r.y + cw - 1f, r.width - 2f, 16f), $"{u.AliveCount}  {u.ShortLabel}".Truncate(cw - 4f));
                Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
                Widgets.FillableBar(new Rect(r.x + 5f, r.yMax - 20f, r.width - 10f, 6f), (float)u.AliveCount / Mathf.Max(1, u.size), Green, BaseContent.BlackTex, false);
                GUI.color = u.MoraleColor;
                Widgets.FillableBar(new Rect(r.x + 5f, r.yMax - 13f, r.width - 10f, 4f), u.morale / 100f, BaseContent.WhiteTex, BaseContent.BlackTex, false);
                GUI.color = Color.white;
                if (u.ammoMax > 0) Widgets.FillableBar(new Rect(r.x + 5f, r.yMax - 8f, r.width - 10f, 3f), (float)u.ammo / u.ammoMax, Gold, BaseContent.BlackTex, false);
                if (u.Gone || u.routing)
                {
                    Widgets.DrawBoxSolid(r, new Color(u.routing && !u.Gone ? 0.35f : 0f, 0f, 0f, 0.55f));
                    Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = new Color(1f, 0.5f, 0.4f);
                    Widgets.Label(r, u.Gone ? "DESTROYED" : u.shattered ? "SHATTERED" : "ROUTING");
                    GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
                }
                if (sel.Contains(u)) { GUI.color = new Color(1f, 0.85f, 0.35f); Widgets.DrawBox(r.ExpandedBy(2f), 2); GUI.color = Color.white; }
                else if (Mouse.IsOver(r)) Widgets.DrawHighlight(r);
                var uu = u;
                TooltipHandler.TipRegion(r, () => Tip(b, uu) + "\nDouble-click to look at it. Right-click for formations.", u.id * 31 + 9);
                if (!u.Gone && Event.current.type == EventType.MouseDown && Event.current.button == 1 && Mouse.IsOver(r))
                {
                    if (!sel.Contains(u)) SelectUnit(u, false);
                    FormationMenu(b, Selected(b));
                    Event.current.Use();
                }
                if (!u.Gone && Widgets.ButtonInvisible(r))
                {
                    SelectUnit(u, Event.current.shift);
                    if (lastCardId == u.id && Time.realtimeSinceStartup - lastCardClick < 0.35f) CameraJumper.TryJump(u.Alive[0]);
                    lastCardId = u.id; lastCardClick = Time.realtimeSinceStartup;
                    SoundDefOf.Tick_High.PlayOneShotOnCamera();
                }
            }

            // the orders, above the cards
            bool any = sel.Count > 0;
            var gen = sel.FirstOrDefault(u => u.general);
            bool missiles = any && sel.Any(u => u.ammoMax > 0);
            bool allRun = any && sel.All(u => u.run), allSk = any && sel.All(u => u.skirmish);
            bool fireOn = any && sel.All(u => u.Alive.All(p => p.drafter?.FireAtWill != false));
            var buttons = new List<(string label, string tip, Action act, bool on)>
            {
                ("Halt (H)", "Stop where they stand.", () => { foreach (var u in sel) u.Halt(); }, any),
                ("Charge (C)", "Attack the nearest enemy unit.", () => Charge(b, sel), any),
                ("Formation (F)", "Line, loose order, shield wall, testudo, square or wedge. Also: right-click a selected unit.", () => FormationMenu(b, sel), any),
                (allRun ? "Walk (R)" : "Run (R)", "Running is quicker but tires the men. A single right-click order walks; a double right-click runs.", () => { foreach (var u in sel) u.run = !allRun; }, any),
                (allSk ? "Stand (S)" : "Skirmish (S)", "Missile troops fall back from enemies that come too close.", () => { foreach (var u in sel) u.skirmish = !allSk; }, missiles),
                (fireOn ? "Hold fire" : "Fire at will", "Whether missile troops shoot at enemies in range on their own.",
                    () => { foreach (var u in sel) foreach (var p in u.Alive) if (p.drafter != null) p.drafter.FireAtWill = !fireOn; }, missiles),
                (gen != null && b.Tick < gen.rallyReady ? $"Rally ({Mathf.CeilToInt((gen.rallyReady - b.Tick) / 60f)} s)" : "Rally (G)", gen == null ? "Select your general (★) to rally the men." : b.Tick < gen.rallyReady ? $"The general can rally again in {(gen.rallyReady - b.Tick) / 60} s." : "The general rallies wavering and routing units within 30 cells.",
                    () => gen?.Rally(b), gen != null && b.Tick >= gen.rallyReady),
                ("Select all", "Select your whole army (Ctrl+A).", () => { Find.Selector.ClearSelection(); foreach (var u in b.Mine) if (!u.Gone) SelectUnit(u, true); }, true),
            };
            var row = new Rect(0f, panel.y - 34f, Mathf.Max(panel.width, 840f), 30f);
            row.x = (UI.screenWidth - row.width) / 2f;
            Cover(row);
            float bw = (row.width - (buttons.Count - 1) * 4f) / buttons.Count;
            for (int i = 0; i < buttons.Count; i++)
            {
                var br = new Rect(row.x + i * (bw + 4f), row.y, bw, row.height);
                TooltipHandler.TipRegion(br, buttons[i].tip);
                if (UIStyle.Button(br, buttons[i].label, true, true, buttons[i].on) && buttons[i].on) { buttons[i].act(); SoundDefOf.Click.PlayOneShotOnCamera(); }
            }
        }

        /// <summary>The panel of the selected unit, bottom left, as in Attila.</summary>
        private static void Details(CustomBattle b, List<BattleUnit> sel)
        {
            if (sel.Count == 0) return;
            var r = new Rect(12f, UI.screenHeight - 206f, 300f, 194f);
            Cover(r);
            Page_ChooseFaction.Panel(r);
            var inner = r.ContractedBy(12f);
            if (sel.Count > 1)
            {
                Text.Font = GameFont.Medium; Widgets.Label(new Rect(inner.x, inner.y, inner.width, 30f), $"{sel.Count} units selected");
                Text.Font = GameFont.Small; GUI.color = Bronze;
                Widgets.Label(new Rect(inner.x, inner.y + 34f, inner.width, 130f),
                    $"{sel.Sum(u => u.AliveCount)} men\nMorale: {sel.Average(u => u.morale):F0}\nKills: {sel.Sum(u => u.Kills)}\n\nRight-click-drag on the ground to draw the line they form up on.");
                GUI.color = Color.white;
                return;
            }
            var x = sel[0];
            if (Sym.TryGetValue(x.Symbol, out var st) && st != null) GUI.DrawTexture(new Rect(inner.x, inner.y, 30f, 30f), st);
            Text.Font = GameFont.Small;
            Widgets.Label(new Rect(inner.x + 36f, inner.y, inner.width - 36f, 22f), x.Label.Truncate(inner.width - 36f));
            GUI.color = Bronze; Text.Font = GameFont.Tiny;
            Widgets.Label(new Rect(inner.x + 36f, inner.y + 18f, inner.width - 36f, 16f), $"{x.def?.kind}  ·  {BattleUnit.FormationLabel(x.formation)}  ·  {(x.run ? "running" : "walking")}{(x.skirmish ? "  ·  skirmish" : "")}{(SiegeBattle.RamOf(b, x) != null ? "  ·  pushing a ram" : "")}{(x.IsEngine && SiegeBattle.OnagerOf(b, x) is Onager og ? $"  ·  {og.stones} stones left" : "")}");
            Text.Font = GameFont.Small; GUI.color = Color.white;
            float y = inner.y + 40f;
            void Bar(string label, float f, Texture2D tex, string value)
            {
                Widgets.Label(new Rect(inner.x, y, 80f, 22f), label);
                Widgets.FillableBar(new Rect(inner.x + 82f, y + 5f, inner.width - 160f, 12f), Mathf.Clamp01(f), tex, BaseContent.BlackTex, false);
                Text.Anchor = TextAnchor.MiddleRight; Widgets.Label(new Rect(inner.xMax - 76f, y, 76f, 22f), value); Text.Anchor = TextAnchor.UpperLeft;
                y += 24f;
            }
            Bar("Men", (float)x.AliveCount / Mathf.Max(1, x.size), Green, $"{x.AliveCount}/{x.size}");
            GUI.color = x.MoraleColor; Bar("Morale", x.morale / 100f, BaseContent.WhiteTex, x.MoraleText); GUI.color = Color.white;
            Bar("Fatigue", x.fatigue, Grey, x.FatigueText);
            if (x.ammoMax > 0) Bar("Ammo", (float)x.ammo / x.ammoMax, Gold, $"{x.ammo}");
            GUI.color = Bronze;
            Widgets.Label(new Rect(inner.x, y, inner.width, 22f), $"Kills: {x.Kills}   ·   {x.OrderText(b)}");
            GUI.color = Color.white;
        }

        private static void Charge(CustomBattle b, List<BattleUnit> sel)
        {
            foreach (var u in sel)
            {
                var c = u.Center;
                var foe = b.FoesOf(u).Where(e => !e.Broken).OrderBy(e => (e.Center - c).sqrMagnitude).FirstOrDefault();
                if (foe != null) u.OrderAttack(foe);
            }
            SoundDefOf.Tick_High.PlayOneShotOnCamera();
        }

        // ------------------------------------------------------------------------------------------------ time
        private static readonly TimeSpeed[] Speeds = { TimeSpeed.Paused, TimeSpeed.Normal, TimeSpeed.Fast, TimeSpeed.Superfast };
        private static void TimeControls(CustomBattle b)
        {
            var r = new Rect(UI.screenWidth - 196f, UI.screenHeight - 84f, 184f, 72f);
            Cover(r);
            Page_ChooseFaction.Panel(r);
            for (int i = 0; i < Speeds.Length; i++)
            {
                var br = new Rect(r.x + 10f + i * 42f, r.y + 8f, 38f, 26f);
                if (Find.TickManager.CurTimeSpeed == Speeds[i]) Widgets.DrawBoxSolid(br, new Color(0.55f, 0.4f, 0.15f, 0.8f));
                var tex = TexButton.SpeedButtonTextures[(int)Speeds[i]];
                if (Widgets.ButtonImage(br.ContractedBy(3f), tex)) { Find.TickManager.CurTimeSpeed = Speeds[i]; SoundDefOf.Click.PlayOneShotOnCamera(); }
            }
            if (UIStyle.Button(new Rect(r.x + 10f, r.y + 40f, r.width - 20f, 24f), b.over ? "Battle results" : "Concede the battle"))
            {
                if (b.over) Find.WindowStack.Add(new Dialog_BattleResults(b));
                else Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("Concede the battle?", () => b.Finish(false), true));
            }
        }

        private static void Keys(CustomBattle b, List<BattleUnit> sel, Map map)
        {
            var e = Event.current;
            if (KeyBindingDefOf.TogglePause.KeyDownEvent) { Find.TickManager.TogglePaused(); e.Use(); return; }
            if (KeyBindingDefOf.TimeSpeed_Normal.KeyDownEvent) { Find.TickManager.CurTimeSpeed = TimeSpeed.Normal; e.Use(); return; }
            if (KeyBindingDefOf.TimeSpeed_Fast.KeyDownEvent) { Find.TickManager.CurTimeSpeed = TimeSpeed.Fast; e.Use(); return; }
            if (KeyBindingDefOf.TimeSpeed_Superfast.KeyDownEvent) { Find.TickManager.CurTimeSpeed = TimeSpeed.Superfast; e.Use(); return; }
            if (e.type != EventType.KeyDown || Find.WindowStack.WindowsForcePause) return;
            if (e.keyCode == KeyCode.A && e.control) { Find.Selector.ClearSelection(); foreach (var u in b.Mine) if (!u.Gone) SelectUnit(u, true); e.Use(); return; }
            if (sel.Count == 0) return;
            switch (e.keyCode)
            {
                case KeyCode.H: foreach (var u in sel) u.Halt(); break;
                case KeyCode.C: Charge(b, sel); break;
                case KeyCode.F: FormationMenu(b, sel); break;
                case KeyCode.R: { bool r = sel.All(u => u.run); foreach (var u in sel) u.run = !r; break; }
                case KeyCode.S: { bool s = sel.All(u => u.skirmish); foreach (var u in sel) u.skirmish = !s; break; }
                case KeyCode.G: sel.FirstOrDefault(u => u.general)?.Rally(b); break;
                default: return;
            }
            e.Use();
        }
    }

    /// <summary>The end of the battle: how decisive it was, and what each side lost.</summary>
    public class Dialog_BattleResults : Window
    {
        private readonly CustomBattle b;
        private Vector2 scroll;
        public Dialog_BattleResults(CustomBattle b) { this.b = b; forcePause = true; doCloseX = true; absorbInputAroundWindow = true; }
        public override Vector2 InitialSize => new Vector2(780f, 640f);

        public override void DoWindowContents(Rect inRect)
        {
            UIStyle.WindowBg(this, inRect, Margin);
            Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = b.won ? new Color(1f, 0.85f, 0.45f) : new Color(1f, 0.5f, 0.4f);
            Widgets.Label(new Rect(0f, 0f, inRect.width, 40f), b.ResultTitle);
            GUI.color = Color.white; Text.Font = GameFont.Small;
            int secs = Mathf.Max(0, (b.endTick - b.startTick) / 60);
            Widgets.Label(new Rect(0f, 40f, inRect.width, 24f), $"The battle lasted {secs / 60}:{secs % 60:00}.");
            Text.Anchor = TextAnchor.UpperLeft;

            float y = 76f;
            for (int side = 0; side < 2; side++)
            {
                bool ours = side == b.PlayerSide;
                var list = b.units.Where(u => u.side == side).ToList();
                int start = list.Sum(u => u.size);
                int standing = list.Sum(u => u.routing ? 0 : u.AliveCount);
                int fled = list.Sum(u => u.men.Count(p => p != null && !p.Dead && !p.Spawned) + (u.routing ? u.AliveCount : 0));
                int fallen = Mathf.Max(0, start - standing - fled);
                GUI.color = ours ? new Color(0.55f, 0.85f, 0.45f) : new Color(0.95f, 0.45f, 0.38f);
                Widgets.Label(new Rect(0f, y, inRect.width, 24f), (ours ? "Your side" : "The enemy") + (side == 0 ? " (attackers)" : " (defenders)"));
                GUI.color = Color.white;
                Widgets.Label(new Rect(20f, y + 22f, inRect.width, 24f), $"{start} men at the start   ·   {fallen} fallen   ·   {fled} fled   ·   {standing} still standing   ·   {list.Sum(u => u.Kills)} kills");
                y += 56f;
            }

            Widgets.DrawLineHorizontal(0f, y, inRect.width);
            y += 8f;
            Widgets.Label(new Rect(0f, y, 300f, 24f), "Your units");
            y += 26f;
            var mine = b.Mine.ToList();
            var outer = new Rect(0f, y, inRect.width, inRect.height - y - 50f);
            var view = new Rect(0f, 0f, outer.width - 16f, mine.Count * 30f);
            Widgets.BeginScrollView(outer, ref scroll, view);
            for (int i = 0; i < mine.Count; i++)
            {
                var u = mine[i];
                var r = new Rect(0f, i * 30f, view.width, 28f);
                if (i % 2 == 0) Widgets.DrawLightHighlight(r);
                if (BattleUI.Sym.TryGetValue(u.Symbol, out var st) && st != null) GUI.DrawTexture(new Rect(r.x + 4f, r.y + 2f, 24f, 24f), st);
                Text.Anchor = TextAnchor.MiddleLeft;
                Widgets.Label(new Rect(r.x + 36f, r.y, 290f, r.height), u.Label);
                Widgets.Label(new Rect(r.x + 330f, r.y, 120f, r.height), $"{u.AliveCount}/{u.size} men");
                Widgets.Label(new Rect(r.x + 450f, r.y, 90f, r.height), $"{u.Kills} kills");
                Widgets.Label(new Rect(r.x + 540f, r.y, 180f, r.height), u.Gone ? "destroyed" : u.shattered ? "shattered" : u.routing ? "routed" : u.MoraleText.ToLower());
                Text.Anchor = TextAnchor.UpperLeft;
            }
            Widgets.EndScrollView();

            if (UIStyle.Button(new Rect(0f, inRect.height - 40f, 220f, 40f), "Stay on the field")) Close();
            if (CampaignBattle.Fighting)
            {
                if (UIStyle.Button(new Rect(inRect.width - 280f, inRect.height - 40f, 280f, 40f), "Return to the campaign map")) { Close(); CampaignBattle.Conclude(); }
            }
            else if (UIStyle.Button(new Rect(inRect.width - 220f, inRect.height - 40f, 220f, 40f), "Main menu")) GenScene.GoToMainMenu();
        }
    }

    // ---------------------------------------------------------------------------------------------------- patches

    /// <summary>Clicking one man of your unit selects the whole unit.</summary>
    [HarmonyPatch(typeof(Selector), nameof(Selector.Select))]
    public static class Patch_SelectWholeUnit
    {
        public static bool busy;
        public static void Postfix(object __0)
        {
            if (busy || !CustomBattle.Active || !(__0 is Pawn p)) return;
            var u = CustomBattle.Get.UnitOf(p);
            if (u == null || !u.player) return;
            busy = true;
            try { foreach (var m in u.Alive) if (m != p && !Find.Selector.IsSelected(m)) Find.Selector.Select(m, false); }
            finally { busy = false; }
        }
    }

    /// <summary>Right-click (or right-click-drag) orders units instead of single men; clicks on the battle interface do not reach the map.</summary>
    [HarmonyPatch(typeof(Selector), nameof(Selector.SelectorOnGUI))]
    public static class Patch_BattleClicks
    {
        public static bool Prefix()
        {
            if (!CustomBattle.Active) return true;
            var e = Event.current;
            var b = CustomBattle.Get;
            var map = Find.CurrentMap;
            if (BattleUI.dragging)
            {
                // the order is given when the right button comes up; Unity does not always pass that event on, so ask the mouse itself
                if (!Input.GetMouseButton(1) || (e.rawType == EventType.MouseUp && e.button == 1))
                {
                    BattleUI.dragging = false;
                    var sel = BattleUI.Selected(b);
                    var end = UI.MouseCell();
                    if (map != null && sel.Count > 0 && BattleUI.dragStart.InBounds(map))
                        BattleUI.Command(b, sel, BattleUI.dragStart, end.InBounds(map) ? end : BattleUI.dragStart, map);
                    if (e.isMouse) e.Use();
                    return false;
                }
                if (e.isMouse) { e.Use(); return false; }
                return true;
            }
            if (e.isMouse && BattleUI.MouseOverUI()) return false;
            if (e.type == EventType.MouseDown && e.button == 1 && map != null)
            {
                if (BattleUI.Selected(b).Count > 0)
                {
                    var cell = UI.MouseCell();
                    if (cell.InBounds(map)) { BattleUI.dragRun = BattleUI.DoubleClick(e, cell); BattleUI.dragging = true; BattleUI.dragStart = cell; BattleUI.dragEnd = cell; }
                    e.Use();
                    return false;
                }
            }
            return true;
        }
    }

    /// <summary>Missile troops carry a limited store of arrows and javelins, counted per unit.</summary>
    [HarmonyPatch(typeof(Verb_LaunchProjectile), "TryCastShot")]
    public static class Patch_BattleAmmo
    {
        public static bool Prefix(Verb_LaunchProjectile __instance, ref bool __result)
        {
            if (!CustomBattle.Active) return true;
            var u = CustomBattle.Get.UnitOf(__instance.CasterPawn);
            if (u == null || u.ammoMax <= 0 || u.ammo > 0) return true;
            __result = false;
            return false;
        }

        public static void Postfix(Verb_LaunchProjectile __instance, bool __result)
        {
            if (!__result || !CustomBattle.Active) return;
            var u = CustomBattle.Get.UnitOf(__instance.CasterPawn);
            if (u == null || u.ammoMax <= 0) return;
            u.ammo = Mathf.Max(0, u.ammo - 1);
            if (u.ammo == 0)
            {
                foreach (var p in u.Alive) if (p.drafter != null) p.drafter.FireAtWill = false;
                if (u.player) Messages.Message($"{u.ShortLabel} are out of ammunition and will fight hand to hand.", MessageTypeDefOf.CautionInput, false);
            }
        }
    }

    /// <summary>No inspector window, colonist bar or alerts during a battle: the battle interface replaces them.</summary>
    [HarmonyPatch(typeof(MainTabsRoot), nameof(MainTabsRoot.SetCurrentTab))]
    public static class Patch_BattleNoInspector
    {
        public static bool Prefix(MainButtonDef __0) => !(CustomBattle.Active && __0 == MainButtonDefOf.Inspect);
    }

    [HarmonyPatch(typeof(ColonistBar), nameof(ColonistBar.ColonistBarOnGUI))]
    public static class Patch_BattleNoColonistBar
    {
        public static bool Prefix() => !CustomBattle.Active;
    }

    [HarmonyPatch(typeof(AlertsReadout), nameof(AlertsReadout.AlertsReadoutOnGUI))]
    public static class Patch_BattleNoAlerts
    {
        public static bool Prefix() => !CustomBattle.Active;
    }

    /// <summary>No vanilla command buttons (draft, attack, mount) during a battle: units are commanded through the battle bar.</summary>
    [HarmonyPatch]
    public static class Patch_BattleNoGizmos
    {
        private static System.Reflection.MethodBase TargetMethod() =>
            AccessTools.Method(AccessTools.TypeByName("InspectGizmoGrid") ?? AccessTools.TypeByName("RimWorld.InspectGizmoGrid"), "DrawInspectGizmoGridFor")
            ?? AccessTools.Method(typeof(GizmoGridDrawer), nameof(GizmoGridDrawer.DrawGizmoGrid));
        private static bool Prepare() => TargetMethod() != null;
        public static bool Prefix(object[] __args)
        {
            if (!CustomBattle.Active && !(WorldComponent_Campaign.Active && WorldRendererUtility.WorldRendered)) return true;
            for (int i = 0; i < __args.Length; i++) if (__args[i] is Gizmo) __args[i] = null;
            return false;
        }
    }

    /// <summary>Horsemen ride: a horse is drawn under every man of a cavalry unit, and the rider sits on its back.</summary>
    [HarmonyPatch(typeof(PawnRenderer), nameof(PawnRenderer.DynamicDrawPhaseAt))]
    public static class Patch_DrawMounted
    {
        private static readonly AccessTools.FieldRef<PawnRenderer, Pawn> PawnOf = AccessTools.FieldRefAccess<PawnRenderer, Pawn>("pawn");
        private static Graphic horse;
        private static bool looked;

        /// <summary>Rebuilt on the main thread and swapped in whole, since pawns are partly drawn on worker threads.</summary>
        public static volatile HashSet<Pawn> Riders = new HashSet<Pawn>();
        public static void Refresh(CustomBattle b)
        {
            var set = new HashSet<Pawn>();
            if (b != null) foreach (var u in b.units) if (u.IsCavalry) foreach (var m in u.men) if (m != null) set.Add(m);
            Riders = set;
        }

        public static bool Mounted(Pawn p) => p != null && Riders.Contains(p) && !p.Dead && !p.Downed && p.Spawned;

        public static void Prefix(PawnRenderer __instance, DrawPhase __0, ref Vector3 __1)
        {
            var p = PawnOf(__instance);
            if (!Mounted(p)) return;
            var rot = p.Rotation;
            if (__0 == DrawPhase.Draw)
            {
                if (!looked)
                {
                    looked = true;
                    var kind = DefDatabase<PawnKindDef>.GetNamedSilentFail("Horse") ?? DefDatabase<PawnKindDef>.GetNamedSilentFail("Muffalo");
                    horse = kind?.lifeStages?.LastOrDefault()?.bodyGraphicData?.Graphic;
                }
                if (horse != null)
                {
                    var pos = __1; pos.y -= 0.03f;
                    Graphics.DrawMesh(horse.MeshAt(rot), pos, Quaternion.identity, horse.MatAt(rot), 0);
                }
            }
            // the rider sits up on the horse's back
            __1.z += rot.IsHorizontal ? 0.42f : 0.3f;
            __1.y += 0.04f;
        }
    }

    /// <summary>Draws the formation lines, target lines and missile ranges on the battle map.</summary>
    public class MapComponent_BattleDraw : MapComponent
    {
        public MapComponent_BattleDraw(Map map) : base(map) { }
        public override void MapComponentUpdate()
        {
            if (!CustomBattle.Active || map != Find.CurrentMap || WorldRendererUtility.WorldRendered) return;
            try { SiegeBattle.Draw(CustomBattle.Get, map); BattleUI.DrawWorld(CustomBattle.Get, map); }
            catch (Exception e) { Log.ErrorOnce("[Age of Migrations] battle overlay: " + e, 77313); }
        }
    }
}
