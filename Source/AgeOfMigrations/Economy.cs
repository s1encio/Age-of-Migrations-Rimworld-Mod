using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;

namespace AgeOfMigrations
{
    /// <summary>
    /// The economy, as in Attila's financial summary: what comes in this turn and from where, what goes out and on what,
    /// the treasury over the past turns, and the books of every payment.
    /// </summary>
    [StaticConstructorOnStartup]
    public class Dialog_Economy : Window
    {
        private static readonly Color Bronze = UIStyle.Accent;
        private static readonly Color Good = new Color(0.55f, 0.85f, 0.45f), Bad = new Color(0.9f, 0.42f, 0.35f);
        private static readonly Texture2D BarUp = SolidColorMaterials.NewSolidColorTexture(new Color(0.85f, 0.68f, 0.28f));
        private static readonly Texture2D BarDown = SolidColorMaterials.NewSolidColorTexture(new Color(0.75f, 0.3f, 0.22f));
        private static readonly Texture2D BarIncome = SolidColorMaterials.NewSolidColorTexture(new Color(0.45f, 0.75f, 0.4f, 0.85f));
        private Vector2 inScroll, outScroll, bookScroll;

        public Dialog_Economy()
        {
            doCloseX = true; closeOnClickedOutside = true; absorbInputAroundWindow = true; forcePause = true;
        }
        public override Vector2 InitialSize => new Vector2(1060f, 720f);

        private static WorldComponent_Campaign C => WorldComponent_Campaign.Get;

        private struct Line { public string what, note; public int v; public bool head; }

        private static List<Line> IncomeLines(WorldComponent_Campaign c, out int total)
        {
            var res = new List<Line>();
            float gp = c.TechGoldPct;
            int towns = 0;
            res.Add(new Line { what = "Settlements", head = true });
            foreach (var h in c.holdings.Where(h => h.settlement != null).OrderByDescending(h => h.Gold))
            {
                int g = h.Gold; towns += g;
                string edict = h.Edict != null && h.Edict.goldPct != 0f ? $"edict {h.Edict.goldPct:+0%;-0%}" : null;
                res.Add(new Line { what = h.settlement.Name, note = $"{CampaignUI.LevelName(h.level, c.Culture)}, {h.population:N0} people" + (edict != null ? ", " + edict : ""), v = g });
            }
            int hordes = 0;
            var hl = c.Hordes.ToList();
            if (hl.Count > 0)
            {
                res.Add(new Line { what = "Peoples on the move", head = true });
                foreach (var a in c.Armies.Where(x => x.IsHorde && x.horde != null))
                {
                    int g = a.horde.Gold; hordes += g;
                    res.Add(new Line { what = a.horde.Name, note = "the camp: herds, crafts, the people's labour", v = g });
                    int fo = a.Forage; hordes += fo;
                    res.Add(new Line { what = "   forage and plunder", note = fo > 20 ? "living off foreign land" : "on our own land (less to take)", v = fo });
                }
            }
            int tech = Mathf.RoundToInt((towns + hordes) * (1f + gp)) - towns - hordes;
            if (tech != 0) { res.Add(new Line { what = "Knowledge", head = true }); res.Add(new Line { what = "Technologies", note = $"{gp:+0%;-0%} gold", v = tech }); }
            int trade = 0, trib = 0;
            var deals = c.treaties.Where(t => t.faction != null && (t.trade && !c.ruled.HostileTo(t.faction) || t.tributeToUs > 0)).ToList();
            if (deals.Count > 0)
            {
                res.Add(new Line { what = "Diplomacy", head = true });
                foreach (var t in deals)
                {
                    if (t.trade && !c.ruled.HostileTo(t.faction)) { int v = Diplomacy.TradeValue(t.faction); trade += v; res.Add(new Line { what = "Trade with the " + t.faction.Name, note = "trade agreement", v = v }); }
                    if (t.tributeToUs > 0) { trib += t.tributeToUs; res.Add(new Line { what = "Tribute from the " + t.faction.Name, note = "every turn", v = t.tributeToUs }); }
                }
            }
            total = towns + hordes + tech + trade + trib;
            return res;
        }

        private static List<Line> ExpenseLines(WorldComponent_Campaign c, out int total)
        {
            var res = new List<Line>();
            float f = Mathf.Max(0.2f, 1f + c.TechUpkeepPct);
            int raw = 0;
            var armies = c.Armies.Where(a => a.Upkeep > 0).ToList();
            if (armies.Count > 0)
            {
                res.Add(new Line { what = "Armies in the field", head = true });
                foreach (var a in armies) { raw += a.Upkeep; res.Add(new Line { what = a.Label, note = $"{a.units.Count} battalions, {a.Men} men" + (a.IsHorde ? ", a horde (two fifths of the pay)" : "") + (a.onagers > 0 ? $", {a.onagers} onagers" : ""), v = -Mathf.RoundToInt(a.Upkeep * f) }); }
            }
            var gars = c.holdings.Where(h => h.garrison.Count > 0).ToList();
            if (gars.Count > 0)
            {
                res.Add(new Line { what = "Garrisons", head = true });
                foreach (var h in gars) { int u = h.garrison.Sum(x => x.def.upkeep); raw += u; res.Add(new Line { what = h.settlement?.Name ?? "Garrison", note = $"{h.garrison.Count} battalions", v = -Mathf.RoundToInt(u * f) }); }
            }
            int upkeep = Mathf.RoundToInt(raw * f);
            int paid = 0;
            var tribs = c.treaties.Where(t => t.faction != null && t.tributeToThem > 0).ToList();
            if (tribs.Count > 0)
            {
                res.Add(new Line { what = "Diplomacy", head = true });
                foreach (var t in tribs) { paid += t.tributeToThem; res.Add(new Line { what = "Tribute to the " + t.faction.Name, note = "every turn", v = -t.tributeToThem }); }
            }
            if (Mathf.Abs(c.TechUpkeepPct) > 0.001f) res.Add(new Line { what = "Technologies", note = $"upkeep {c.TechUpkeepPct:+0%;-0%} (counted above)", v = 0 });
            total = upkeep + paid;
            return res;
        }

        public override void DoWindowContents(Rect inRect)
        {
            UIStyle.WindowBg(this, inRect, Margin);
            var c = C;
            if (c == null) { Close(); return; }
            if (CampaignTex.Bg != null) GUI.DrawTexture(inRect, CampaignTex.Bg, ScaleMode.ScaleAndCrop);

            // title and the summary
            Text.Font = GameFont.Medium; GUI.color = new Color(0.95f, 0.85f, 0.6f);
            Widgets.Label(new Rect(0f, 0f, 400f, 36f), "Economy of the " + c.ruled?.Name);
            Text.Font = GameFont.Small; GUI.color = Color.white;
            var inc = IncomeLines(c, out int income);
            var exp = ExpenseLines(c, out int costs);
            int net = c.Income;
            float sx = 0f, sy = 40f;
            void Stat(Texture2D icon, string label, string val, Color col, string tip)
            {
                var r = new Rect(sx, sy, 200f, 44f);
                Widgets.DrawBoxSolid(r, new Color(0.1f, 0.08f, 0.06f, 0.75f));
                GUI.color = Bronze; Widgets.DrawBox(r, 1); GUI.color = Color.white;
                if (icon != null) GUI.DrawTexture(new Rect(r.x + 8f, r.y + 8f, 28f, 28f), icon, ScaleMode.ScaleToFit);
                Text.Font = GameFont.Tiny; GUI.color = new Color(0.8f, 0.75f, 0.65f);
                Widgets.Label(new Rect(r.x + 44f, r.y + 3f, r.width - 48f, 16f), label);
                Text.Font = GameFont.Small; GUI.color = col;
                Widgets.Label(new Rect(r.x + 44f, r.y + 18f, r.width - 48f, 24f), val);
                GUI.color = Color.white;
                TooltipHandler.TipRegion(r, tip);
                sx += 208f;
            }
            Stat(Icons.Gold, "Treasury", c.treasury.ToString("N0"), Color.white, "The gold in your treasury now.");
            Stat(Icons.Income, "Income this turn", (net >= 0 ? "+" : "") + net, net >= 0 ? Good : Bad, "What the treasury gains at the end of this turn: all income less all expenses.");
            Stat(Icons.Food, "Food", (c.FoodSurplus >= 0 ? "+" : "") + c.FoodSurplus, c.FoodSurplus >= 0 ? Good : Bad, "The food your lands grow beyond what they eat. Below zero, your settlements shrink and no army or garrison is brought back up to strength.");
            Stat(Icons.Manpower, "Manpower", $"{c.manpower}  (+{c.ManpowerPerTurn})", Color.white, "Men ready to be recruited, and how many more come of age each turn.");
            Stat(Icons.Research, "Learning", c.ResearchPerTurn.ToString(), Color.white, "Learning of the realm (libraries, great towns, technologies): the more, the fewer turns each technology takes.");

            // income and expenses
            float top = 96f, colW = (inRect.width - 20f) / 2f, colH = 330f;
            Column(new Rect(0f, top, colW, colH), "INCOME", inc, income, Good, ref inScroll);
            Column(new Rect(colW + 20f, top, colW, colH), "EXPENSES", exp, -costs, Bad, ref outScroll);

            // the treasury over the past turns, and the books
            float by = top + colH + 14f, bh = inRect.height - by;
            History(new Rect(0f, by, colW, bh), c);
            Books(new Rect(colW + 20f, by, colW, bh), c);
        }

        private static void Column(Rect r, string head, List<Line> lines, int total, Color tone, ref Vector2 scroll)
        {
            Page_ChooseFaction.Panel(r);
            var inner = r.ContractedBy(12f);
            GUI.color = tone; Text.Font = GameFont.Tiny; Widgets.Label(new Rect(inner.x, inner.y, 200f, 18f), head); Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.UpperRight;
            Widgets.Label(new Rect(inner.x, inner.y - 3f, inner.width, 24f), (total > 0 ? "+" : "") + total + " a turn");
            Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
            var view = new Rect(inner.x, inner.y + 26f, inner.width, inner.height - 26f);
            float h = lines.Sum(l => l.head ? 26f : 24f);
            var content = new Rect(0f, 0f, view.width - 16f, Mathf.Max(h, view.height));
            Widgets.BeginScrollView(view, ref scroll, content);
            float y = 0f;
            if (lines.Count == 0) { GUI.color = Color.gray; Widgets.Label(new Rect(0f, 0f, content.width, 24f), "Nothing."); GUI.color = Color.white; }
            foreach (var l in lines)
            {
                if (l.head)
                {
                    GUI.color = Bronze; Widgets.Label(new Rect(0f, y + 4f, content.width, 22f), l.what); GUI.color = Color.white;
                    y += 26f; continue;
                }
                var row = new Rect(0f, y, content.width, 24f);
                if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);
                Widgets.Label(new Rect(10f, y + 2f, content.width * 0.42f, 22f), l.what);
                Text.Font = GameFont.Tiny; GUI.color = new Color(0.75f, 0.7f, 0.62f);
                Widgets.Label(new Rect(10f + content.width * 0.42f, y + 4f, content.width * 0.42f, 20f), l.note ?? "");
                Text.Font = GameFont.Small;
                GUI.color = l.v > 0 ? Good : l.v < 0 ? Bad : Color.gray;
                Text.Anchor = TextAnchor.UpperRight;
                Widgets.Label(new Rect(0f, y + 2f, content.width - 4f, 22f), l.v == 0 ? "—" : (l.v > 0 ? "+" : "") + l.v);
                Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
                y += 24f;
            }
            Widgets.EndScrollView();
        }

        private static void History(Rect r, WorldComponent_Campaign c)
        {
            Page_ChooseFaction.Panel(r);
            var inner = r.ContractedBy(12f);
            GUI.color = Bronze; Text.Font = GameFont.Tiny;
            Widgets.Label(new Rect(inner.x, inner.y, inner.width, 18f), "TREASURY AND INCOME, PAST TURNS");
            Text.Font = GameFont.Small; GUI.color = Color.white;
            var th = c.treasuryHistory; var ih = c.incomeHistory;
            var chart = new Rect(inner.x + 44f, inner.y + 24f, inner.width - 48f, inner.height - 46f);
            if (th == null || th.Count == 0)
            {
                GUI.color = Color.gray; Widgets.Label(new Rect(inner.x, inner.y + 30f, inner.width, 44f), "The books show the turns to come: end a turn to start them."); GUI.color = Color.white;
                return;
            }
            int n = Mathf.Min(30, th.Count);
            var ts = th.Skip(th.Count - n).ToList(); var ins = ih.Skip(ih.Count - n).ToList();
            float max = Mathf.Max(1f, ts.Max(v => Mathf.Abs(v)), ins.Count > 0 ? ins.Max(v => Mathf.Abs(v)) : 0f);
            bool neg = ts.Any(v => v < 0) || ins.Any(v => v < 0);
            float zero = neg ? chart.y + chart.height / 2f : chart.yMax;
            float scale = (neg ? chart.height / 2f : chart.height) / max;
            GUI.color = new Color(1f, 1f, 1f, 0.15f); Widgets.DrawLineHorizontal(chart.x, zero, chart.width); GUI.color = Color.white;
            Text.Font = GameFont.Tiny; GUI.color = new Color(0.75f, 0.7f, 0.62f);
            Text.Anchor = TextAnchor.MiddleRight;
            Widgets.Label(new Rect(inner.x, chart.y - 8f, 40f, 16f), Mathf.RoundToInt(max).ToString());
            Widgets.Label(new Rect(inner.x, zero - 8f, 40f, 16f), "0");
            Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
            float bw = chart.width / n;
            for (int i = 0; i < n; i++)
            {
                float x = chart.x + i * bw;
                float v = ts[i] * scale;
                var bar = v >= 0 ? new Rect(x + 1f, zero - v, bw * 0.62f - 1f, v) : new Rect(x + 1f, zero, bw * 0.62f - 1f, -v);
                GUI.DrawTexture(bar, v >= 0 ? BarUp : BarDown);
                if (i < ins.Count)
                {
                    float iv = ins[i] * scale;
                    var ib = iv >= 0 ? new Rect(x + bw * 0.62f, zero - iv, bw * 0.3f, iv) : new Rect(x + bw * 0.62f, zero, bw * 0.3f, -iv);
                    GUI.DrawTexture(ib, iv >= 0 ? BarIncome : BarDown);
                }
                int turnNo = c.turn - (n - 1 - i) - 1;
                TooltipHandler.TipRegion(new Rect(x, chart.y, bw, chart.height), $"Turn {turnNo}\nTreasury: {ts[i]:N0}\nIncome: {(i < ins.Count ? ins[i] : 0):+0;-0;0}");
            }
            GUI.DrawTexture(new Rect(inner.x, inner.yMax - 14f, 10f, 10f), BarUp);
            Widgets.Label(new Rect(inner.x + 14f, inner.yMax - 18f, 120f, 18f), "treasury");
            GUI.DrawTexture(new Rect(inner.x + 90f, inner.yMax - 14f, 10f, 10f), BarIncome);
            Widgets.Label(new Rect(inner.x + 104f, inner.yMax - 18f, 160f, 18f), "income of the turn");
            Text.Font = GameFont.Small;
        }

        private void Books(Rect r, WorldComponent_Campaign c)
        {
            Page_ChooseFaction.Panel(r);
            var inner = r.ContractedBy(12f);
            GUI.color = Bronze; Text.Font = GameFont.Tiny;
            Widgets.Label(new Rect(inner.x, inner.y, inner.width, 18f), "THE BOOKS: EVERY PAYMENT, NEWEST FIRST");
            Text.Font = GameFont.Small; GUI.color = Color.white;
            var entries = (c.ledger ?? new List<string>()).AsEnumerable().Reverse().Select(s => s.Split(new[] { '|' }, 3)).Where(p => p.Length == 3).ToList();
            var view = new Rect(inner.x, inner.y + 22f, inner.width, inner.height - 22f);
            var content = new Rect(0f, 0f, view.width - 16f, Mathf.Max(view.height, entries.Count * 22f));
            Widgets.BeginScrollView(view, ref bookScroll, content);
            if (entries.Count == 0) { GUI.color = Color.gray; Widgets.Label(new Rect(0f, 0f, content.width, 22f), "No payments yet."); GUI.color = Color.white; }
            float y = 0f;
            foreach (var p in entries)
            {
                int.TryParse(p[1], out int v);
                var row = new Rect(0f, y, content.width, 22f);
                if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);
                Text.Font = GameFont.Tiny; GUI.color = new Color(0.75f, 0.7f, 0.62f);
                Widgets.Label(new Rect(4f, y + 3f, 56f, 18f), "Turn " + p[0]);
                Text.Font = GameFont.Small; GUI.color = Color.white;
                Widgets.Label(new Rect(62f, y + 1f, content.width - 140f, 22f), p[2].Truncate(content.width - 140f));
                GUI.color = v >= 0 ? Good : Bad; Text.Anchor = TextAnchor.UpperRight;
                Widgets.Label(new Rect(0f, y + 1f, content.width - 4f, 22f), (v > 0 ? "+" : "") + v);
                Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
                y += 22f;
            }
            Widgets.EndScrollView();
        }
    }
}
