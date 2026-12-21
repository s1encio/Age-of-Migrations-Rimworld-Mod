using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace AgeOfMigrations
{
    /// <summary>The look of the whole mod, taken from the title screen: near-black panels with hairline edges in bone,
    /// a small ember mark, warm off-white lettering. Buttons are dark plates that light up with the same band and mark
    /// as the menu entries.</summary>
    [StaticConstructorOnStartup]
    public static class UIStyle
    {
        public static readonly Color Fill = new Color(0.055f, 0.05f, 0.045f, 0.94f);
        public static readonly Color Hair = new Color(0.82f, 0.76f, 0.66f, 0.26f);
        public static readonly Color HairLit = new Color(0.9f, 0.82f, 0.68f, 0.55f);
        public static readonly Color Bone = new Color(0.86f, 0.82f, 0.75f);
        public static readonly Color Lit = new Color(1f, 0.93f, 0.82f);
        public static readonly Color Ember = new Color(0.84f, 0.47f, 0.24f);
        /// <summary>Headings: the warm accent that replaces the old bronze.</summary>
        public static readonly Color Accent = new Color(0.88f, 0.6f, 0.38f);
        public static readonly Color Red = new Color(0.72f, 0.3f, 0.22f);
        private static readonly Texture2D Band = ContentFinder<Texture2D>.Get("UI/Menu/LR_MenuHoverBand", false);

        private static void Box(Rect r, Color c)
        {
            Widgets.DrawBoxSolid(new Rect(r.x, r.y, r.width, 1f), c);
            Widgets.DrawBoxSolid(new Rect(r.x, r.yMax - 1f, r.width, 1f), c);
            Widgets.DrawBoxSolid(new Rect(r.x, r.y + 1f, 1f, r.height - 2f), c);
            Widgets.DrawBoxSolid(new Rect(r.xMax - 1f, r.y + 1f, 1f, r.height - 2f), c);
        }

        /// <summary>A panel: dark fill, a hairline edge and the ember mark in its top-left corner.</summary>
        public static void Panel(Rect r, bool mark = true)
        {
            Widgets.DrawBoxSolid(r, Fill);
            Widgets.DrawBoxSolid(new Rect(r.x + 1f, r.y + 1f, r.width - 2f, Mathf.Min(40f, r.height / 3f)), new Color(1f, 1f, 1f, 0.018f));
            Box(r, Hair);
            if (mark)
            {
                Widgets.DrawBoxSolid(new Rect(r.x, r.y, 18f, 2f), Ember);
                Widgets.DrawBoxSolid(new Rect(r.x, r.y, 2f, 18f), Ember);
            }
        }

        /// <summary>A recessed cell, for slots and cards.</summary>
        public static void Slot(Rect r)
        {
            Widgets.DrawBoxSolid(r, new Color(0f, 0f, 0f, 0.4f));
            Box(r, new Color(Hair.r, Hair.g, Hair.b, 0.18f));
        }

        public static void Line(float x, float y, float w) => Widgets.DrawBoxSolid(new Rect(x, y, w, 1f), Hair);

        /// <summary>The window background for the mod's dialogs, in place of RimWorld's grey.</summary>
        public static void WindowBg(Window w, Rect inRect, float margin)
        {
            w.doWindowBackground = false;
            w.drawShadow = true;
            Panel(inRect.ExpandedBy(margin));
        }

        /// <summary>Widgets.ButtonText in the mod's style: a dark plate with a hairline edge; on hover the band and the
        /// ember mark of the menu entries, and lit lettering. Same arguments and result as the vanilla call.</summary>
        public static bool Button(Rect r, string label, bool drawBackground = true, bool doMouseoverSound = true, bool active = true)
        {
            bool over = active && Mouse.IsOver(r);
            if (drawBackground)
            {
                Widgets.DrawBoxSolid(r, new Color(0.075f, 0.068f, 0.06f, 0.95f));
                if (over && Band != null) GUI.DrawTexture(r, Band);
                Box(r, over ? HairLit : Hair);
                if (over) Widgets.DrawBoxSolid(new Rect(r.x, r.y + r.height * 0.22f, 2f, r.height * 0.56f), Ember);
            }
            var anchor = Text.Anchor; var col = GUI.color;
            Text.Anchor = TextAnchor.MiddleCenter;
            GUI.color = !active ? new Color(Bone.r, Bone.g, Bone.b, 0.4f) : over ? Lit : Bone;
            Widgets.Label(new Rect(r.x + 4f, r.y, r.width - 8f, r.height), label);
            Text.Anchor = anchor; GUI.color = col;
            if (doMouseoverSound) MouseoverSounds.DoRegion(r);
            if (!active) return false;
            if (Widgets.ButtonInvisible(r, false)) { SoundDefOf.Click.PlayOneShotOnCamera(); return true; }
            return false;
        }
    }
}
