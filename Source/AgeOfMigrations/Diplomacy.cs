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
    /// <summary>The standing between your faction and another: treaties, tribute, and how long since the last war.</summary>
    public class Treaty : IExposable
    {
        public Faction faction;
        public bool trade, pact, alliance;
        public int tributeToUs, tributeToThem;
        public int warSince = -1, peaceSince = -99, lastProposal = -99, brokeAt = -99;

        public void ExposeData()
        {
            Scribe_References.Look(ref faction, "faction");
            Scribe_Values.Look(ref trade, "trade"); Scribe_Values.Look(ref pact, "pact"); Scribe_Values.Look(ref alliance, "alliance");
            Scribe_Values.Look(ref tributeToUs, "tributeToUs"); Scribe_Values.Look(ref tributeToThem, "tributeToThem");
            Scribe_Values.Look(ref warSince, "warSince", -1); Scribe_Values.Look(ref peaceSince, "peaceSince", -99);
            Scribe_Values.Look(ref lastProposal, "lastProposal", -99); Scribe_Values.Look(ref brokeAt, "brokeAt", -99);
        }
    }

    public enum Stance { War, Peace, Alliance }

    /// <summary>
    /// Diplomacy in the manner of Total War: Attila. Every faction has an attitude toward you, built from its goodwill and
    /// from reasons you can read (trade, shared enemies, old wars, your power, your faith...). Proposals succeed when the
    /// attitude and the balance of power are good enough, and the screen tells you beforehand how likely that is.
    /// Each turn the others drift in their feelings, pay or receive tribute, and may come to you with offers or with war.
    /// </summary>
    public static class Diplomacy
    {
        static WorldComponent_Campaign C => WorldComponent_Campaign.Get;

        public static Treaty T(Faction f)
        {
            var c = C;
            var t = c.treaties.FirstOrDefault(x => x.faction == f);
            if (t == null) { t = new Treaty { faction = f }; c.treaties.Add(t); }
            return t;
        }

        public static IEnumerable<Faction> Others(WorldComponent_Campaign c) =>
            Find.FactionManager.AllFactionsListForReading.Where(f => f != c.ruled && !f.IsPlayer && !f.Hidden && !f.defeated
                && (Settlements(f) > 0 || CampaignAI.AllArmies.Any(a => a.Faction == f)));

        public static int Settlements(Faction f) => Find.WorldObjects.Settlements.Count(s => s.Faction == f);

        public static float Strength(Faction f)
        {
            var c = C;
            float s = Settlements(f) * 100f;
            if (f == c.ruled) s += c.Armies.Sum(a => a.Strength) * 0.25f + c.holdings.Sum(h => h.garrison.Sum(u => u.Strength)) * 0.15f;
            else s *= 1.4f;
            return Mathf.Max(1f, s);
        }

        public static Stance StanceWith(Faction f)
        {
            var c = C;
            if (c.ruled.HostileTo(f)) return Stance.War;
            return T(f).alliance ? Stance.Alliance : Stance.Peace;
        }

        // ---------------------------------------------------------------- attitude
        public static List<(string why, int v)> Reasons(Faction f)
        {
            var c = C; var t = T(f);
            var r = new List<(string, int)>();
            int gw = f.GoodwillWith(c.ruled);
            r.Add(("Standing between your peoples", gw / 2));
            var stance = StanceWith(f);
            if (stance == Stance.War) r.Add(("At war with you", -40));
            if (t.alliance) r.Add(("Military allies", 25));
            if (t.pact) r.Add(("Non-aggression pact", 10));
            if (t.trade) r.Add(("Trading partners", 15));
            if (t.tributeToThem > 0) r.Add(("You pay them tribute", 12));
            if (t.tributeToUs > 0) r.Add(("They pay you tribute", -10));
            if (stance != Stance.War && c.turn - t.peaceSince < 8) r.Add(("A recent war between you", -15));
            if (c.turn - t.brokeAt < 20) r.Add(("You broke a treaty with them", -30));
            int shared = Others(c).Count(o => o != f && o.HostileTo(f) && o.HostileTo(c.ruled));
            if (shared > 0) r.Add(("Common enemies", Mathf.Min(20, 10 * shared)));
            string a = WorldComponent_Campaign.CultureOf(c.ruled.def), b = WorldComponent_Campaign.CultureOf(f.def);
            if (a == b) r.Add((a == "Roman" ? "Fellow Romans" : a == "Persian" ? "Fellow Iranians" : "Kindred peoples", 10));
            else if ((a == "Roman" && b == "Persian") || (a == "Persian" && b == "Roman")) r.Add(("Ancient rivals", -15));
            float ratio = Strength(c.ruled) / Strength(f);
            if (ratio > 2.5f) r.Add(("They fear your power", stance == Stance.War ? 10 : -5));
            else if (ratio < 0.4f) r.Add(("They hold you in contempt", -10));
            if (Neighbours(c).Contains(f)) r.Add(("Your borders touch", -5));
            int dishonor = c.treaties.Count(x => c.turn - x.brokeAt < 20);
            if (dishonor > 0 && c.turn - t.brokeAt >= 20) r.Add(("You are known to break your word", -8 * dishonor));
            return r;
        }

        public static int Attitude(Faction f) => Reasons(f).Sum(x => x.v);

        public static string AttitudeWord(int a) => a >= 50 ? "Very friendly" : a >= 20 ? "Friendly" : a >= -10 ? "Indifferent" : a >= -40 ? "Unfriendly" : "Hostile";
        public static Color AttitudeColor(int a) => a >= 20 ? new Color(0.55f, 0.85f, 0.45f) : a >= -10 ? new Color(0.9f, 0.85f, 0.6f) : a >= -40 ? new Color(0.95f, 0.6f, 0.35f) : new Color(0.95f, 0.35f, 0.3f);

        private static int neighbourSig = -1;
        private static HashSet<Faction> neighbours = new HashSet<Faction>();
        public static HashSet<Faction> Neighbours(WorldComponent_Campaign c)
        {
            var owners = Territory.Owners();
            int sig = owners.Length * 31 + c.holdings.Count + Find.WorldObjects.Settlements.Count;
            if (sig == neighbourSig) return neighbours;
            neighbourSig = sig;
            neighbours = new HashSet<Faction>();
            var layer = Find.WorldGrid.Surface; var nb = new List<PlanetTile>();
            for (int i = 0; i < owners.Length; i++)
            {
                if (owners[i] != c.ruled) continue;
                layer.GetTileNeighbors(i, nb);
                foreach (var x in nb)
                    if (x.tileId >= 0 && x.tileId < owners.Length && owners[x.tileId] != null && owners[x.tileId] != c.ruled) neighbours.Add(owners[x.tileId]);
            }
            return neighbours;
        }

        // ---------------------------------------------------------------- proposals
        public enum Act { Peace, Pact, Trade, Alliance, DemandTribute, OfferTribute, Gift, War, CancelTrade, CancelPact, CancelAlliance, StopTribute }

        public static string Label(Act a)
        {
            switch (a)
            {
                case Act.Peace: return "Propose peace";
                case Act.Pact: return "Non-aggression pact";
                case Act.Trade: return "Trade agreement";
                case Act.Alliance: return "Military alliance";
                case Act.DemandTribute: return "Demand tribute";
                case Act.OfferTribute: return "Offer tribute (20 gold a turn)";
                case Act.Gift: return "Send a gift (500 gold)";
                case Act.War: return "Declare war";
                case Act.CancelTrade: return "End the trade agreement";
                case Act.CancelPact: return "End the pact";
                case Act.CancelAlliance: return "End the alliance";
                default: return "Stop paying tribute";
            }
        }

        public static int TradeValue(Faction f) => 6 + 2 * Mathf.Min(Settlements(f), Math.Max(1, C.holdings.Count)) ;

        /// <summary>Whether a proposal can be made now; and, if it needs their consent, how good the chance is (score above 0 = yes).</summary>
        public static bool Available(Faction f, Act a, out string why, out int score)
        {
            var c = C; var t = T(f); var st = StanceWith(f);
            why = null; score = 0;
            int att = Attitude(f);
            float ratio = Strength(c.ruled) / Strength(f);
            bool proposedThisTurn = t.lastProposal == c.turn;
            switch (a)
            {
                case Act.Peace:
                    if (st != Stance.War) { why = "You are not at war."; return false; }
                    score = att + 35 + (ratio > 1.2f ? 20 : ratio < 0.7f ? -25 : 0) + Mathf.Min(20, 4 * (c.turn - t.warSince));
                    break;
                case Act.Pact:
                    if (st == Stance.War) { why = "Make peace first."; return false; }
                    if (t.pact || t.alliance) { why = "You already have a pact."; return false; }
                    score = att + 10 + (ratio > 1.5f ? 10 : 0);
                    break;
                case Act.Trade:
                    if (st == Stance.War) { why = "No trade with enemies."; return false; }
                    if (t.trade) { why = "You already trade."; return false; }
                    score = att + 15;
                    break;
                case Act.Alliance:
                    if (st != Stance.Peace) { why = st == Stance.War ? "Make peace first." : "You are already allies."; return false; }
                    score = att - 30 + (Others(c).Any(o => o != f && o.HostileTo(f) && o.HostileTo(c.ruled)) ? 20 : 0);
                    break;
                case Act.DemandTribute:
                    if (t.tributeToUs > 0) { why = "They already pay you."; return false; }
                    score = (ratio > 2f ? 30 : ratio > 1.4f ? 0 : -40) + att / 2 + (st == Stance.War ? 10 : 0);
                    break;
                case Act.OfferTribute:
                    if (t.tributeToThem > 0) { why = "You already pay them."; return false; }
                    if (c.treasury < 20) { why = "Your treasury is empty."; return false; }
                    score = 100; break;
                case Act.Gift:
                    if (c.treasury < 500) { why = "You need 500 gold."; return false; }
                    score = 100; break;
                case Act.War:
                    if (st == Stance.War) { why = "You are already at war."; return false; }
                    return true;
                case Act.CancelTrade: if (!t.trade) { why = "No trade agreement."; return false; } return true;
                case Act.CancelPact: if (!t.pact) { why = "No pact."; return false; } return true;
                case Act.CancelAlliance: if (!t.alliance) { why = "No alliance."; return false; } return true;
                case Act.StopTribute: if (t.tributeToThem <= 0) { why = "You pay them nothing."; return false; } return true;
            }
            if (proposedThisTurn && a != Act.Gift && a != Act.OfferTribute) { why = "They will not hear another proposal from you this turn."; return false; }
            return true;
        }

        public static bool NeedsConsent(Act a) => a == Act.Peace || a == Act.Pact || a == Act.Trade || a == Act.Alliance || a == Act.DemandTribute;

        public static string Chance(int score) => score >= 25 ? "Very likely" : score >= 0 ? "Likely" : score >= -20 ? "Unlikely" : "Very unlikely";

        public static void Do(Faction f, Act a)
        {
            var c = C; var t = T(f);
            if (!Available(f, a, out string why, out int score)) { Messages.Message(why, MessageTypeDefOf.RejectInput, false); return; }
            if (NeedsConsent(a))
            {
                t.lastProposal = c.turn;
                bool yes = score + Rand.RangeSeeded(-12, 12, c.turn * 31 + f.loadID * 7 + (int)a) >= 0;
                if (!yes)
                {
                    f.TryAffectGoodwillWith(c.ruled, -2, false, false);
                    Messages.Message($"The {f.Name} refuse: {Label(a).ToLower()}.", MessageTypeDefOf.NegativeEvent, false);
                    return;
                }
            }
            switch (a)
            {
                case Act.Peace: MakePeace(f); Messages.Message($"Peace with the {f.Name}.", MessageTypeDefOf.PositiveEvent, false); break;
                case Act.Pact: t.pact = true; Messages.Message($"A non-aggression pact with the {f.Name}.", MessageTypeDefOf.PositiveEvent, false); break;
                case Act.Trade: t.trade = true; Messages.Message($"A trade agreement with the {f.Name}: +{TradeValue(f)} gold a turn.", MessageTypeDefOf.PositiveEvent, false); break;
                case Act.Alliance:
                    t.alliance = true; t.pact = true; SetKind(f, FactionRelationKind.Ally);
                    Messages.Message($"An alliance with the {f.Name}.", MessageTypeDefOf.PositiveEvent, false); break;
                case Act.DemandTribute:
                    t.tributeToUs = Mathf.Clamp(Settlements(f) * 4, 10, 60);
                    f.TryAffectGoodwillWith(c.ruled, -15, false, false);
                    if (StanceWith(f) == Stance.War) MakePeace(f);
                    Messages.Message($"The {f.Name} bow to you and will pay {t.tributeToUs} gold a turn.", MessageTypeDefOf.PositiveEvent, false); break;
                case Act.OfferTribute:
                    t.tributeToThem = 20; Messages.Message($"You will pay the {f.Name} 20 gold a turn.", MessageTypeDefOf.NeutralEvent, false); break;
                case Act.Gift:
                    c.treasury -= 500; c.Book(-500, $"Gift to the {f.Name}"); f.TryAffectGoodwillWith(c.ruled, 15, false, false);
                    Messages.Message($"The {f.Name} accept your gift gladly.", MessageTypeDefOf.PositiveEvent, false); break;
                case Act.War:
                    Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                        $"Declare war on the {f.Name}?" + (t.trade || t.pact || t.alliance ? "\n\nYou have a treaty with them: breaking it will make every people trust you less." : "") +
                        (AlliesOf(f).Any() ? "\n\nTheir allies will join them: " + string.Join(", ", AlliesOf(f).Select(x => x.Name)) + "." : ""),
                        () => DeclareWar(f), true));
                    return;
                case Act.CancelTrade: t.trade = false; break;
                case Act.CancelPact: t.pact = false; f.TryAffectGoodwillWith(c.ruled, -5, false, false); break;
                case Act.CancelAlliance: t.alliance = false; SetKind(f, FactionRelationKind.Neutral); f.TryAffectGoodwillWith(c.ruled, -10, false, false); break;
                case Act.StopTribute: t.tributeToThem = 0; f.TryAffectGoodwillWith(c.ruled, -10, false, false); break;
            }
            SoundDefOf.Tick_High.PlayOneShotOnCamera();
        }

        /// <summary>Factions allied with f: other peoples at peace whose goodwill with f is very high.</summary>
        public static IEnumerable<Faction> AlliesOf(Faction f) =>
            Others(C).Where(o => o != f && o.RelationKindWith(f) == FactionRelationKind.Ally && !o.HostileTo(C.ruled));

        public static void SetKind(Faction f, FactionRelationKind k)
        {
            var c = C;
            int target = k == FactionRelationKind.Hostile ? -80 : k == FactionRelationKind.Ally ? 80 : Mathf.Clamp(f.GoodwillWith(c.ruled), -50, 50);
            int d = target - f.GoodwillWith(c.ruled);
            if (d != 0) f.TryAffectGoodwillWith(c.ruled, d, false, false);
            c.ruled.SetRelationDirect(f, k, false);
            var me = Faction.OfPlayer;
            if (me != null && me != c.ruled)
            {
                int d2 = target - me.GoodwillWith(f);
                if (d2 != 0) me.TryAffectGoodwillWith(f, d2, false, false);
                me.SetRelationDirect(f, k, false);
            }
        }

        public static void MakePeace(Faction f)
        {
            var t = T(f);
            SetKind(f, FactionRelationKind.Neutral);
            t.peaceSince = C.turn; t.warSince = -1;
        }

        public static void DeclareWar(Faction f)
        {
            var c = C; var t = T(f);
            if (t.trade || t.pact || t.alliance) t.brokeAt = c.turn;
            t.trade = t.pact = t.alliance = false; t.tributeToThem = t.tributeToUs = 0;
            SetKind(f, FactionRelationKind.Hostile);
            t.warSince = c.turn;
            Messages.Message($"You declare war on the {f.Name}.", MessageTypeDefOf.ThreatBig, false);
            foreach (var ally in AlliesOf(f).ToList())
            {
                var at = T(ally);
                at.trade = at.pact = at.alliance = false;
                SetKind(ally, FactionRelationKind.Hostile); at.warSince = c.turn;
                Messages.Message($"The {ally.Name} stand by their allies and declare war on you.", MessageTypeDefOf.ThreatBig, false);
            }
        }

        /// <summary>Called when an attack starts a war (an army marching on a settlement).</summary>
        public static void Notify_War(Faction f)
        {
            if (C == null || f == null) return;
            var t = T(f);
            if (t.trade || t.pact || t.alliance) t.brokeAt = C.turn;
            t.trade = t.pact = t.alliance = false; t.tributeToThem = t.tributeToUs = 0;
            if (t.warSince < 0) t.warSince = C.turn;
        }

        public static int TradeIncome(WorldComponent_Campaign c) => c.treaties.Where(t => t.trade && t.faction != null && !c.ruled.HostileTo(t.faction)).Sum(t => TradeValue(t.faction));
        public static int Tribute(WorldComponent_Campaign c) => c.treaties.Where(t => t.faction != null).Sum(t => t.tributeToUs - t.tributeToThem);

        // ---------------------------------------------------------------- the others, each turn
        public static void EndTurn(WorldComponent_Campaign c, List<string> report)
        {
            c.treaties.RemoveAll(t => t.faction == null || t.faction.defeated);
            foreach (var t in c.treaties)
            {
                var f = t.faction;
                if (c.ruled.HostileTo(f)) { t.trade = t.pact = t.alliance = false; if (t.warSince < 0) t.warSince = c.turn; }
                int drift = (t.trade ? 1 : 0) + (t.alliance ? 2 : 0) + (t.tributeToThem > 0 ? 2 : 0) - (c.ruled.HostileTo(f) ? 1 : 0);
                if (drift != 0) f.TryAffectGoodwillWith(c.ruled, drift, false, false);
                if (t.alliance && c.ruled.RelationKindWith(f) != FactionRelationKind.Ally) SetKind(f, FactionRelationKind.Ally);
            }
            // offers and threats: at most one a turn, so the player is not buried in letters
            foreach (var f in Others(c).InRandomOrder())
            {
                var t = T(f);
                int att = Attitude(f);
                float ratio = Strength(c.ruled) / Strength(f);
                var st = StanceWith(f);
                if (st == Stance.War && c.turn - t.warSince >= 3 && ratio > 1.3f && Rand.Chance(0.25f))
                {
                    Offer(c, f, $"Envoys of the {f.Name} come asking for peace.", () => { MakePeace(f); Messages.Message($"Peace with the {f.Name}.", MessageTypeDefOf.PositiveEvent, false); });
                    return;
                }
                if (st != Stance.War && !t.trade && att >= 20 && Rand.Chance(0.15f))
                {
                    Offer(c, f, $"Merchants of the {f.Name} propose a trade agreement (+{TradeValue(f)} gold a turn).", () => t.trade = true);
                    return;
                }
                if (st == Stance.Peace && !t.pact && att <= -45 && ratio < 0.8f && Rand.Chance(0.10f))
                {
                    SetKind(f, FactionRelationKind.Hostile); t.warSince = c.turn;
                    report.Add($"The {f.Name} declare war on you!");
                    Find.LetterStack.ReceiveLetter("War", $"The {f.Name} have declared war on you.", LetterDefOf.ThreatBig);
                    return;
                }
            }
        }

        private static void Offer(WorldComponent_Campaign c, Faction f, string text, Action accept)
        {
            Find.WindowStack.Add(new Dialog_MessageBox(text, "Accept", () => { accept(); SoundDefOf.Tick_High.PlayOneShotOnCamera(); }, "Refuse",
                () => f.TryAffectGoodwillWith(c.ruled, -3, false, false), "Diplomacy"));
        }
    }

    // =====================================================================================================================
    // The diplomacy screen
    // =====================================================================================================================
    public class Dialog_Diplomacy : Window
    {
        private Faction sel;
        private Vector2 scroll, rscroll;
        private bool overview;
        private static readonly Color Bronze = UIStyle.Accent, Parch = new Color(0.93f, 0.86f, 0.7f);

        public Dialog_Diplomacy(Faction select = null)
        {
            sel = select; doCloseX = true; forcePause = true; absorbInputAroundWindow = true; closeOnClickedOutside = true;
        }
        public override Vector2 InitialSize => new Vector2(Mathf.Min(UI.screenWidth - 40f, 1180f), Mathf.Min(UI.screenHeight - 40f, 760f));

        public override void DoWindowContents(Rect inRect)
        {
            UIStyle.WindowBg(this, inRect, Margin);
            var c = WorldComponent_Campaign.Get;
            if (c?.ruled == null) { Close(); return; }
            var others = Diplomacy.Others(c).ToList();
            if (sel == null || !others.Contains(sel)) sel = others.FirstOrDefault();

            Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = Bronze;
            Widgets.Label(new Rect(0f, 0f, inRect.width, 34f), "DIPLOMACY");
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
            if (UIStyle.Button(new Rect(0f, 2f, 200f, 32f), overview ? "Back to treaties" : "Relations of all peoples")) overview = !overview;
            if (overview) { DoOverview(new Rect(0f, 44f, inRect.width, inRect.height - 44f), c, others); return; }

            // ---- the list of peoples, grouped
            var left = new Rect(0f, 44f, 330f, inRect.height - 44f);
            Page_ChooseFaction.Panel(left);
            var groups = new[] { ("AT WAR", Stance.War), ("ALLIES", Stance.Alliance), ("AT PEACE", Stance.Peace) };
            float rows = others.Count + groups.Length;
            var view = new Rect(0f, 0f, left.width - 28f, rows * 44f);
            Widgets.BeginScrollView(left.ContractedBy(8f), ref scroll, view);
            float y = 0f;
            foreach (var (title, stance) in groups)
            {
                var list = others.Where(f => Diplomacy.StanceWith(f) == stance).OrderByDescending(f => Diplomacy.Settlements(f)).ToList();
                if (list.Count == 0) continue;
                GUI.color = stance == Stance.War ? new Color(0.95f, 0.45f, 0.38f) : stance == Stance.Alliance ? new Color(0.95f, 0.82f, 0.45f) : new Color(0.7f, 0.85f, 0.65f);
                Text.Font = GameFont.Tiny; Widgets.Label(new Rect(4f, y + 14f, view.width, 20f), title); Text.Font = GameFont.Small; GUI.color = Color.white;
                y += 34f;
                foreach (var f in list)
                {
                    var row = new Rect(0f, y, view.width, 42f);
                    if (f == sel) Widgets.DrawBoxSolid(row, new Color(0.5f, 0.36f, 0.15f, 0.45f)); else if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);
                    GUI.color = f.Color; GUI.DrawTexture(new Rect(row.x + 4f, row.y + 5f, 32f, 32f), f.def.FactionIcon); GUI.color = Color.white;
                    Widgets.Label(new Rect(row.x + 44f, row.y + 2f, row.width - 50f, 22f), f.Name.Truncate(row.width - 60f));
                    int att = Diplomacy.Attitude(f);
                    var t = Diplomacy.T(f);
                    Text.Font = GameFont.Tiny; GUI.color = Diplomacy.AttitudeColor(att);
                    string tags = (t.trade ? "  · trade" : "") + (t.pact ? "  · pact" : "") + (t.tributeToUs > 0 ? "  · pays you" : "") + (t.tributeToThem > 0 ? "  · you pay" : "");
                    Widgets.Label(new Rect(row.x + 44f, row.y + 22f, row.width - 50f, 18f), Diplomacy.AttitudeWord(att) + tags);
                    GUI.color = Color.white; Text.Font = GameFont.Small;
                    if (Widgets.ButtonInvisible(row)) { sel = f; SoundDefOf.Tick_High.PlayOneShotOnCamera(); }
                    y += 44f;
                }
            }
            Widgets.EndScrollView();

            if (sel == null) return;
            var right = new Rect(left.xMax + 12f, 44f, inRect.width - left.width - 12f, inRect.height - 44f);
            Page_ChooseFaction.Panel(right);
            var inner = right.ContractedBy(16f);

            // ---- the two of you, face to face
            float mid = inner.center.x;
            GUI.color = c.ruled.Color; GUI.DrawTexture(new Rect(mid - 230f, inner.y, 84f, 84f), c.ruled.def.FactionIcon); GUI.color = Color.white;
            GUI.color = sel.Color; GUI.DrawTexture(new Rect(mid + 146f, inner.y, 84f, 84f), sel.def.FactionIcon); GUI.color = Color.white;
            var st = Diplomacy.StanceWith(sel);
            Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = st == Stance.War ? new Color(0.95f, 0.4f, 0.33f) : st == Stance.Alliance ? new Color(0.98f, 0.82f, 0.4f) : new Color(0.7f, 0.88f, 0.62f);
            Widgets.Label(new Rect(mid - 140f, inner.y + 14f, 280f, 32f), st == Stance.War ? "AT WAR" : st == Stance.Alliance ? "ALLIANCE" : "PEACE");
            GUI.color = Parch; Text.Font = GameFont.Small;
            Widgets.Label(new Rect(mid - 160f, inner.y + 48f, 320f, 24f), sel.Name);
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
            float yy = inner.y + 96f;

            // ---- left half: about them; right half: what you can propose
            var colA = new Rect(inner.x, yy, inner.width / 2f - 10f, inner.yMax - yy);
            var colB = new Rect(inner.x + inner.width / 2f + 10f, yy, inner.width / 2f - 10f, inner.yMax - yy);

            float ay = colA.y;
            void LineA(string text, Color col, Texture2D icon = null)
            {
                if (icon != null) GUI.DrawTexture(new Rect(colA.x, ay + 1f, 20f, 20f), icon);
                GUI.color = col; float h = Mathf.Max(22f, Text.CalcHeight(text, colA.width - 26f));
                Widgets.Label(new Rect(colA.x + (icon != null ? 26f : 0f), ay, colA.width - 26f, h), text); GUI.color = Color.white; ay += h;
            }
            int set = Diplomacy.Settlements(sel);
            LineA($"{set} settlement{(set == 1 ? "" : "s")}   ·   strength {Diplomacy.Strength(sel) / Diplomacy.Strength(c.ruled):0.0}× yours", Parch, Icons.Settlement(3));
            // their standing with every other people, as rows of emblems
            var everyone = Diplomacy.Others(c).Where(o => o != sel).ToList();
            if (!c.spectator) everyone.Insert(0, c.ruled);
            void Emblems(string label, Color col, List<Faction> fs)
            {
                if (fs.Count == 0) return;
                GUI.color = col; Text.Font = GameFont.Tiny;
                Widgets.Label(new Rect(colA.x, ay + 7f, 92f, 20f), label);
                Text.Font = GameFont.Small; GUI.color = Color.white;
                float x = colA.x + 96f;
                foreach (var o in fs)
                {
                    if (x + 30f > colA.xMax) { x = colA.x + 96f; ay += 32f; }
                    var r = new Rect(x, ay + 2f, 28f, 28f);
                    Widgets.DrawBoxSolid(r.ExpandedBy(1f), new Color(col.r, col.g, col.b, 0.18f));
                    GUI.color = o.Color; GUI.DrawTexture(r.ContractedBy(2f), o.def.FactionIcon); GUI.color = Color.white;
                    TooltipHandler.TipRegion(r, (o == c.ruled ? "You: " : "") + o.Name);
                    if (Widgets.ButtonInvisible(r) && o != c.ruled) { sel = o; SoundDefOf.Tick_High.PlayOneShotOnCamera(); }
                    x += 32f;
                }
                ay += 36f;
            }
            Emblems("AT WAR WITH", new Color(0.95f, 0.45f, 0.38f), everyone.Where(o => o.HostileTo(sel)).ToList());
            Emblems("ALLIED WITH", new Color(0.95f, 0.82f, 0.45f), everyone.Where(o => !o.HostileTo(sel) && Relation(c, sel, o).kind == "ALLY").ToList());
            Emblems("AT PEACE WITH", new Color(0.7f, 0.85f, 0.65f), everyone.Where(o => !o.HostileTo(sel) && Relation(c, sel, o).kind != "ALLY").ToList());
            var tr = Diplomacy.T(sel);
            var treaties = new List<string>();
            if (tr.trade) treaties.Add($"trade (+{Diplomacy.TradeValue(sel)} gold a turn)");
            if (tr.pact) treaties.Add("non-aggression pact");
            if (tr.alliance) treaties.Add("military alliance");
            if (tr.tributeToUs > 0) treaties.Add($"they pay you {tr.tributeToUs} gold a turn");
            if (tr.tributeToThem > 0) treaties.Add($"you pay them {tr.tributeToThem} gold a turn");
            LineA("Treaties: " + (treaties.Count > 0 ? string.Join(", ", treaties) : "none"), Parch);
            ay += 10f;
            int att2 = Diplomacy.Attitude(sel);
            Text.Font = GameFont.Medium; GUI.color = Diplomacy.AttitudeColor(att2);
            Widgets.Label(new Rect(colA.x, ay, colA.width, 30f), $"{Diplomacy.AttitudeWord(att2)} ({att2:+0;-0})");
            Text.Font = GameFont.Small; GUI.color = Color.white; ay += 32f;
            foreach (var (why, v) in Diplomacy.Reasons(sel).Where(x => x.v != 0).OrderByDescending(x => x.v))
            {
                GUI.color = v > 0 ? new Color(0.6f, 0.88f, 0.5f) : new Color(0.95f, 0.5f, 0.42f);
                Widgets.Label(new Rect(colA.x + 8f, ay, 50f, 22f), v.ToString("+0;-0"));
                GUI.color = new Color(0.88f, 0.84f, 0.76f);
                Widgets.Label(new Rect(colA.x + 58f, ay, colA.width - 58f, 22f), why);
                GUI.color = Color.white; ay += 22f;
            }

            // proposals
            float by = colB.y;
            GUI.color = Bronze; Widgets.Label(new Rect(colB.x, by, colB.width, 24f), "NEGOTIATE"); GUI.color = Color.white; by += 28f;
            foreach (Diplomacy.Act a in Enum.GetValues(typeof(Diplomacy.Act)))
            {
                bool ok = Diplomacy.Available(sel, a, out string why, out int score);
                bool cancelKind = a == Diplomacy.Act.CancelTrade || a == Diplomacy.Act.CancelPact || a == Diplomacy.Act.CancelAlliance || a == Diplomacy.Act.StopTribute;
                if (cancelKind && !ok) continue;
                var br = new Rect(colB.x, by, colB.width - 130f, 30f);
                if (UIStyle.Button(br, Diplomacy.Label(a), true, true, ok) && ok) Diplomacy.Do(sel, a);
                var lr = new Rect(br.xMax + 8f, by, 122f, 30f);
                Text.Anchor = TextAnchor.MiddleLeft; Text.Font = GameFont.Tiny;
                if (!ok) { GUI.color = new Color(0.7f, 0.6f, 0.55f); Widgets.Label(lr, why); }
                else if (Diplomacy.NeedsConsent(a)) { GUI.color = score >= 0 ? new Color(0.6f, 0.88f, 0.5f) : new Color(0.95f, 0.5f, 0.42f); Widgets.Label(lr, Diplomacy.Chance(score)); }
                else if (a == Diplomacy.Act.War) { GUI.color = new Color(0.95f, 0.45f, 0.38f); Widgets.Label(lr, tr.trade || tr.pact || tr.alliance ? "Breaks your treaties" : ""); }
                GUI.color = Color.white; Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft;
                TooltipHandler.TipRegion(br, ok ? (Diplomacy.NeedsConsent(a) ? $"They decide by their attitude and your power. Chance: {Diplomacy.Chance(score)}." : Diplomacy.Label(a)) : why);
                by += 34f;
            }
        }

        /// <summary>How two peoples stand: a short word for the grid, its colour, and a line for the tooltip.</summary>
        internal static (string kind, Color col, string tip) Relation(WorldComponent_Campaign c, Faction a, Faction b)
        {
            if (a.HostileTo(b)) return ("WAR", new Color(0.92f, 0.36f, 0.3f), $"The {a.Name} and the {b.Name} are at war.");
            Faction other = a == c.ruled ? b : b == c.ruled ? a : null;
            if (other != null && !c.spectator)
            {
                var t = Diplomacy.T(other);
                var bits = new List<string>();
                if (t.alliance) bits.Add("military alliance"); else if (t.pact) bits.Add("non-aggression pact");
                if (t.trade) bits.Add("trade");
                if (t.tributeToUs > 0) bits.Add($"the {other.Name} pay you {t.tributeToUs} gold a turn");
                if (t.tributeToThem > 0) bits.Add($"you pay the {other.Name} {t.tributeToThem} gold a turn");
                string tip = $"You and the {other.Name}: " + (bits.Count > 0 ? string.Join(", ", bits) : "at peace, no treaties") + ".";
                if (t.alliance) return ("ALLY", new Color(0.95f, 0.8f, 0.4f), tip);
                if (t.tributeToUs > 0) return (a == c.ruled ? "PAID" : "PAYS", new Color(0.75f, 0.85f, 0.5f), tip);
                if (t.tributeToThem > 0) return (a == c.ruled ? "PAYS" : "PAID", new Color(0.85f, 0.6f, 0.35f), tip);
                if (t.pact) return ("PACT", new Color(0.6f, 0.78f, 0.9f), tip);
                if (t.trade) return ("TRADE", new Color(0.65f, 0.85f, 0.7f), tip);
                return ("PEACE", new Color(0.62f, 0.6f, 0.55f), tip);
            }
            if (a.RelationKindWith(b) == FactionRelationKind.Ally)
                return ("ALLY", new Color(0.95f, 0.8f, 0.4f), $"The {a.Name} and the {b.Name} are allies.");
            return ("PEACE", new Color(0.62f, 0.6f, 0.55f), $"The {a.Name} and the {b.Name} are at peace.");
        }

        /// <summary>Every people against every other: a grid with their emblems along both edges.</summary>
        private void DoOverview(Rect r, WorldComponent_Campaign c, List<Faction> others)
        {
            Page_ChooseFaction.Panel(r);
            var fs = others.OrderByDescending(f => Diplomacy.Settlements(f)).ToList();
            if (!c.spectator) fs.Insert(0, c.ruled);
            int n = fs.Count;
            var inner = r.ContractedBy(18f);
            float head = 190f;
            float cell = Mathf.Clamp(Mathf.Min((inner.width - head) / Mathf.Max(1, n), (inner.height - 90f) / Mathf.Max(1, n)), 34f, 64f);
            float ox = inner.x + head, oy = inner.y + 50f;
            // emblems along the top
            for (int j = 0; j < n; j++)
            {
                var cr = new Rect(ox + j * cell, inner.y, cell, 46f);
                float sz = Mathf.Min(40f, cell - 8f);
                GUI.color = fs[j].Color; GUI.DrawTexture(new Rect(cr.center.x - sz / 2f, cr.y + 2f, sz, sz), fs[j].def.FactionIcon); GUI.color = Color.white;
                TooltipHandler.TipRegion(cr, (fs[j] == c.ruled ? "You: " : "") + fs[j].Name);
            }
            for (int i = 0; i < n; i++)
            {
                float y = oy + i * cell;
                var row = new Rect(inner.x, y, head + n * cell, cell);
                if (i % 2 == 0) Widgets.DrawBoxSolid(row, new Color(1f, 1f, 1f, 0.03f));
                GUI.color = fs[i].Color; GUI.DrawTexture(new Rect(inner.x, y + (cell - 28f) / 2f, 28f, 28f), fs[i].def.FactionIcon); GUI.color = Color.white;
                Text.Anchor = TextAnchor.MiddleLeft;
                GUI.color = fs[i] == c.ruled ? Bronze : Parch;
                Widgets.Label(new Rect(inner.x + 36f, y, head - 40f, cell), (fs[i] == c.ruled ? "You" : fs[i].Name).Truncate(head - 44f));
                GUI.color = Color.white;
                for (int j = 0; j < n; j++)
                {
                    var cr = new Rect(ox + j * cell, y, cell, cell).ContractedBy(2f);
                    if (i == j) { Widgets.DrawBoxSolid(cr, new Color(0f, 0f, 0f, 0.25f)); continue; }
                    var (kind, col, tip) = Relation(c, fs[i], fs[j]);
                    Widgets.DrawBoxSolid(cr, new Color(col.r, col.g, col.b, kind == "PEACE" ? 0.08f : 0.22f));
                    Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = col;
                    Widgets.Label(cr, kind);
                    GUI.color = Color.white; Text.Font = GameFont.Small;
                    TooltipHandler.TipRegion(cr, tip);
                    if (Widgets.ButtonInvisible(cr))
                    {
                        var pick = fs[i] == c.ruled ? fs[j] : fs[i];
                        if (pick != c.ruled) { sel = pick; overview = false; SoundDefOf.Tick_High.PlayOneShotOnCamera(); }
                    }
                }
                Text.Anchor = TextAnchor.UpperLeft;
            }
            // the key
            float ky = oy + n * cell + 16f, kx = inner.x;
            Text.Font = GameFont.Tiny;
            foreach (var (k, col, what) in new[] {
                ("WAR", new Color(0.92f, 0.36f, 0.3f), "at war"), ("ALLY", new Color(0.95f, 0.8f, 0.4f), "military alliance"),
                ("PACT", new Color(0.6f, 0.78f, 0.9f), "non-aggression pact"), ("TRADE", new Color(0.65f, 0.85f, 0.7f), "trade agreement"),
                ("PAYS", new Color(0.85f, 0.6f, 0.35f), "the row pays the column tribute"), ("PAID", new Color(0.75f, 0.85f, 0.5f), "the row is paid tribute"),
                ("PEACE", new Color(0.62f, 0.6f, 0.55f), "at peace") })
            {
                var kr = new Rect(kx, ky, 46f, 20f);
                Widgets.DrawBoxSolid(kr, new Color(col.r, col.g, col.b, 0.22f));
                GUI.color = col; Text.Anchor = TextAnchor.MiddleCenter; Widgets.Label(kr, k);
                GUI.color = Parch; Text.Anchor = TextAnchor.MiddleLeft;
                float w = Text.CalcSize(what).x;
                Widgets.Label(new Rect(kx + 50f, ky, w + 4f, 20f), what);
                kx += 50f + w + 20f;
                if (kx > inner.xMax - 200f) { kx = inner.x; ky += 24f; }
            }
            GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
            Text.Font = GameFont.Tiny; GUI.color = new Color(0.7f, 0.66f, 0.6f);
            Widgets.Label(new Rect(inner.x, inner.yMax - 18f, inner.width, 18f), "Click a square to open that people's treaties.");
            GUI.color = Color.white; Text.Font = GameFont.Small;
        }
    }
}
