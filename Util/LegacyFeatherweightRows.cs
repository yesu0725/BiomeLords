using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using BiomeLords.Phase1C;

namespace BiomeLords.Util
{
    /// <summary>
    /// One-time rescue of items left in Featherweight's retired inventory rows.
    ///
    /// Up to 0.6.15 the Fallen Valkyrie Lord's blessing added extra rows BELOW the
    /// player's grid, and BiomeLords kept them alive across spawns by patching the
    /// inventory size. 0.6.16 replaced that blessing (Chooser's Reprieve + Valkyrie's
    /// Sight) and removed every inventory patch, so a character saved while blessed
    /// can come back with items sitting below the grid. Inventory.Load keeps them
    /// (it passes skipValidPositionCheck), but the very next step of the spawn —
    /// Player.SetInventorySize → Humanoid.DropInvalidItems — would throw them on the
    /// ground. LegacyFeatherweightRowsPatch calls <see cref="RescueBeforeDrop"/> just
    /// before that drop and moves those items into CargoCrates at the player's feet
    /// instead, the same way switching away from Featherweight always did.
    ///
    /// Scope is deliberately narrow so it can never take another mod's rows:
    ///   • only the local player's first spawn after the update (a custom-data flag,
    ///     <see cref="RetiredKey"/>, set in the OnSpawned postfix);
    ///   • only if the saved blessing is the Fallen Valkyrie's (nobody else could
    ///     have items in those rows — switching blessings always crated them);
    ///   • only items vanilla is about to drop anyway, so the result is never worse
    ///     than without the rescue;
    ///   • never with ExtraSlots / AzuExtendedPlayerInventory (Featherweight never
    ///     added rows there) and never in ComfyQuickSlots' 5th row.
    /// Inventory mods that replace Player.SetInventorySize (e.g. PackPanel) never
    /// reach DropInvalidItems, so they re-place the items with their own logic.
    ///
    /// Remove this class and its patch once 0.6.15 saves are no longer a concern.
    /// </summary>
    public static class LegacyFeatherweightRows
    {
        /// <summary>Player.m_customData flag: the retired rows have been dealt with.</summary>
        public const string RetiredKey = "BiomeLords.FeatherweightRowsRetired";

        private const int VanillaHeight = 4;

        private const string ComfyQuickSlotsGuid = "com.bruce.valheim.comfyquickslots";

        /// <summary>Mods that own the player grid; Featherweight never added rows with them.</summary>
        private static readonly string[] SlotModGuids =
        {
            "shudnal.ExtraSlots",
            "Azumatt.AzuExtendedPlayerInventory",
        };

        public static bool IsRetired(Player p) =>
            p?.m_customData != null && p.m_customData.ContainsKey(RetiredKey);

        public static void MarkRetired(Player p)
        {
            if (p?.m_customData != null) p.m_customData[RetiredKey] = "1";
        }

        /// <summary>Called right before vanilla drops out-of-grid items on the local
        /// player. Crates the ones that can only have come from Featherweight's rows.</summary>
        public static void RescueBeforeDrop(Player p)
        {
            if (p == null || IsRetired(p)) return;
            if (BlessingSystem.GetActiveBlessing(p) != StatusEffectFactory.FallerValkyrieLordSpiritSE) return;

            var plugins = BepInEx.Bootstrap.Chainloader.PluginInfos;
            if (SlotModGuids.Any(plugins.ContainsKey)) return;

            var inv = p.GetInventory();
            if (inv == null) return;

            // ComfyQuickSlots keeps its armour/quick-slot row at y = 4; Featherweight's
            // rows always started below it there.
            int floor = Mathf.Max(inv.GetHeight(),
                plugins.ContainsKey(ComfyQuickSlotsGuid) ? VanillaHeight + 1 : 0);

            var strays = inv.GetAllItems()
                .Where(it => it.m_gridPos.y >= floor
                             && it.m_gridPos.x >= 0 && it.m_gridPos.x < inv.GetWidth())
                .ToList();
            if (strays.Count == 0) return;

            SpillToCrate(p, inv, strays);
        }

        private static void SpillToCrate(Player p, Inventory inv, List<ItemDrop.ItemData> items)
        {
            var prefab = GetCratePrefab();
            Container crate = null;
            int crateCount = 0;
            int dropped = 0;

            foreach (var it in items)
            {
                bool placed = false;

                if (prefab != null)
                {
                    // A fresh crate whenever the current one fills up. Several default
                    // crates rather than one enlarged crate: a Container rebuilds its
                    // inventory from the prefab size on world reload, so an over-sized
                    // crate would lose items.
                    if (crate == null)
                        crate = SpawnCrate(p, prefab, crateCount++);

                    placed = crate != null && crate.GetInventory().AddItem(it);
                    if (!placed && crate != null)
                    {
                        crate = SpawnCrate(p, prefab, crateCount++);
                        placed = crate != null && crate.GetInventory().AddItem(it);
                    }
                }

                if (!placed)
                {
                    // No crate prefab at all — last-resort ground drop.
                    ItemDrop.DropItem(it, it.m_stack,
                        p.transform.position + Vector3.up * 0.5f, Quaternion.identity);
                    dropped++;
                }
                inv.RemoveItem(it);
            }

            p.Message(MessageHud.MessageType.Center,
                crateCount > 0
                    ? "$biomelords_featherweight_crate"
                    : "$biomelords_featherweight_dropped");

            Jotunn.Logger.LogInfo(
                $"[BiomeLords] Retired Featherweight rows: {items.Count} item(s) moved out " +
                $"({crateCount} crate(s), ground-dropped={dropped}).");
        }

        /// <summary>Instantiates one CargoCrate (the crate a broken cart/ship spills
        /// into), fanned out by index so several crates don't stack on one spot.</summary>
        private static Container SpawnCrate(Player p, GameObject prefab, int index)
        {
            if (prefab == null) return null;

            float angle = (index - 1) * 25f;
            var dir = Quaternion.Euler(0f, angle, 0f) * p.transform.forward;
            var pos = p.transform.position + dir * 1.5f + Vector3.up * 0.5f;

            var go = Object.Instantiate(prefab, pos, Quaternion.identity);
            return go != null ? go.GetComponent<Container>() : null;
        }

        private static GameObject GetCratePrefab()
        {
            var zs = ZNetScene.instance;
            if (zs == null) return null;

            var crate = zs.GetPrefab("CargoCrate");
            if (crate != null) return crate;

            // Fallback: whatever loot container the Cart drops on destruction
            // (Container.m_destroyedLootPrefab), so we track vanilla if it renames.
            var cart = zs.GetPrefab("Cart");
            var cont = cart != null ? cart.GetComponentInChildren<Container>() : null;
            return cont != null ? cont.m_destroyedLootPrefab : null;
        }
    }
}
