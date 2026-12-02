using HarmonyLib;
using BiomeLords.Phase1D;

namespace BiomeLords.Patches
{
    /// <summary>
    /// Chooser's Reprieve hook. Character.ApplyDamage is where every player HP loss
    /// lands, after armour and resistances (RPC_Damage, burning, poison and smoke all
    /// call it), so a lethal hit is caught here whatever its source. Local player only:
    /// ApplyDamage runs on the character's owner, which for a player is their client.
    ///
    /// Priority.Last so other mods' prefixes that change the hit run first and the
    /// lethal check sees the final number.
    /// </summary>
    [HarmonyPatch(typeof(Character), nameof(Character.ApplyDamage))]
    public static class Character_ApplyDamage_ChoosersReprieve
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.Last)]
        public static bool Prefix(Character __instance, HitData hit)
        {
            if (!(__instance is Player p) || !ReferenceEquals(p, Player.m_localPlayer)) return true;
            try { return ChoosersReprieveService.BeforeDamage(p, hit); }
            catch (System.Exception ex)
            {
                Jotunn.Logger.LogWarning($"[BiomeLords] Chooser's Reprieve check skipped: {ex.Message}");
                return true;
            }
        }
    }
}
