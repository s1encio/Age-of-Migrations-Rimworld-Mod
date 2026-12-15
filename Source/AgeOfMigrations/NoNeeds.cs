using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace AgeOfMigrations
{
    // Soldiers of this mod are not colonists to be fed and put to bed: people have no needs (food, sleep, comfort,
    // recreation, mood...) and never break down (no berserk, no psychotic wandering, no sulking).

    [HarmonyPatch(typeof(Pawn_NeedsTracker), "ShouldHaveNeed")]
    public static class Patch_NoNeeds
    {
        public static void Postfix(Pawn ___pawn, ref bool __result)
        {
            if (__result && ___pawn?.RaceProps != null && ___pawn.RaceProps.Humanlike) __result = false;
        }
    }

    [HarmonyPatch(typeof(MentalStateHandler), nameof(MentalStateHandler.TryStartMentalState))]
    public static class Patch_NoMentalBreaks
    {
        public static bool Prefix(Pawn ___pawn, ref bool __result)
        {
            if (___pawn?.RaceProps == null || !___pawn.RaceProps.Humanlike) return true;
            __result = false;
            return false;
        }
    }

    /// <summary>People already in the world lose their needs, and anyone in a fit comes out of it, when they appear on a map.</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.SpawnSetup))]
    public static class Patch_NoNeedsOnSpawn
    {
        public static void Postfix(Pawn __instance)
        {
            if (__instance?.RaceProps == null || !__instance.RaceProps.Humanlike) return;
            try
            {
                __instance.needs?.AddOrRemoveNeedsAsAppropriate();
                if (__instance.InMentalState) __instance.MentalState?.RecoverFromState();
            }
            catch (System.Exception e) { Log.ErrorOnce("[Age of Migrations] needs: " + e.Message, 77901); }
        }
    }
}
