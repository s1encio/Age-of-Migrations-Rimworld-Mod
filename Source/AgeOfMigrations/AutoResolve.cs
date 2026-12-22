using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace AgeOfMigrations
{
    public enum Approach { Aggressive, Balanced, Defensive }

    public enum Outcome { TotalVictory, Victory, CloseVictory, PyrrhicVictory, CloseDefeat, Defeat, TotalDefeat }

    /// <summary>
    /// Auto-resolve, as Total War does it. Each side is weighed by what it fields, not only how many: cavalry rides down
    /// archers, spears and close order hold off horse, archers wear down slow infantry, engines are wasted in the open.
    /// Mixed armies fight better than one-arm ones, and an army with more battalions can turn the enemy's flank. The
    /// commander's approach shifts it: aggressive hits harder and bleeds more, defensive is careful and rarely crushes
    /// or is crushed. The result is one of seven, from total victory to total defeat, and the losses follow from it.
    /// </summary>
    public static class AutoResolve
    {
        public static readonly string[] Kinds = { "Infantry", "Missile", "Cavalry", "Artillery" };

        // how much better a kind fights (row) against each kind of enemy (column), as a share of its strength
        private static readonly float[,] Match =
        {
            //            Inf     Miss    Cav     Art
            /* Inf  */ { 0f,    0.15f,  0.20f,  0.30f },
            /* Miss */ { 0.15f, 0f,    -0.25f,  0.10f },
            /* Cav  */ { -0.10f, 0.40f, 0f,     0.50f },
            /* Art  */ { 0.10f, 0f,    -0.40f,  0f },
        };

        public static int KindIndex(string k) { int i = System.Array.IndexOf(Kinds, k); return i < 0 ? 0 : i; }

        /// <summary>One side of a battle: its strength by kind, how many battalions, and the bonuses that are not about kind.</summary>
        public class Side
        {
            public float[] str = new float[4];
            public int battalions;
            public float mult = 1f;        // stance, home ground, research, general, walls: everything outside the matchups
            public float flat;              // strength with no kind: the town's walls and watch
            public Approach approach = Approach.Balanced;
            public List<string> notes = new List<string>();
            public float Total => str.Sum() + flat;
            public float Share(int k) { float t = str.Sum(); return t > 0f ? str[k] / t : 0f; }

            public void Add(IEnumerable<ArmyUnit> units, float scale = 1f)
            {
                foreach (var u in units) { str[KindIndex(u.def.kind)] += u.Strength * scale; battalions++; }
            }
        }

        public static Side Of(WorldObject_Army a)
        {
            var s = new Side();
            // the army's own bonuses (research, general, onagers) spread over its units
            float raw = a.units.Sum(u => u.Strength);
            s.Add(a.units, raw > 0f ? a.Strength / raw : 1f);
            return s;
        }

        /// <summary>The strength each side brings once the matchups, combined arms and flanking are counted.</summary>
        public static float Power(Side me, Side foe, bool siegeAttacker = false, bool walled = false)
        {
            float p = me.flat;
            float foeTotal = foe.str.Sum();
            for (int k = 0; k < 4; k++)
            {
                if (me.str[k] <= 0f) continue;
                float m = 1f;
                if (foeTotal > 0f) for (int j = 0; j < 4; j++) m += Match[k, j] * foe.Share(j);
                if (siegeAttacker && walled && k == 2) m *= 0.6f;          // horsemen do not climb walls
                if (!siegeAttacker && walled && k == 1) m *= 1.4f;         // archers on the walls
                if (!walled && k == 3) m *= 0.7f;                           // engines are slow to bring to bear in the open
                p += me.str[k] * m;
            }
            int arms = Enumerable.Range(0, 4).Count(k => me.Share(k) >= 0.15f);
            if (arms >= 3) p *= 1.12f; else if (arms == 2) p *= 1.06f;
            if (foe.battalions > 0 && me.battalions >= foe.battalions * 1.5f) p *= 1.10f;   // more battalions: room to flank
            p *= me.mult;
            p *= me.approach == Approach.Aggressive ? 1.12f : me.approach == Approach.Defensive ? 0.92f : 1f;
            return Mathf.Max(1f, p);
        }

        private static float Spread(Approach a) => a == Approach.Aggressive ? 0.30f : a == Approach.Defensive ? 0.12f : 0.20f;

        /// <summary>One roll of the battle, from the first side's view.</summary>
        public static Outcome Roll(float pa, float pb, Approach aa, Approach ab)
        {
            float ra = pa * (1f + Rand.Range(-Spread(aa), Spread(aa)));
            float rb = pb * (1f + Rand.Range(-Spread(ab), Spread(ab)));
            var o = FromRatio(ra / Mathf.Max(1f, rb));
            // a careful commander neither crushes nor is crushed
            if (aa == Approach.Defensive || ab == Approach.Defensive)
            {
                if (o == Outcome.TotalVictory) o = Outcome.Victory;
                if (o == Outcome.TotalDefeat) o = Outcome.Defeat;
            }
            return o;
        }

        public static Outcome FromRatio(float r) =>
            r >= 2.2f ? Outcome.TotalVictory : r >= 1.45f ? Outcome.Victory : r >= 1.12f ? Outcome.CloseVictory : r >= 1f ? Outcome.PyrrhicVictory
            : r >= 0.85f ? Outcome.CloseDefeat : r >= 0.55f ? Outcome.Defeat : Outcome.TotalDefeat;

        /// <summary>The chance of each outcome, from the first side's view: the battle rolled 600 times.</summary>
        public static float[] Chances(float pa, float pb, Approach aa, Approach ab)
        {
            var n = new float[7];
            Rand.PushState(12345);
            try { for (int i = 0; i < 600; i++) n[(int)Roll(pa, pb, aa, ab)] += 1f / 600f; }
            finally { Rand.PopState(); }
            return n;
        }

        public static bool Won(Outcome o) => o <= Outcome.PyrrhicVictory;
        public static Outcome Mirror(Outcome o) => (Outcome)(6 - (int)o);

        public static string Label(Outcome o)
        {
            switch (o)
            {
                case Outcome.TotalVictory: return "Total victory";
                case Outcome.Victory: return "Victory";
                case Outcome.CloseVictory: return "Close victory";
                case Outcome.PyrrhicVictory: return "Pyrrhic victory";
                case Outcome.CloseDefeat: return "Close defeat";
                case Outcome.Defeat: return "Defeat";
                default: return "Total defeat";
            }
        }

        public static Color ColorOf(Outcome o)
        {
            switch (o)
            {
                case Outcome.TotalVictory: return new Color(0.45f, 0.85f, 0.4f);
                case Outcome.Victory: return new Color(0.6f, 0.82f, 0.45f);
                case Outcome.CloseVictory: return new Color(0.78f, 0.82f, 0.5f);
                case Outcome.PyrrhicVictory: return new Color(0.9f, 0.76f, 0.45f);
                case Outcome.CloseDefeat: return new Color(0.92f, 0.6f, 0.38f);
                case Outcome.Defeat: return new Color(0.9f, 0.42f, 0.32f);
                default: return new Color(0.82f, 0.25f, 0.22f);
            }
        }

        /// <summary>The share of its men each side loses, by the outcome from the first side's view.</summary>
        public static void Losses(Outcome o, Approach aa, Approach ab, out float la, out float lb)
        {
            float w, l;
            var x = Won(o) ? o : Mirror(o);
            switch (x)
            {
                case Outcome.TotalVictory: w = Rand.Range(0.03f, 0.08f); l = Rand.Range(0.75f, 0.95f); break;
                case Outcome.Victory: w = Rand.Range(0.08f, 0.18f); l = Rand.Range(0.5f, 0.7f); break;
                case Outcome.CloseVictory: w = Rand.Range(0.18f, 0.3f); l = Rand.Range(0.35f, 0.5f); break;
                default: w = Rand.Range(0.35f, 0.5f); l = Rand.Range(0.35f, 0.5f); break;   // pyrrhic
            }
            la = Won(o) ? w : l; lb = Won(o) ? l : w;
            // the approach: aggressive bleeds both, defensive spares both
            float fa = aa == Approach.Aggressive ? 1.25f : aa == Approach.Defensive ? 0.7f : 1f;
            float fb = ab == Approach.Aggressive ? 1.25f : ab == Approach.Defensive ? 0.7f : 1f;
            la *= fa; lb *= fb;
            lb *= aa == Approach.Aggressive ? 1.15f : aa == Approach.Defensive ? 0.85f : 1f;
            la *= ab == Approach.Aggressive ? 1.15f : ab == Approach.Defensive ? 0.85f : 1f;
            la = Mathf.Clamp(la, 0.02f, 0.97f); lb = Mathf.Clamp(lb, 0.02f, 0.97f);
        }

        /// <summary>Takes the losses from an army's units: the winners lose most in the front ranks, the beaten horse
        /// mostly gets away, and the beaten foot pays for it.</summary>
        public static void Bleed(List<ArmyUnit> units, float frac, bool won, Side foe)
        {
            foreach (var u in units)
            {
                int k = KindIndex(u.def.kind);
                float m = 1f;
                if (won) m = k == 0 ? 1.2f : k == 1 ? 0.7f : k == 2 ? 0.9f : 0.5f;
                else
                {
                    m = k == 2 ? 0.6f : k == 0 ? 1.1f : 1.05f;
                    if (k != 2 && foe != null) m += 0.4f * foe.Share(2);    // the enemy's horse runs the fleeing foot down
                }
                u.men = Mathf.Max(0, u.men - Mathf.CeilToInt(u.men * Mathf.Clamp01(frac * m) * Rand.Range(0.85f, 1.15f)));
            }
            units.RemoveAll(u => u.men <= 0);
        }

        /// <summary>A few words on what decided the battle, for the dialog and the letter.</summary>
        public static List<string> Notes(Side a, Side b, string an, string bn)
        {
            var n = new List<string>();
            if (a.Share(2) >= 0.15f && b.Share(1) >= 0.25f) n.Add($"{an} horse can ride down {bn} archers.");
            if (b.Share(2) >= 0.15f && a.Share(1) >= 0.25f) n.Add($"{bn} horse can ride down {an} archers.");
            if (a.Share(0) >= 0.4f && b.Share(2) >= 0.3f) n.Add($"{an} close order holds off {bn} cavalry.");
            if (b.Share(0) >= 0.4f && a.Share(2) >= 0.3f) n.Add($"{bn} close order holds off {an} cavalry.");
            if (a.Share(1) >= 0.25f && b.Share(0) >= 0.5f && b.Share(2) < 0.1f) n.Add($"{an} archers can wear down {bn} foot.");
            if (b.Share(1) >= 0.25f && a.Share(0) >= 0.5f && a.Share(2) < 0.1f) n.Add($"{bn} archers can wear down {an} foot.");
            int armsA = Enumerable.Range(0, 4).Count(k => a.Share(k) >= 0.15f), armsB = Enumerable.Range(0, 4).Count(k => b.Share(k) >= 0.15f);
            if (armsA >= 2 && armsB < 2) n.Add($"{an} mixed army against a one-arm host.");
            if (armsB >= 2 && armsA < 2) n.Add($"{bn} mixed army against a one-arm host.");
            if (b.battalions > 0 && a.battalions >= b.battalions * 1.5f) n.Add($"{an} more battalions can turn the flank.");
            if (a.battalions > 0 && b.battalions >= a.battalions * 1.5f) n.Add($"{bn} more battalions can turn the flank.");
            return n;
        }

        // ------------------------------------------------------------------------------------------- the two battles

        /// <summary>The armies that join a battle, as in Total War: every army within reach of the fight (three tiles of the
        /// army it would stand by) that belongs to the same people or to its allies, and is at war with the other side.</summary>
        public const float Reach = 3f;
        public static List<WorldObject_Army> Helpers(int tile, Faction side, Faction enemy, IEnumerable<WorldObject_Army> already)
        {
            var c = WorldComponent_Campaign.Get;
            var skip = new HashSet<WorldObject_Army>(already.Where(x => x != null));
            var layer = Find.WorldGrid.Surface;
            return CampaignAI.AllArmies.Where(o => !o.Destroyed && o.units.Count > 0 && !skip.Contains(o)
                    && Find.WorldGrid.ApproxDistanceInTiles(new PlanetTile(tile, layer), o.AtTile) <= Reach
                    && Friends(c, o.Faction, side) && enemy != null && o.Faction.HostileTo(enemy))
                .OrderBy(o => Find.WorldGrid.ApproxDistanceInTiles(new PlanetTile(tile, layer), o.AtTile)).ToList();
        }

        public static bool Friends(WorldComponent_Campaign c, Faction a, Faction b)
        {
            if (a == null || b == null) return false;
            if (a == b) return true;
            if (a.HostileTo(b)) return false;
            if (a.RelationKindWith(b) == FactionRelationKind.Ally) return true;
            if (c != null && !c.spectator)
            {
                if (a == c.ruled && Diplomacy.T(b).alliance) return true;
                if (b == c.ruled && Diplomacy.T(a).alliance) return true;
            }
            return false;
        }

        public static Side Of(IEnumerable<WorldObject_Army> armies)
        {
            var s = new Side();
            foreach (var a in armies)
            {
                float raw = a.units.Sum(u => u.Strength);
                s.Add(a.units, raw > 0f ? a.Strength / raw : 1f);
            }
            return s;
        }

        /// <summary>Sets up a field battle: the attacking armies against the defending ones, with home ground and stance
        /// (of the army that was attacked).</summary>
        public static void Field(IList<WorldObject_Army> atts, IList<WorldObject_Army> defs, Approach aa, Approach ad, out Side A, out Side D, out float pa, out float pd)
        {
            A = Of(atts); D = Of(defs);
            A.approach = aa; D.approach = ad;
            var def = defs[0];
            D.mult *= (Territory.OwnerOf(def.AtTile) == def.Faction ? 1.1f : 1f) * def.StanceDefence;
            pa = Power(A, D); pd = Power(D, A);
        }

        /// <summary>Sets up an assault: the besiegers (with rams, onagers, research and general) and the armies come to
        /// help them, against the walls, the garrison and every army inside or come to the town's relief.</summary>
        public static void Assault(WorldComponent_Campaign c, WorldObject_Army a, IEnumerable<WorldObject_Army> helpers, IEnumerable<WorldObject_Army> inside, Holding holding,
                                   Approach aa, Approach ad, out Side A, out Side D, out float pa, out float pd)
        {
            var s = a.siegeOf;
            bool walled = s != null && Siege.Walled(c, s);
            A = new Side { approach = aa };
            foreach (var h in new[] { a }.Concat(helpers ?? Enumerable.Empty<WorldObject_Army>()))
            {
                float raw = h.units.Sum(u => u.Strength);
                A.Add(h.units, raw > 0f ? Siege.Power(c, h) / raw : 1f);
            }
            D = new Side { approach = ad };
            foreach (var d in inside) D.Add(d.units, d.Strength / Mathf.Max(1f, d.units.Sum(u => u.Strength)));
            if (holding != null) D.Add(holding.garrison);
            // the town itself: its walls and watch, less what the garrison already counts and what the engines broke
            float town = Siege.Defence(c, a) - (holding != null ? holding.garrison.Sum(u => u.Strength) : 0f);
            D.flat = Mathf.Max(0f, town);
            pa = Power(A, D, true, walled); pd = Power(D, A, false, walled);
        }

        /// <summary>How the AI commands: it presses when it is clearly stronger, holds back when it is weaker.</summary>
        public static Approach AIChoice(float mine, float theirs, bool attacking)
        {
            float r = mine / Mathf.Max(1f, theirs);
            if (r >= 1.3f) return Approach.Aggressive;
            if (r < 0.85f && !attacking) return Approach.Defensive;
            return Approach.Balanced;
        }

    }
}
