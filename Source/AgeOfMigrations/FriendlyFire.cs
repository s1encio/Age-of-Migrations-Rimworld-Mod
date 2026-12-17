using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace AgeOfMigrations
{
    // An arrow that falls among your allies, a stray javelin, a charge that runs over a friend: none of it turns an
    // allied people against you. In a battle the sides are set by the battle and nothing on the field changes them;
    // elsewhere, only harm meant for an ally (not a miss that hit him) still counts.

    /// <summary>In a battle, no goodwill is lost for anything done on the field.</summary>
    [HarmonyPatch(typeof(Faction), nameof(Faction.TryAffectGoodwillWith))]
    public static class Patch_NoGoodwillLossInBattle
    {
        public static bool Prefix(object[] __args, ref bool __result)
        {
            int change = __args.OfType<int>().FirstOrDefault();
            if (change >= 0 || !CustomBattle.Active) return true;
            __result = false;
            return false;
        }
    }

    /// <summary>Hurt by accident (the blow or the shot was meant for someone else): no offence taken.</summary>
    [HarmonyPatch(typeof(Faction), nameof(Faction.Notify_MemberTookDamage))]
    public static class Patch_AccidentalHarm
    {
        public static bool Prefix(Faction __instance, object[] __args)
        {
            var member = __args.OfType<Pawn>().FirstOrDefault();
            var dinfo = __args.OfType<DamageInfo>().Cast<DamageInfo?>().FirstOrDefault();
            return member == null || dinfo == null || !FriendlyFire.Forgiven(__instance, member, dinfo.Value);
        }
    }

    /// <summary>Killed by accident: no offence taken either.</summary>
    [HarmonyPatch]
    public static class Patch_AccidentalDeath
    {
        static MethodBase TargetMethod() => AccessTools.GetDeclaredMethods(typeof(Faction)).FirstOrDefault(m => m.Name == "Notify_MemberDied");
        static bool Prepare() => TargetMethod() != null;

        public static bool Prefix(Faction __instance, object[] __args)
        {
            var member = __args.OfType<Pawn>().FirstOrDefault();
            var dinfo = __args.OfType<DamageInfo?>().FirstOrDefault() ?? __args.OfType<DamageInfo>().Cast<DamageInfo?>().FirstOrDefault();
            if (member == null || dinfo == null) return true;
            return !FriendlyFire.Forgiven(__instance, member, dinfo.Value);
        }
    }

    public static class FriendlyFire
    {
        public static bool Forgiven(Faction victim, Pawn member, DamageInfo dinfo)
        {
            var by = dinfo.Instigator?.Faction;
            if (victim == null || by == null || by == victim || victim.HostileTo(by)) return false;
            if (CustomBattle.Active) return true;                         // nothing on a battlefield changes the sides
            var meant = dinfo.IntendedTarget;
            return meant != null && meant != member;                      // a miss that struck a friend
        }
    }
}
