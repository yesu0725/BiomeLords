using System.Collections.Generic;
using HarmonyLib;
using BiomeLords.Config;
using BiomeLords.Data;
using BiomeLords.Phase1D;
using BiomeLords.Util;

namespace BiomeLords.Patches
{
    /// <summary>
    /// Tracks creature kills.
    ///
    /// The death is detected in Character.OnDeath on the client or server that OWNS
    /// the creature, because only the owner knows when a hit was fatal
    /// (Character.Damage just sends RPC_Damage to the owner). The attacker comes from
    /// the creature's last hit. If the attacker is this machine's player the kill is
    /// credited here; otherwise a routed RPC asks the attacker's client to credit it
    /// (see <see cref="KillCreditService"/>). A Lord's death also ends its world
    /// event and plays its death FX here, once.
    ///
    /// Prefab match uses gameObject.name with "(Clone)" stripped, because
    /// Character.m_name is a localization token (e.g. "$enemy_neck").
    /// </summary>
    [HarmonyPatch(typeof(Character), nameof(Character.OnDeath))]
    public static class Character_OnDeath_KillTracker
    {
        // OnDeath destroys the creature, but Unity defers that to the end of the
        // frame, so remember what was handled in case it is called twice.
        private static readonly HashSet<ZDOID> Handled = new HashSet<ZDOID>();

        [HarmonyPrefix]
        public static void Prefix(Character __instance, ZNetView ___m_nview, HitData ___m_lastHit)
        {
            // A failure here must never block the vanilla death.
            try { Handle(__instance, ___m_nview, ___m_lastHit); }
            catch (System.Exception ex)
            {
                Jotunn.Logger.LogWarning($"[BiomeLords] Kill tracking failed: {ex}");
            }
        }

        private static void Handle(Character creature, ZNetView nview, HitData lastHit)
        {
            if (!LordConfig.EnableKillTracking.Value) return;
            if (creature == null || creature is Player) return;   // ignore player deaths
            if (nview == null || !nview.IsValid() || !nview.IsOwner()) return;
            if (!Handled.Add(nview.GetZDO().m_uid)) return;

            string prefabName = StripClone(creature.gameObject.name);
            string lordId = RegisteredLords.LordIdFor(creature);

            // A Lord died: end its event and play the death sequence.
            if (RegisteredLords.IsLord(creature))
            {
                KillCreditService.BroadcastEventEnd(RegisteredLords.EventFor(creature));
                BiomeLords.Phase1B.LordFx.PlayDeath(lordId ?? "neck_lord", creature.transform.position);
            }

            if (lordId == null && LordRegistry.FindByKillTarget(prefabName) == null) return;
            if (lastHit == null) return;

            KillCreditService.CreditAttacker(lastHit.m_attacker, prefabName, lordId ?? "");
        }

        private static string StripClone(string n)
        {
            if (string.IsNullOrEmpty(n)) return n;
            const string suffix = "(Clone)";
            return n.EndsWith(suffix) ? n.Substring(0, n.Length - suffix.Length) : n;
        }
    }
}
