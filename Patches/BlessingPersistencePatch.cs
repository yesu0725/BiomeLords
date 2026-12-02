using HarmonyLib;
using BiomeLords.Config;
using BiomeLords.Phase1C;
using BiomeLords.Phase1D;
using BiomeLords.Util;

namespace BiomeLords.Patches
{
    /// <summary>
    /// Blessing persistence — re-applies the player's active blessing on every
    /// spawn so it survives logout (and death). The active blessing SE name is
    /// stored in Player.m_customData (serialized with the character) by
    /// BlessingSystem; here we read it back and re-add the SE from the registry
    /// WITHOUT consuming any pedestal charges.
    ///
    /// The SE is re-applied in a PREFIX, before the vanilla OnSpawned body. Inside
    /// it, Player.SetInventorySize runs Humanoid.DropInvalidItems, and on the first
    /// spawn after 0.6.16 LegacyFeatherweightRows needs to know the character was
    /// blessed by the Fallen Valkyrie to crate items left in the retired rows. It
    /// reads the persisted name, so the order is not strictly required for that any
    /// more, but anything else that checks the blessing during the spawn sees it.
    ///
    /// The postfix marks the retired rows as dealt with (so the rescue runs once per
    /// character) and restores the Chooser's Reprieve countdown, since status effects
    /// are not saved with the character.
    /// </summary>
    [HarmonyPatch(typeof(Player), nameof(Player.OnSpawned))]
    public static class Player_OnSpawned_BlessingPersistence
    {
        [HarmonyPrefix]
        public static void Prefix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;

            var seName = BlessingSystem.GetActiveBlessing(__instance);
            if (!string.IsNullOrEmpty(seName) &&
                StatusEffectFactory.ByName.TryGetValue(seName, out var se) && se != null)
            {
                var seman = __instance.GetSEMan();
                if (seman != null && !seman.HaveStatusEffect(se.NameHash()))
                {
                    seman.AddStatusEffect(se, resetTime: true);
                    if (LordConfig.DebugLogging.Value)
                        Jotunn.Logger.LogInfo($"[BiomeLords] Re-applied persisted blessing {seName} on spawn.");
                }
            }
        }

        [HarmonyPostfix]
        public static void Postfix(Player __instance)
        {
            if (__instance != Player.m_localPlayer) return;

            LegacyFeatherweightRows.MarkRetired(__instance);
            ChoosersReprieveService.OnSpawned(__instance);
        }
    }
}
