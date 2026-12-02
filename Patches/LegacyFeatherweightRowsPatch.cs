using HarmonyLib;
using BiomeLords.Util;

namespace BiomeLords.Patches
{
    /// <summary>
    /// Hook for <see cref="LegacyFeatherweightRows"/>: on the local player's first
    /// spawn after the update, items left in Featherweight's retired rows are crated
    /// before vanilla's DropInvalidItems (run by Player.SetInventorySize inside
    /// Player.OnSpawned) throws them on the ground. The OnSpawned postfix in
    /// BlessingPersistencePatch marks the character done, so this runs once.
    /// </summary>
    [HarmonyPatch(typeof(Humanoid), nameof(Humanoid.DropInvalidItems))]
    public static class Humanoid_DropInvalidItems_LegacyFeatherweightRows
    {
        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        public static void Prefix(Humanoid __instance)
        {
            var p = Player.m_localPlayer;
            if (p == null || !ReferenceEquals(__instance, p)) return;

            // Never block the vanilla call — worst case vanilla drops what it would
            // have dropped anyway.
            try { LegacyFeatherweightRows.RescueBeforeDrop(p); }
            catch (System.Exception ex)
            {
                Jotunn.Logger.LogWarning($"[BiomeLords] Retired Featherweight row rescue skipped: {ex.Message}");
            }
        }
    }
}
