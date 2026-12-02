using HarmonyLib;
using BiomeLords.Config;
using BiomeLords.Phase1D;

namespace BiomeLords.Patches
{
    /// <summary>
    /// Valkyrie's Sight (Fallen Valkyrie Lord blessing): while blessed, the map
    /// reveals land in a wider radius around you as you travel.
    ///
    /// Vanilla's Minimap.UpdateExplore calls Explore(position, m_exploreRadius)
    /// every m_exploreInterval seconds. The prefix scales m_exploreRadius for that
    /// one call and the finalizer puts the old value back, so a map mod that sets
    /// its own radius keeps it and simply gets multiplied too.
    /// </summary>
    [HarmonyPatch(typeof(Minimap), "UpdateExplore")]
    public static class Minimap_UpdateExplore_ValkyrieSight
    {
        [HarmonyPrefix]
        public static void Prefix(Minimap __instance, Player player, out float __state)
        {
            __state = -1f;
            if (player == null || !ReferenceEquals(player, Player.m_localPlayer)) return;
            float mult = LordConfig.ValkyrieSightRadiusMultiplier?.Value ?? 2f;
            if (mult <= 1f || !ChoosersReprieveService.HasBlessing(player)) return;

            __state = __instance.m_exploreRadius;
            __instance.m_exploreRadius = __state * mult;
        }

        [HarmonyFinalizer]
        public static void Finalizer(Minimap __instance, float __state)
        {
            if (__state >= 0f) __instance.m_exploreRadius = __state;
        }
    }
}
