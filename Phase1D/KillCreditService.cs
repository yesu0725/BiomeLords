using UnityEngine;
using BiomeLords.Config;
using BiomeLords.Data;
using BiomeLords.Util;

namespace BiomeLords.Phase1D
{
    /// <summary>
    /// Delivers kill credit and Lord event endings across the network.
    ///
    /// A creature's death is only known to its owner (another player's client, or the
    /// dedicated server), while kill counters, the Forsaken Power and the defeat
    /// record live on the killing player's client. The owner sends the prefab name and
    /// Lord id there with a routed RPC.
    /// </summary>
    public static class KillCreditService
    {
        private const string CreditRpc = "BiomeLords_KillCredit";
        private const string EventEndRpc = "BiomeLords_LordEventEnd";

        private static ZRoutedRpc _registeredOn;

        /// <summary>Register on the current ZRoutedRpc instance. Called from a
        /// Game.Start postfix on every client and on the server.</summary>
        public static void RegisterRpc()
        {
            var rpc = ZRoutedRpc.instance;
            if (rpc == null || rpc == _registeredOn) return;
            rpc.Register<string, string>(CreditRpc, OnCreditRpc);
            rpc.Register<string>(EventEndRpc, OnEventEndRpc);
            _registeredOn = rpc;
        }

        /// <summary>Owner side: credit whoever landed the fatal hit, if it was a player.</summary>
        public static void CreditAttacker(ZDOID attackerId, string prefabName, string lordId)
        {
            if (attackerId.IsNone() || ZDOMan.instance == null) return;

            var local = Player.m_localPlayer;
            if (local != null && local.GetZDOID() == attackerId)
            {
                Credit(local, prefabName, lordId);
                return;
            }

            var zdo = ZDOMan.instance.GetZDO(attackerId);
            if (zdo == null || zdo.GetPrefab() != "Player".GetStableHashCode()) return;
            long owner = zdo.GetOwner();
            if (owner == 0L || ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.InvokeRoutedRPC(owner, CreditRpc, prefabName, lordId);
        }

        /// <summary>Owner side: end the Lord's world event on the server and every client.</summary>
        public static void BroadcastEventEnd(string eventName)
        {
            if (string.IsNullOrEmpty(eventName) || ZRoutedRpc.instance == null) return;
            ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, EventEndRpc, eventName);
        }

        private static void OnEventEndRpc(long sender, string eventName)
        {
            // Only BiomeLords' own events can be ended this way.
            if (!RegisteredLords.EventByPrefab.ContainsValue(eventName)) return;

            var sys = RandEventSystem.instance;
            var current = sys?.GetCurrentRandomEvent();
            if (current == null || current.m_name != eventName) return;

            sys.ResetRandomEvent();
            if (LordConfig.DebugLogging.Value)
                Jotunn.Logger.LogInfo($"[BiomeLords] Ended event {eventName} on Lord death.");
        }

        private static void OnCreditRpc(long sender, string prefabName, string lordId)
        {
            if (!LordConfig.EnableKillTracking.Value) return;
            var player = Player.m_localPlayer;
            if (player == null || string.IsNullOrEmpty(prefabName)) return;

            // Accept only a real Lord prefab with its own id, or a real kill target.
            if (!string.IsNullOrEmpty(lordId))
            {
                if (!RegisteredLords.LordIdByPrefab.TryGetValue(prefabName, out var id) || id != lordId) return;
            }
            else if (LordRegistry.FindByKillTarget(prefabName) == null) return;

            Credit(player, prefabName, lordId);
        }

        /// <summary>Runs on the killer's own client.</summary>
        private static void Credit(Player killer, string prefabName, string lordId)
        {
            // Reset kill counts AND record the kill as a unique key so the player
            // can claim this Lord's Forsaken Power at a pedestal.
            var def = string.IsNullOrEmpty(lordId) ? null : LordRegistry.ById(lordId);
            if (def != null)
            {
                killer.AddUniqueKey(BiomeLords.Phase1C.PowerClaimSystem.DefeatKey(def.Id));
                LordDefeatStore.RecordDefeat(def.Id);

                foreach (var t in def.KillTargets) KillStore.Set(killer, t, 0);
                killer.Message(MessageHud.MessageType.Center,
                    $"The hunt resets. Prove yourself again to summon the {def.DisplayName}.");

                // Auto-award this Lord's Forsaken Power (replaces current GP).
                BiomeLords.Phase1C.PowerClaimSystem.GrantOnDefeat(killer, def.Id);

                if (LordConfig.DebugLogging.Value)
                    Jotunn.Logger.LogInfo($"[BiomeLords] Reset kill counters for {def.Id}, recorded defeat, awarded GP.");
            }

            var lord = LordRegistry.FindByKillTarget(prefabName);
            if (lord == null) return;

            int total = KillStore.Increment(killer, prefabName);
            if (LordConfig.DebugLogging.Value)
            {
                int progress = KillStore.SumFor(killer, lord.KillTargets);
                int req = LordConfig.KillRequirement(lord.Id);
                Jotunn.Logger.LogInfo(
                    $"[BiomeLords] {killer.GetPlayerName()} killed {prefabName} " +
                    $"({total} of this type). {lord.DisplayName}: {progress}/{req}.");
            }
        }
    }
}
