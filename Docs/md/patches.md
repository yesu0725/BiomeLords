# BiomeLords — Harmony Patches

All patches live in `Patches/`. They are applied per-class in `Plugin.Awake`:
```csharp
new HarmonyLib.PatchClassProcessor(_harmony, t).Patch();
```
A thrown exception skips only that class — the rest of the mod loads normally.

See also: [systems.md](systems.md), [architecture.md](architecture.md)

---

## Kill tracking

### `KillTrackerPatch` (`Patches/KillTrackerPatch.cs`)

**Target:** `Character.OnDeath` prefix, acting only on the creature's owner (0.6.17)  
**What it does:**

- Takes the attacker from the creature's last hit. A local attacker is credited directly; a
  remote one gets the routed RPC `BiomeLords_KillCredit` (prefab, Lord id) from
  `Phase1D/KillCreditService.cs`, which checks both before crediting.
- Regular kill-target creatures: increments `KillStore` for the relevant Lord.
- Lord deaths, on the owner: `BiomeLords_LordEventEnd` to everybody (ends the tied world
  event) and the per-Lord death VFX.
- Lord deaths, on the killer's client: adds `PowerClaimSystem.DefeatKey(def.Id)`, calls
  `LordDefeatStore.RecordDefeat`, resets the Lord's kill counters and grants the Forsaken Power.
- Known limit: a kill finished by burning or poison ticks has no attacker on the last hit and
  is not credited (same as before 0.6.17).

**Gated by:** `LordConfig.EnableKillTracking`

---

## Lord combat & boss scaling

### `LordDamageBoostPatch` (`Patches/LordDamageBoostPatch.cs`)

**Target:** `Character.Damage` prefix  
**What it does:** Three paths, evaluated in order:

1. **Greydwarf Lord ranged poison orb guard** — When `lordId == "greydwarf_lord"` and
   `hit.m_damage.m_poison > 0 && hit.m_damage.m_blunt == 0` (the vanilla ranged orb
   arrives with only poison set), rewrites the hit as pure 36 poison (`poisonMag × mult`;
   36 = vanilla Greydwarf Shaman poison spit, 30, ×1.2), clears all other fields, and
   returns early. The `blunt == 0` guard ensures this path
   only runs for the ranged orb — after Poison Nova fires, the melee profile carries both
   blunt AND poison, so the standard profile path handles post-nova melee correctly.

2. **Lord** (has a resolved profile in `LordProfileRegistry`, or falls back to its own
   `LordAttackProfile`): **overwrites** the hit's combat damage with `profile × mult`
   (`mult` = `LordDamageRegistry.Get`, default 1.0). chop/pickaxe are left as the native
   weapon's values; generic `m_damage` is zeroed.

3. **Vanilla boss** (registered in `LordDamageRegistry` but no profile): legacy path —
   multiplies all native damage fields by `mult` (the magnitude ratio), preserving the
   boss's own damage/elemental types.

All paths also set `m_pushForce ×= 1.5` and `m_backstabBonus = 1` (ignore backstab cheese).  
**Guard:** Runs only when `RegisteredLords.IsLord(attacker)` OR `LordDamageRegistry.Has(attacker)`.  
**Note:** Runs before TamedWolfPatch — no collision since they guard on different conditions.  
**Gotcha — heal aoe:** The vanilla `Greydwarf_Shaman` has a `greydwarf_shaman_heal` attack item whose AoE fires through `Character.Damage` with the Lord as attacker, causing this patch to convert it to 60 blunt and hit everything in range. Fix: `CreatureFactory.BuildGreydwarfShamanLord` strips the heal item from `m_defaultItems` before cloning and replays its animation + VFX manually via `GreydwarfLordBrain.HealRoutine` (with all `Aoe`/`Projectile` components stripped from spawned effects).

### `LordAutoRegisterPatch` — `Character_Awake_LordAutoRegister` (`Patches/LordAutoRegisterPatch.cs`)

**Target:** `Character.Awake` postfix  
**What it does:** For any Lord that wakes without going through `SummonService.ApplyScaling`
(cheat-spawn, save+reload mid-fight), bakes its convergence-resolved profile into
`LordProfileRegistry` and its `config × intrinsic` mult into `LordDamageRegistry` — using
the same `LordAttackProfile.Resolve` + `LordDefeatStore` progression source as the Horn
spawn path, so every spawn path converges identically. Skips if already registered.

### `VanillaBossScalingPatch` (`Patches/VanillaBossScalingPatch.cs`)

**Target:** `Character.Start` postfix  
**What it does:** On any character with `m_boss == true` whose prefab name matches a
known Forsaken boss, checks `LordDefeatStore.HighestDefeatedTier()`. If the effective
tier exceeds the boss's native tier:
- Sets `Humanoid.SetMaxHealth` / `SetHealth` to `TierTable.HpFor(effectiveTier)`
- Registers a magnitude-ratio damage multiplier in `LordDamageRegistry` (keeps the boss's
  own damage/elemental types; only the values increase):
  ```
  dmgMult = LordAttackProfile.TierMagnitude(effectiveTier)
          / LordAttackProfile.TierMagnitude(nativeTier)
  ```

**Native tier table:**
| Prefab | Tier |
|--------|------|
| `Eikthyr` | 1 |
| `gd_king` | 2 |
| `Bonemass` | 3 |
| `Dragon` | 4 |
| `GoblinKing` | 5 |
| `SeekerQueen` | 6 |
| `FallenValkyrie` | 7 |

**No-op when clean:** If no Lords have been killed, `HighestDefeatedTier()` returns 0,
`effectiveTier == nativeTier`, and the patch returns early — vanilla bosses are
completely unmodified until the first Lord is killed.

### `GammeltrollShellPatch` (`Patches/GammeltrollShellPatch.cs`)

**Target:** `Character.Damage` prefix
**What it does:** While `GammeltrollLordBrain.IsPetrified` (a replicated ZDO bool, so it is
correct on whichever peer processes the hit), every damage component except `m_pickaxe` is
multiplied by `ShellDamageFactor` (0.10) and `m_pushForce` / `m_staggerMultiplier` are zeroed.
Pickaxe is left alone on purpose — vanilla `TrollFrost` is Weak to it, so picks still land at
×1.5 after `ApplyResistance`. Same mitigate-don't-cancel shape as `LoxLordShieldPatch`.
**Gotcha:** `HitData.DamageTypes.GetTotalDamage()` *does* include chop and pickaxe, which is
why leaving `m_pickaxe` untouched is enough for the "break it with a pick" mechanic.

### `NeckLordBlockPatch` (`Patches/NeckLordBlockPatch.cs`)

**Target:** `Character.Damage` prefix  
**What it does:** While the Neck Lord's `NeckLordBrain.IsBlocking` is `true`, cancels any
blockable hit (`hit.m_blockable == true`) directed at the Neck Lord (returns `false` to
skip `Character.Damage`). On cancel, spawns `fx_GoblinShieldHit` at the hit point.  
**Gated by:** `brain.IsBlocking` — active only below 50% HP when the reactive block window
is open (player attacking within 6 m). Window lasts 2.5 s; 12 s inter-cooldown after it closes.

### `LoxLordShieldPatch` (`Patches/LoxLordShieldPatch.cs`)

**Target:** `Character.Damage` prefix  
**What it does:** Mitigates (does not cancel) incoming damage while either of the Lox
Lord's defensive windows is active — reads `LoxLordBrain.IsLastStand` first (Unyielding
Bulwark, 80% reduction), then `IsShielded` (Bone Bulwark, 65% reduction). Unlike
`NeckLordBlockPatch`'s full cancel, this multiplies every damage field (blunt through
spirit) by `1 - reduction`, blockable or not, then lets the reduced hit through.  
**Gated by:** `LoxLordBrain.IsShielded` (reactive, ~18 s cooldown, pops for 2.5 s when a
player is within 5 m) or `IsLastStand` (one-time at ≤40% HP, 5 s root).

### `LordStaggerPatch` (`Patches/LordStaggerPatch.cs`)

**Target:** `Character.AddStagger` prefix  
**What it does:** Cancels stagger on any Lord (returns false). Lords are immune to stagger
by design — their boss bar and large HP pool already make them a sustained fight.

### `PowerCombatPatch` — `Character_Damage_TidesGraceMelee` (`Patches/PowerCombatPatch.cs`)

**Target:** `Character.Damage` prefix  
**What it does:** Tide's Grace (Neck Lord). When the attacker is the local player swinging a
melee skill (Swords/Knives/Clubs/Polearms/Spears/Axes/Unarmed) while carrying `GP_TidesGrace`
**and** the `Wet` status (`SEMan.s_statusEffectWet`), scales the hit's blunt/slash/pierce ×1.5 (+50%).

### `NeckWetImmunityPatch` (`Patches/NeckWetImmunityPatch.cs`)

**Target:** `SE_Stats.ModifyDamageMods` and `SE_Stats.ModifyStaminaRegen` prefixes (nested patch classes)  
**What it does:** Tide's Grace. Skips the `Wet` effect's damage-modifier and stamina-regen
contributions for the local player while `GP_TidesGrace` is active. Gated on `__instance is SE_Wet`
+ `se.m_character == Player.m_localPlayer`. The player still counts as `Wet` (so the +50% melee
bonus fires) but suffers none of Wet's debuffs.

### `PhantomWolfInvulnPatch` (`Patches/PhantomWolfInvulnPatch.cs`)

**Target:** `Character.Damage` prefix (returns `bool`)  
**What it does:** Howl of the Pack synergy. If the defender carries a `PhantomWolf` component
marked `Invulnerable`, swallows the hit entirely (returns `false`, plays a spark FX) so the
synergy phantom wolves ignore all incoming damage.

---

## Tamed wolf patches

### `TamedWolfPatch` — `Character_Damage_PackWhisperer` (`Patches/TamedWolfPatch.cs`)

**Target:** `Character.Damage` prefix  
**What it does:**
- If player has Pack Whisperer (`SE_FenringLordSpirit`) and the defender is a tamed wolf
  within 30 m: scales all hit damage by `WhispererDmgTakenMult = 0.50` (−50%)
- If player also has Howl of the Pack (`GP_HowlOfThePack`): scales by `SynergyDmgTakenMult = 0.15` (−85%)
- If player has Howl only and the **attacker** is a tamed wolf within 30 m: scales by `HowlDmgDealtMult = 2.00` (+100%)

**Constants:**
```csharp
WhispererDmgTakenMult = 0.50f  // blessing alone
SynergyDmgTakenMult   = 0.15f  // blessing + Howl active together
HowlDmgDealtMult      = 2.00f  // Howl only — outgoing boost
```

### `PackBreedingPatch` (`Patches/PackBreedingPatch.cs`)

Contains two patch classes that both key off Pack Whisperer (`SE_FenringLordSpirit`):

**`Procreation_Procreate_PackBreed`**
- **Target:** `Procreation.Procreate` (parameterless) via `[HarmonyTargetMethod]`
- **What it does:** While the player has Pack Whisperer active, re-invokes the procreate method
  once immediately after the original — effectively 2× breeding rate.
- **Gotcha:** `UpdateProcreation(float dt)` does not exist in the installed Valheim build.
  Using `[HarmonyTargetMethod]` to select the correct parameterless overload is required.
- **Re-entry guard:** Thread-static bool prevents the second call from triggering a third.

**`Tameable_DecreaseRemainingTime_PackWhisperer`**
- **Target:** `Tameable.DecreaseRemainingTime(float time)` (private) via `[HarmonyTargetMethod]` + `AccessTools.Method`
- **What it does:** While the local player has Pack Whisperer active within 30 m and the
  creature is not yet tamed, re-invokes `DecreaseRemainingTime` with the same `time` value
  immediately after the original — effectively doubling taming speed.
- **Re-entry guard:** Thread-static bool, same pattern as the procreate patch above.
- **Verification:** use `biomelords_tame_time [radius]` (see [development.md](development.md))
  to confirm remaining tame time drops twice as fast with the blessing active.

### `FenringVampPatch` — `Character_Damage_FenringVamp` (`Patches/FenringVampPatch.cs`)

**Target:** `Character.Damage` postfix  
**What it does:** When the attacker is a Fenring Lord with an active Vampiric Strike buff
(`FenringLordBrain.IsVampActive`), heals it for `hit.GetTotalDamage() * VampHealFraction`
(80%). Runs as a postfix so `hit.GetTotalDamage()` reflects damage after armor reduction;
fully-blocked hits (0 total damage) heal nothing.  
**Gotcha:** `VampHealFraction` is a public const on `FenringLordBrain` — keep the two files
in sync if the absorb rate changes.

---

## Blessing effect patches

### `BlessingTooltipPatch` — `StatusEffect_GetTooltipString_BlessingValues` + `SE_Stats_GetTooltipString_BlessingValues` (`Patches/BlessingTooltipPatch.cs`)

**Targets:** `StatusEffect.GetTooltipString` postfix **and** `SE_Stats.GetTooltipString` postfix  
**What it does:** Keeps blessing / Forsaken Power descriptions in sync with the config. The
English tooltip strings in `ItemFactory` hold placeholders (`{weight_cap}`, `{extra_rows_text}`,
`{hearth_pct}`, `{refiner_pct}`, `{bait_save_pct}`, `{bonus_fish_pct}`, `{rally_radius}`,
`{rally_rested}`) instead of numbers. For SEs whose `m_tooltip` token belongs to us
(`StatusEffectFactory.ByName` ∪ `GuardianPowerFactory.ByName`), the postfix runs
`Localization.instance.Localize()` on the token itself and `BlessingTooltipValues.Fill()`
substitutes the live `LordConfig` values. Every vanilla display path — compendium
`TextsDialog.AddActiveEffects`, HUD hover, `ItemStand` guardian-power hover — calls
`GetTooltipString()` first and `Localize()` after, and `Localize()` on already-localised text
is a no-op, so the filled string survives.  
**Why both targets:** `GetTooltipString` is virtual and `SE_Stats` (every SE we register)
overrides it; Harmony patches a concrete method, so patching only the base would miss
every one of ours.  
**Why at display time:** SEMan clones the SE per player (`Object.Instantiate`), so rewriting
`m_tooltip` on the registered object on `SettingChanged` would not reach live instances, and
server-synced values would lag. Reading the config on every call costs a few string
replaces and needs no bookkeeping.  
**Adding a placeholder:** add the token to `Fill()` and use it in the string. Unknown
`{tokens}` are left as-is, so a typo shows up literally in-game rather than crashing.

### `FisherBoonPatch` (`Patches/FisherBoonPatch.cs`)

**Targets:** `FishingFloat.Setup` postfix + `ItemDrop.Pickup` prefix  
**What it does:**
- `Setup` postfix: 50% chance to not consume bait if player has `SE_NeckLordSpirit`
- `Pickup` prefix: 25% chance to yield a bonus fish if player has `SE_NeckLordSpirit`

### `HearthMasterPatch` (`Patches/HearthMasterPatch.cs`)

**Target:** `Player.EatFood` postfix  
**What it does:** Finds the just-eaten food entry by `m_shared` reference,
multiplies `f.m_time` (duration) by `LordConfig.HearthMasterMultiplier` (default 2.0,
i.e. +100% longer).  
Only fires if the player has `SE_LoxLordSpirit` active.

### `RefinersTouchPatch` (`Patches/RefinersTouchPatch.cs`)

**Target:** `Smelter.Spawn(string ore, int stack)` postfix  
**What it does:** `RefinersTouchChance` (default 50%) chance to spawn an additional copy
of the **refined output** when a Smelter / Blast Furnace / Spinning Wheel / Eitr Refinery
completes a product within 30 m of a player who has `SE_SeekerLordSpirit`. Mirrors vanilla
`Smelter.Spawn`: looks up the matching `ItemConversion` in `__instance.m_conversion`,
instantiates `m_to` at `m_outputPoint`, sets the stack, and calls `ItemDrop.OnCreateNew`.  
**Gotcha 1:** Parameter is named `ore`, not `name`. An earlier version used `name` and
also had a non-existent `spawnQueueCount` parameter — both caused IL compile errors.  
**Gotcha 2:** `ore` is the **input** item name (the conversion's `m_from`, e.g. `CopperOre`),
NOT the produced item. An earlier version spawned `PrefabManager.GetPrefab(ore)` directly —
which dropped raw input ore instead of the refined output, skipped `ItemDrop.OnCreateNew`
(leaving an uninitialised ghost), and so appeared to do nothing. Always resolve `m_to` from
the conversion table.

## Chooser's Reprieve (Fallen Valkyrie Lord blessing)

The blessing (`SE_FallerValkyrieLordSpirit`) carries **no** `SE_Stats` modifiers — both of
its effects are the patches below, gated on the SE being active on the local player. It
replaced Featherweight (carry cap + extra inventory rows) in 0.6.16; see
[systems.md § Chooser's Reprieve](systems.md#choosers-reprieve-fallen-valkyrie-lord-blessing)
for the design and why every Featherweight inventory patch was removed.

### `Character_ApplyDamage_ChoosersReprieve` (`Patches/ChoosersReprievePatch.cs`)

**Target:** `Character.ApplyDamage(HitData, bool, bool, DamageModifier)` prefix,
`Priority.Last`, local player only  
**What it does:** Delegates to `ChoosersReprieveService.BeforeDamage`. While the reprieve's
barrier (`SE_ReprieveShield`) is up, a hit that still carries damage — a burning, poison or
smoke tick, which calls `ApplyDamage` directly and so never reaches `SEMan.OnDamaged` — is handed
to the barrier. On a lethal hit with the reprieve ready it calls
`hit.ApplyModifier((health − 1) / incoming)` and lets vanilla apply the smaller hit, leaving the
player at 1 HP, then raises the barrier and starts the cooldown. Anything else passes through
untouched.  
**Why `ApplyDamage`:** it is where every player HP loss ends up, after armour and resistances —
`Character.RPC_Damage`, `SE_Burning`, `SE_Poison`, `SE_Smoke` and falls all call it — and it runs
on the character's owner, which for a player is that player's own client.  
**Gotcha — the last modifier:** vanilla still multiplies a player's hit by
`Game.m_localDamgeTakenRate` (the world's damage-taken setting) *inside* `ApplyDamage`, so the
lethal check uses `hit.GetTotalDamage() × m_localDamgeTakenRate`, not the raw total.  
**Why `Priority.Last`:** another mod's prefix that changes the hit then runs first, so the
lethal check sees the final number. Try/catch-wrapped: a failure lets vanilla run.

### `Minimap_UpdateExplore_ValkyrieSight` (`Patches/ValkyrieSightPatch.cs`)

**Target:** `Minimap.UpdateExplore(float dt, Player player)` (private) prefix + finalizer  
**What it does:** While the local player is blessed, multiplies `m_exploreRadius` (vanilla
100 m) by `ValkyrieSightRadiusMultiplier` (default 2) for the one `Explore` call vanilla makes
every `m_exploreInterval` (2 s); the finalizer restores the saved value through `__state`.  
**Why temporary:** writing the field permanently would fight any map mod that sets its own
radius; scaling it for the call and putting it back means such a mod keeps its value and is
multiplied too.

### `Humanoid_DropInvalidItems_LegacyFeatherweightRows` (`Patches/LegacyFeatherweightRowsPatch.cs`)

**Target:** `Humanoid.DropInvalidItems` prefix, `Priority.First`, local player only  
**What it does:** One-time migration from Featherweight. On the first spawn after 0.6.16, a
character saved while blessed by the Fallen Valkyrie can have items below the grid; vanilla's
`Player.SetInventorySize(invrows)` → `DropInvalidItems` (inside `Player.OnSpawned`) would throw
them on the ground. `LegacyFeatherweightRows.RescueBeforeDrop` moves them into `CargoCrate`s
at the player's feet first. Several default crates rather than one enlarged crate: a
`Container` rebuilds its inventory from the **prefab** size on world reload, so an over-sized
crate would lose the surplus. The crate prefab is `ZNetScene.GetPrefab("CargoCrate")`, falling
back to the Cart's `Container.m_destroyedLootPrefab`; ground-drop only if neither exists.  
**Scope:** runs once per character (the `OnSpawned` postfix sets
`m_customData["BiomeLords.FeatherweightRowsRetired"]`), only when the saved blessing is the
Fallen Valkyrie's, only on items vanilla is about to drop anyway, never with ExtraSlots /
AzuExtendedPlayerInventory installed, and never on ComfyQuickSlots' row (`y == 4`).
Try/catch-wrapped so it can never block the vanilla call.

### `Player_OnSpawned_BlessingPersistence` (`Patches/BlessingPersistencePatch.cs`)

**Target:** `Player.OnSpawned` prefix **and** postfix (local player)  
**What it does:** The **prefix** re-applies the persisted active blessing — stored in
`Player.m_customData["biomelords.blessing"]` by `BlessingSystem` — from the SE registry (no
pedestal charge consumed), so **all** blessings survive logout and death. It runs before the
vanilla body so the blessing is already present during the spawn. The **postfix** marks the
retired Featherweight rows as handled and restores the Chooser's Reprieve countdown
(`ChoosersReprieveService.OnSpawned`), since status effects are not saved with the character.

### `InventoryGui_Show_StorageWindowPosition` (`Patches/StorageWindowPositionPatch.cs`)

**Target:** `InventoryGui.Show` postfix  
**What it does:** Delegates to `Util/StorageWindowPosition.Apply`, which places the chest /
storage window (`m_container`) at its configured offset and attaches the `StorageWindowDragger`
component. Try/catch-wrapped; a failure leaves the window at its vanilla spot.

**Placement.** Two config values under section `UI` (deliberately **not** `IsAdminOnly`, so
they stay client-side and aren't overwritten by server sync):

| Key | Default | Meaning |
|---|---|---|
| `StorageUiOffsetColumns` | `0` | Horizontal offset from the vanilla spot, in inventory cell widths (+ = right) |
| `StorageUiOffsetRows` | `0` | Vertical offset from the vanilla spot, in inventory row heights (+ = down) |

Offsets are measured in **cells** (`m_playerGrid.m_elementSpace`), not pixels, so the same
setting looks identical at any UI scale or resolution. `StorageUiOffsetRows` defaulted to `2`
until 0.6.15 to clear Featherweight's rows; existing config files keep their saved value. Both
values are re-read on every `Show` and via `SettingChanged`, so config-manager edits apply live.

**Dragging.** `StorageWindowDragger` (a `MonoBehaviour` on `m_container` implementing
`IBeginDragHandler` / `IDragHandler` / `IEndDragHandler`) lets the player grab the window
anywhere — backdrop, header, weight readout — and drop it anywhere on screen. On release the
final position is converted back to cell offsets and written to config, so it persists.
Pointer→panel math goes through `RectTransformUtility.ScreenPointToLocalPointInRectangle` on the
parent rect, which is correct under any canvas scale.

**Clamping (rewritten in 0.6.12).** `ClampToScreen` keeps at least `ScreenMargin` (48 **screen
pixels**) of the window reachable on each axis, so a stray drag or a wild config value can't
park it where it can't be grabbed back. Three rules, each of which the original got wrong:

1. **Measure in screen pixels, not the parent's rect.** The old `Clamp` compared the window's
   world corners against `parent.rect`. That only bounds it to the *screen* if the parent is
   the full-screen canvas — and `m_container`'s parent isn't. Everything past the parent's edge
   read as "off screen". `TryGetScreenRect` now runs each corner through
   `RectTransformUtility.WorldToScreenPoint` with the canvas camera (null for Screen Space
   Overlay) and tests against `Screen.width` / `Screen.height`. Correct under every render
   mode and canvas scale, with no assumption about the hierarchy left to be wrong.
2. **Never clamp mid-drag.** The old code clamped on *every* `OnDrag` event. Combined with (1)
   the window was pushed back toward the parent's bounds faster than it could be dragged away,
   which is what "it only moves in the top half of the screen" actually was. `SetDragged` now
   just sets the position; the clamp runs in `Apply` (config), `HookConfig.OnChanged` (live
   edit) and once in `CommitDragged` — drag **end** — before the position is read back into
   config, so what's saved is what the player is looking at.
3. **Refuse to clamp on bad numbers.** `TryGetScreenRect` bails on NaN/Infinity or a
   degenerate (< 1 px) rect rather than shoving the window somewhere on a measurement it
   doesn't understand; the margin is also capped at the window's own size so a small window
   can settle. The correction is converted back to `anchoredPosition` units by
   `TryScreenDeltaToLocal` — two `ScreenPointToLocalPointInRectangle` calls on the parent —
   so there's no `scaleFactor` arithmetic to get wrong.

This is the same design as `ContainerPanelPositioner` in Lost Scrolls II, which hit the
identical bug and was fixed the same way first.

**Lost Scrolls II interaction.** Lost Scrolls' companion inventory uses this exact vanilla
panel, and its `ContainerPanelPositioner.Enabled` returns **false whenever a plugin whose GUID
or name contains "biomelord" is loaded** — it hands the panel to us to avoid two positioners
fighting. So with both mods installed, BiomeLords is the *only* thing placing the chest
window **and** the companion inventory: a bug here shows up as a companion-inventory bug in
Lost Scrolls, and nothing Lost Scrolls does about that panel has any effect.

**Gotcha — slot drags.** Unity routes drag events to the nearest **ancestor** that handles them,
so a drag starting on an item slot would bubble up and move the window. `StartedOnSlots` checks
`pointerPressRaycast.gameObject.transform.IsChildOf(gui.ContainerGrid.transform)` and bails, so
slots keep their normal item behaviour.

**No mod detection.** Nothing here inspects the plugin list. Vanilla never writes
`m_container.anchoredPosition` (`UpdateContainer` only toggles active state), and mods that
reposition the container do so on the container *grid root*, a **child** of `m_container` — so
moving `m_container` carries the whole window (backdrop + header + grid) and preserves any other
mod's grid-relative offset. One placement is correct with or without such a mod.

### Ceremony / power VFX — no green

The two green/teal vanilla prefabs `fx_summon_start` (green summon burst) and `vfx_prespawn`
(teal-green spawn swirl) are excluded from every Lord ceremony, blessing and Forsaken Power:
- **Forsaken Power use** — `GuardianPowerFactory` GP_* `m_startEffects` (gold/flash/roar only),
  plus the per-power activation bursts in `HowlAura`, `PowerEffectsService` (phantom wolf) and
  `ValkyrieRallyService`.
- **Forsaken Power claim (on Lord kill)** — `PowerClaimSystem.PlayAwardFx`.
- **Trophy placement** — `ItemStand_SetVisualItem_MountHook` → `PlayMountCeremony` (non-green
  golden ceremony: `vfx_lootspawn` pops + `vfx_HitSparks` ring), once per fresh mount.
- **Blessing grant + persistence re-apply** — the 7 blessing SE `m_startEffects` in
  `StatusEffectFactory` no longer include `fx_summon_start`.

> Still green elsewhere by design: the **Lord summon/spawn** burst (`LordFx`) and a couple of
> biome-themed effects (`vfx_swamp_mist` on the Draugr blessing, `fx_gdking_rootspawn` on both
> the Greydwarf blessing's tree-rest heal pulse and the Rootward Forsaken Power's activation
> burst). Say the word if those should go too.

---

## World events

### `EventRegisterPatch` (`Patches/EventRegisterPatch.cs`)

**Target:** `RandEventSystem.Awake` postfix  
**What it does:** Injects all 7 Lord world events into the game's random event list.
Each event specifies biome, weather variant, and music.

### `HornUsePatch` (`Patches/HornUsePatch.cs`)

**Target:** `ItemDrop.ItemData.GetTooltip` postfix + `Player.UseItem`  
**What it does:** On Horn use, verifies kill count ≥ requirement, verifies correct biome,
then calls `SummonService.Summon(lord)` to start the event and spawn the Lord.

### `HornTooltipPatch` — `ItemData_GetTooltip_Patch` (`Patches/HornTooltipPatch.cs`)

**Target:** `ItemDrop.ItemData.GetTooltip(ItemData, int, bool, float, int, bool)` postfix —
the static six-argument overload, matched by explicit type array. Valheim 1.0 appended the
trailing `bool appending`; without it in the array the patch is skipped.  
**What it does:** For the Lord's Horn only, a belt-and-braces `"Utility"` → `"Consumable"`
find/replace on the rendered tooltip in case Valheim labels the item by something other than
`m_itemType`, and — with `DebugLogging` on — logs the raw tooltip text once per session so you
can see where a stray label is coming from. (The kill-count / requirement lines are built in
`ItemFactory`, not here.)

---

## Pedestal patches

### `PedestalInteractPatch` (`Patches/PedestalInteractPatch.cs`)

Six patch classes on `ItemStand`, all gated on `GetComponent<LordsPedestalTag>()` so ordinary
item stands are untouched:

| Class | Target | Role |
|---|---|---|
| `ItemStand_Interact_Patch` | `Interact` prefix | Tap **E** → `BlessingSystem.TryGrant`; hold **E** with a trophy mounted → blocked with `$biomelords_pedestal_locked`; Shift+E / empty stand → vanilla |
| `ItemStand_CanAttach_LordsOnly` | `CanAttach` postfix | Only Lord trophies (`BlessingSystem.TryResolve`) may be mounted |
| `ItemStand_DropItem_LockTrophy` | `DropItem` prefix | Defence in depth — no path may drop a mounted trophy back to the world; our `ConsumeTrophy` goes through `DestroyAttachment` instead |
| `ItemStand_UseItem_ResetCharges` | `UseItem` postfix | Safety-net `ResetCharges` on a successful mount; owns `PlayMountCeremony` (golden pops + sparks ring — deliberately no green VFX) |
| `ItemStand_SetVisualItem_MountHook` | `SetVisualItem(int, int, int, int)` postfix | The canonical "trophy just got mounted" hook: `ResetCharges` + the ceremony, but only for a *fresh* mount — a ZDO key (`biomelords.ceremony_for`) stores the last-ceremonied trophy name, so the replay on world load matches and stays silent |
| `ItemStand_GetHoverText_Patch` | `GetHoverText` postfix | Hover overlay: charges remaining / cooldown / "spirit spent", plus the locked-until-consumed reminder |

**Valheim 1.0 — item stands store a hash now.** `ItemStand.GetAttachedItem()` returns the
trophy's `GetStableHashCode()` (an `int`) rather than its prefab name, and `SetVisualItem`
became `(int itemHash, int variant, int quality, int orientation)` — the old
`(string itemName, int variant, int quality)` is gone. Every lookup in this file is keyed on
the prefab name (that's what `BlessingSystem.ByTrophy` maps), so all of them go through
`BlessingSystem.ResolveAttachedName`, which resolves the hash via
`ObjectDB.instance.GetItemPrefab(int)` → `.name` and returns null for `0` / no ObjectDB / no
prefab. The `SetVisualItem` postfix takes `int itemHash` and resolves it the same way before
comparing against the ceremony key — so the key keeps storing the **name**, and pedestals
mounted before 1.0 carry over without re-firing their ceremony.

### `PedestalProtectPatch` (`Patches/PedestalProtectPatch.cs`)

**Target:** `WearNTear.Damage` prefix  
**What it does:** Makes the Lord's Pedestal indestructible (blocks all damage).

### `PedestalRegisterPatch` (`Patches/PedestalRegisterPatch.cs`)

**Target:** `ZNetScene.Awake` postfix  
**What it does:** Ensures the Pedestal prefab is registered in `ZNetScene` for network sync.

---

## Misc patches

### `ObjectDBSEInjectPatch` — `ObjectDB_Awake_BiomeLordsInject` (`Patches/ObjectDBSEInjectPatch.cs`)

**Target:** `ObjectDB.Awake` postfix  
**What it does:** Calls `InjectAll()` — adds all registered BiomeLords SEs into
`ObjectDB.instance.m_StatusEffects`. Also called explicitly after factory registration
in `OnVanillaPrefabsAvailable` because `ObjectDB.Awake` fires first.

### `ValkyrieRallyRpcPatch` — `Game_Start_ValkyrieRallyRpc` (`Patches/ValkyrieRallyRpcPatch.cs`)

**Target:** `Game.Start` postfix  
**What it does:** Registers the `BiomeLords_ValkyrieRally` routed RPC on the current
`ZRoutedRpc.instance` so Valkyrie's Rally (`GP_ValkyrieAscension`) can broadcast its group
restore burst. `ZRoutedRpc.instance` is recreated per world-join, so this re-registers each
time; `ValkyrieRallyService.RegisterRpc()` no-ops if already registered on the current
instance.

### `PlagueBearerPatch` (`Patches/PlagueBearerPatch.cs`)

**Target:** `Character.Damage` prefix  
**What it does:** Passive poison resistance from the Draugr Lord blessing — reduces
incoming poison damage while `SE_DraugrLordSpirit` is active.

### `OakHealingTickPatch` — `Player_Update_BiomeLordsTicks` (`Patches/OakHealingTickPatch.cs`)

**Target:** `Player.Update` postfix  
**What it does:** Drives all per-frame BiomeLords tick logic for the local player by
calling `ForestEmbraceService.Tick()` (Greydwarf blessing tree-rest healing/comfort) and
`PowerEffectsService.Tick()` (marker-based Forsaken Power effects, including Tide's
Grace, Howl of the Pack, Hive Sight, Valkyrie's Rally, and Rootward).

### `IronVeinPatch` (`Patches/IronVeinPatch.cs`)

**Target:** `MineRock5.RPC_Hit`  
**What it does:** Related to Draugr blessing — preserves swamp resource logic.

### `ForestEmbraceComfortPatch` (`Patches/ForestEmbraceComfortPatch.cs`)

**Target:** `SE_Rested.CalculateComfortLevel`  
**What it does:** Adds bonus comfort when the Greydwarf Shaman Lord's blessing
(`SE_GreydwarfLordSpirit`, "Forest's Embrace") is active and the player has been sitting
near a mature tree for ≥30 s. Also backs `ForestEmbraceService.IsNearQualifyingTree` so
standing near a tree counts as shelter immediately, independent of the sit-timer gate.
Note: this patch predates the 0.6.3 rework and originally watched the Forsaken Power of
the same name — the tree-rest effect now lives on the blessing instead (see
`ForestEmbraceService`).

### `PlantHoverPatch` (`Patches/PlantHoverPatch.cs`) + `QuickSproutGrowthPatch`

**What they do:** Debug/admin helpers — show crop grow time in hover text
(gated by `LordConfig.ShowCropGrowTimes`).
