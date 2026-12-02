# BiomeLords — Runtime Systems

See also: [architecture.md](architecture.md), [patches.md](patches.md)

---

## Scaling overview

All stat scaling — for both Biome Lords and vanilla Forsaken bosses — is driven by a
single value: **`effectiveTier`**.

```
effectiveTier = max(entity.nativeTier, LordDefeatStore.HighestDefeatedTier())
```

When no Lords have been killed, `HighestDefeatedTier()` returns 0 and every entity
uses its own native tier (vanilla behaviour). Each Lord kill raises the floor, so
all lower-tier entities scale up to match the highest Lord that has been defeated.

---

## Damage pipeline — Biome Lords (profile convergence)

Lords no longer multiply their cloned creature's native attack. Each Lord has a
**base attack profile** (`LordAttackProfile`) matched to its OWN cloned vanilla
creature's signature attack (no vanilla-boss matching) — a *single blended profile*
every swing deals. Neck Lord and Greydwarf Lord run their vanilla creature's
attack at +20%; Draugr Lord through Fallen Valkyrie Lord run it unmodified. Progression still
makes a Lord **converge** toward higher tiers, exactly parallel to HP:

```
profile = LordAttackProfile.Resolve(lordId, nativeTier, effectiveTier)
dmgMult = LordConfig.DamageMultiplier(lordId) × LordIntrinsic.DamageMultiplier(id)   // 1.0 by default
FinalDmg = profile × dmgMult
```

- At the native tier the Lord deals its **own** profile (its own vanilla creature's
  signature attack).
- Once `effectiveTier > nativeTier` it converges: it **keeps its own physical type**
  but sets that value to the higher tier's target magnitude (`ByTier`), and **adds**
  any tier elemental on top of its own (shared elements stack — in practice this table
  no longer carries elemental, so it's a pure magnitude bump).
  - e.g. Neck Lord (6 slash) at effectiveTier 3 (58 magnitude) → **58 slash**.

The resolved profile is baked per-instance into `LordProfileRegistry` at spawn
(`SummonService.ApplyScaling`) and on Awake (`LordAutoRegisterPatch`); `dmgMult` goes
into `LordDamageRegistry`. `LordDamageBoostPatch` **overwrites** the hit's combat
damage with `profile × dmgMult` (chop/pickaxe left as the native weapon's values).

Note: most "ability" damage hits (Bellow, Spit, Dive Bomb, Wind Gust, Soul Harvest,
etc.) also call `hit.SetAttacker(lordCharacter)`, so they too get overwritten by this
same blended profile rather than dealing their own distinct number — they vary in
shape/AoE/range/CC, not raw magnitude. A few abilities deliberately omit the attacker
to bypass this and deal their own independent number (Draugr Lord's Plague Cloud and
Wound bleed, both 5/s — no vanilla analog, left unchanged).

## Damage pipeline — vanilla Forsaken bosses (magnitude scaling)

Vanilla bosses keep their own full attack kit and damage/elemental types — only the
values increase, scaled to the same per-tier magnitude the Lords converge to:

```
dmgMult = LordAttackProfile.TierMagnitude(effectiveTier)
        / LordAttackProfile.TierMagnitude(nativeTier)
```

`VanillaBossScalingPatch` stores this in `LordDamageRegistry`; `LordDamageBoostPatch`
applies it via its legacy multiply path (no profile → uniform multiply, preserving
type ratios). When `effectiveTier == nativeTier` the multiplier is 1.0 and vanilla
damage is untouched.

> `TierMagnitude(tier)` = total combat damage of that tier's target profile:
> `6, 17, 58, 85, 100, 100, 160` for tiers 1–7 (monotonically non-decreasing — tiers 5
> and 6 are flat since each averages two Lords sharing that tier). This table now
> drives vanilla-boss damage scaling too, not just Lord convergence — a side effect
> worth knowing about: the relative scale-up a player sees from killing a higher-tier
> Lord changed along with the Lord rebase, since both pulls from the same `ByTier` table.

---

## TierTable (`Util/TierTable.cs`)

Static **HP-only** lookup indexed by tier (1–7). (Damage scaling no longer lives here —
Lords converge via `LordAttackProfile`, vanilla bosses scale via `TierMagnitude`.)

```
Tier 1 → HP   500   (Meadows / Eikthyr)
Tier 2 → HP  2500   (Black Forest / Elder)
Tier 3 → HP  5000   (Swamp / Bonemass)
Tier 4 → HP  7500   (Mountain / Moder)
Tier 5 → HP 10000   (Plains + Ocean / Yagluth)
Tier 6 → HP 12500   (Mistlands + Deep North / Queen)
Tier 7 → HP 25000   (Ashlands / Fallen Valkyrie)
```

Used as the HP target for scaled **vanilla bosses** (`HpFor(effectiveTier)`) and as the
**ratio basis** for Lord HP (see LordBaseStats). Lords also set their prefab `m_health` in
`CreatureFactory` to the matching base value; `SummonService.ApplyScaling` overrides it at
summon time with the scaled HP.

---

## LordBaseStats (`Util/LordBaseStats.cs`)

Per-Lord **base HP** at the Lord's native tier — its identity value, matched to the
biome boss. Lord HP at spawn:

```
targetHp = LordBaseStats.HpFor(lordId, tier)          // LordStats.BaseHealth if set, else the table below
         × (TierTable.HpFor(effectiveTier) / TierTable.HpFor(nativeTier))   // progression ratio
         × LordConfig.HealthMultiplier(lordId)
```

All 7 Lords are boss-backed, so each default base equals `HpFor(nativeTier)` and this converges to
`HpFor(effectiveTier)`. `LordConfig.BaseHealth(lordId)` (section `LordStats.BaseHealth`, admin-only,
server-synced) overrides the default outright — the table below is the config default:

| Lord | Base HP | Note |
|---|---|---|
| neck_lord | 500 | Eikthyr |
| greydwarf_lord | 2500 | The Elder |
| draugr_lord | 5000 | Bonemass |
| fenring_lord | 7500 | Moder |
| lox_lord | 10000 | Yagluth |
| seeker_lord | 12500 | The Queen |
| faller_valkyrie_lord | 25000 | Fallen Valkyrie |
| gammeltroll_lord | 47000 | Kall Fimbulbringer — `FrozenKing` 10000 + `_p2` 7000 + `_p3` 30000 |

---

## LordAttackProfile (`Util/LordAttackProfile.cs`)

Holds each Lord's base attack profile, the per-tier convergence-target magnitudes, and
the convergence resolver. No vanilla-boss values anywhere in this table — every profile
is matched to the Lord's own cloned vanilla creature's signature attack (0★ damage).

**Base profiles (own, at native tier):**

| Lord | Vanilla creature | Signature attack (0★) | Profile |
|---|---|---|---|
| neck_lord | Neck | Bite, 5 slash | **6 slash** (×1.2) |
| greydwarf_lord | Greydwarf_Shaman | Scratch, 14 slash | **17 slash** (×1.2) |
| draugr_lord | Draugr_Elite | Sword swing, 58 slash | **58 slash** (×1.0) |
| fenring_lord | Fenring | Claw scratch, 85 slash | **85 slash** (×1.0) |
| lox_lord | Lox | Bite, 130 slash | **130 slash** (×1.0) |
| seeker_lord | Seeker | Claw thrust, 120 pierce | **120 pierce** (×1.0) |
| faller_valkyrie_lord | FallenValkyrie | Claw strike, 160 pierce | **160 pierce** (×1.0) |

Neck Lord and Greydwarf Lord run their vanilla creature's attack at +20%; Draugr Lord
through Fallen Valkyrie Lord run it unmodified — a deliberate per-Lord split, not a flat rule.

**Per-tier convergence targets** (`ByTier`) — each tier's own Lord profile total (one Lord
per tier):

| Tier | Magnitude | Basis |
|---|---|---|
| 1 | 6 | Neck Lord |
| 2 | 17 | Greydwarf Lord |
| 3 | 58 | Draugr Lord |
| 4 | 85 | Fenring Lord |
| 5 | 130 | Lox Lord |
| 6 | 120 | Seeker Lord |
| 7 | 160 | Fallen Valkyrie Lord |

- `Resolve(lordId, nativeTier, effectiveTier)` — the convergence blend (see Lord damage pipeline).
- `TryGetByTier(tier, out profile)` / `TierMagnitude(tier)` — used by vanilla boss scaling.

---

## LordProfileRegistry (`Util/LordProfileRegistry.cs`)

`Dictionary<int, DamageProfile>` keyed by `Character.GetInstanceID()`, parallel to
`LordDamageRegistry`. Holds the convergence-resolved profile per Lord instance, baked at
spawn (`SummonService`) and on Awake (`LordAutoRegisterPatch`), read by `LordDamageBoostPatch`.

---

## LordIntrinsic (`Util/LordIntrinsic.cs`)

Per-Lord baked damage multiplier, applied on top of the resolved profile. **All values
are now 1.0** — Lord damage comes from the matched profile, so no per-Lord intrinsic
amplification is needed. Retained as a live-tuning surface for ad-hoc balance experiments.

Runtime tuning: `biomelords_intrinsic <id> <value>` — writes directly into the dictionary
and refreshes alive instances via `DebugCommands.RefreshLordInstances` (re-resolves the
profile + mult). Changes are session-only; next launch resets to the baked defaults (1.0).

---

## LordDefeatStore (`Util/LordDefeatStore.cs`)

Tracks which Biome Lords have been killed and exposes `HighestDefeatedTier()` for
scaling queries. Storage mode is controlled by `LordConfig.GlobalLordDefeats`:

| Mode | `RecordDefeat` writes | `HighestDefeatedTier` reads |
|------|----------------------|-----------------------------|
| `false` (default) | `Player.m_localPlayer.AddUniqueKey(key)` | `player.HaveUniqueKey(key)` |
| `true` | `ZoneSystem.instance.SetGlobalKey(key)` | `ZoneSystem.instance.GetGlobalKey(key)` |

Key format: `"biomelords_defeated_<lordId>"` (e.g. `"biomelords_defeated_neck_lord"`).

**Per-player mode (default):** each player's progression is independent.
Killing the Greydwarf Lord only raises *your* scaling tier — other players on the
same server who haven't killed it yet see their own (lower) tier.

**Global mode:** any Lord kill on the server raises scaling for every player.
Use this for co-op worlds where progression should be shared.

`RecordDefeat` is called from `KillTrackerPatch.OnLordDeath`, immediately after the
Forsaken Power unique key is set on the killing player.

---

## LordDamageRegistry (`Util/LordDamageRegistry.cs`)

`Dictionary<int, float>` keyed by `Character.GetInstanceID()`. Holds the damage
**multiplier** (not the profile — that's in `LordProfileRegistry`).

- Written at spawn — for Lords by `SummonService` / `LordAutoRegisterPatch`
  (`config × intrinsic`, 1.0 by default); for vanilla bosses by `VanillaBossScalingPatch`
  (the magnitude ratio)
- `Has(character)` — true if the character has a registered multiplier (used by
  `LordDamageBoostPatch` to admit vanilla bosses without the `IsLord` guard)
- Read by `LordDamageBoostPatch` on every hit originating from a registered character
  (Lords: `profile × mult`; vanilla bosses: native damage `× mult`)

If `DebugCommands.RefreshLordInstances(lordId)` is called (e.g. after live tuning),
it re-walks `Character.GetAllCharacters()` and rewrites both the multiplier and the
resolved profile for every alive Lord of that id.

---

## RegisteredLords (`Util/RegisteredLords.cs`)

Three dictionaries populated at creature registration time:

```
PrefabNames       : HashSet<string>             — is this a Lord prefab?
EventByPrefab     : Dictionary<string, string>  — prefab name → event id (for event end-on-death)
LordIdByPrefab    : Dictionary<string, string>  — prefab name → BiomeLordDef.Id
```

`IsLord(Character)` and `LordIdFor(Character)` strip `(Clone)` from `gameObject.name` before lookup.

Lookup is **exact-name set membership**, never a prefix or substring test. That is what makes
`NeckLordMinion` safe: its name shares the `Neck` prefix with `NeckLord` and contains `Lord`,
but it is deliberately not registered, so `IsLord` is false and it earns no Forsaken Power on
kill, no event end, no kill-counter reset, no stagger immunity and no Lord damage boost. The
only prefix test anywhere near it is `NeckLordBrain.CountNearbyMinions`, where matching
`StartsWith("Neck")` is exactly the intent.

**Keep Lord identification exact-name.** A `Contains("Lord")` shortcut anywhere in the codebase
would immediately misclassify the minion as a boss.

---

## Summoned minions and network ownership

Several brains summon adds (`NeckLordBrain` → Necks, `DraugrLordBrain` → Draugr,
`GreydwarfLordBrain` → Greydwarf, `FenringLordBrain` → Bats). When a summon needs behaviour
the vanilla creature doesn't have, **where you put that behaviour decides whether it survives.**

| Approach | Lives where | Survives ownership transfer? |
|---|---|---|
| Set AI fields on the spawned instance | Owner's copy only | **No** |
| `SetHuntPlayer(true)` and other ZDO-backed setters | ZDO, replicated | Yes |
| Baked into a registered prefab clone | Every client, rebuilt on construction | Yes |

AI settings are plain `MonoBehaviour` fields: writing them after `Instantiate` affects only
the machine that spawned the creature. Ownership moves routinely as players walk around, and
the new owner runs the AI from *its* copy — built from the untouched vanilla prefab. This is
exactly how 0.6.9's fire-immune summons silently reverted mid-fight in multiplayer, and 0.6.10
fixed it by registering `NeckLordMinion` (see
[lords.md → Neck Lord](lords.md#neck-lord)).

The prefab route also gets `m_enableHuntPlayer` for free: `MonsterAI.Awake` converts it into
`SetHuntPlayer(true)`, which `BaseAI.Awake` then reads back out of the ZDO (`s_huntPlayer`) on
every other client.

What genuinely cannot be baked into a prefab is per-spawn state — `SetAlerted(true)` and
`SetTarget(...)`, which give a summon an alert stance and a target on frame one rather than
after `m_updateTargetTimer` (randomised 0-2 s). Both are non-public (`BaseAI.SetAlerted` is
`protected virtual`, `MonsterAI.SetTarget` is `private`) and go through `AccessTools`, cached
in static fields and null-checked, so a Valheim rename costs only the instant-on.

**Rule of thumb: durable traits go on a prefab clone; only per-spawn state belongs in the
brain.** And never edit a shared vanilla prefab to achieve it — clearing fire fear on `Neck`
itself would have disarmed every Neck in the world.

---

## KillStore (`Util/KillStore.cs`)

Per-character kill counters stored in `Player.m_customData` (saved with the character
profile, so they follow the character across worlds). One key per kill-target prefab:
`BiomeLords.kills.<prefabName>`; a Lord's progress is the sum over its `KillTargets`.

- Incremented by `KillTrackerPatch` when a kill target dies — only for the local player
  who landed the killing blow
- Read by `SummonService` to gate Horn usage
- Reset to 0 for that Lord's targets when the local player lands the killing blow on the Lord
- Gated by `LordConfig.EnableKillTracking` (admin-configurable master switch)

---

## PowerEffectsService (`Phase1D/PowerEffectsService.cs`)

Static service ticked every frame from `Player.Update` (via patch).
Handles all marker-based Forsaken Powers — those with no innate stats that need
custom per-frame logic.

### Tide's Grace (Neck Lord)

`TickTidesGrace` — while `GP_TidesGrace` is active and `Player.IsSwimming()`, restores
~25 stamina/s (`SwimStaminaPerSecond`) and pulses an ambient ripple FX. The +50% wet melee
bonus and Wet-debuff immunity live in patches (`Character_Damage_TidesGraceMelee`,
`NeckWetImmunityPatch`), not here.

### Howl of the Pack (Fenring Lord)

Transition detection: compares SE instance reference each tick.
On new activation (old ref ≠ new ref):
1. Snapshots `HaveStatusEffect(packBlessingHash)` for synergy duration
2. `EmpowerNearbyTames` — heals all tamed creatures within 30 m, attaches `HowlAura` MB
3. Computes pack size — 1 wolf normally; in synergy, Blood Magic scales it (≥50 → 2, 100 → 3)
4. `SpawnPhantomPack` → `SpawnPhantomWolf` per wolf — clones the Wolf prefab, tames it, keeps
   `Tameable` (set non-commandable) but strips `Procreation`, marks the ZDO non-persistent,
   sets follow target, applies violet tint, attaches `HowlAura` + `PhantomWolf` MBs. In synergy
   the `PhantomWolf.Invulnerable` flag is set (enforced by `PhantomWolfInvulnPatch`).

---

## FimbulHideService (`Phase1D/FimbulHideService.cs`)

Gammeltroll Lord blessing. Ticked from `Player_Update_BiomeLordsTicks` via
`PowerEffectsService.Tick`. Zeroes `Player.m_deepSnowSlowMax` while `SE_GammeltrollLordSpirit`
is on the local player (restoring the captured original when it lapses) and, in the Deep North,
sheds `0.10` snow buildup every 2 s from every `WearNTear` within
`LordConfig.FimbulHideSnowShedRadius`. See [lords.md § Gammeltroll Lord](lords.md#gammeltroll-lord).

## PetrifyService (`Phase1D/PetrifyService.cs`)

Gammeltroll Lord Forsaken Power. One-shot on the `GP_Petrify` marker transition: applies
`SE_PetrifiedSkin` for `LordConfig.PetrifyDuration`, then fires the frost shatter
(`PetrifyShatterRadius` / `PetrifyShatterDamage`) when the timer or the skin SE lapses. Player
death clears the pending shatter.

## HiveSightService (`Phase1D/HiveSightService.cs`)

Ticked by `PowerEffectsService.Tick()` while `GP_HiveSense` is active.

- Scans `Character.GetAllCharacters()` for non-tamed, non-player characters within 80 m
- Adds/refreshes minimap pins via reflection:
  ```csharp
  _addPinMethod.Invoke(Minimap.instance, new object[]{ pos, PinType.Enemy, name, false, false })
  ```
  Reflection used to avoid compiling against `Splatform.dll` (newer Valheim API that
  adds a `PlatformUserID` overload, causing ambiguous-match compile errors).
- Pin list maintained; dead/out-of-range creatures have their pins removed

---

## ValkyrieRallyService (`Phase1D/ValkyrieRallyService.cs`)

Drives Valkyrie's Rally — `GP_ValkyrieAscension` is now a marker-only SE; this service detects
activation and performs the one-shot group support burst. Ticked by
`PowerEffectsService.Tick()`.

**Activation detection:** same transition pattern as Howl of the Pack — compares the marker SE
instance reference each tick; fires exactly once per F-press, on old ref ≠ new ref.

**Broadcast:** on activation, the caster plays a local cinematic burst (`fx_summon_start`,
`fx_himminafl_aoe`, `vfx_lootspawn`) then calls
`ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, "BiomeLords_ValkyrieRally", pos)`.
The RPC carries only the caster's position — each client decides locally whether its own
player is in range, then restores **itself**. This is what makes the heal land correctly on
remote clients (you cannot push HP/Stamina/Eitr changes onto another client's Player object
directly).

**Receiver (`OnRallyRpc`, runs on every client):** if the local player is within
`LordConfig.ValkyrieRallyRadius` (default 20 m) of the broadcast position, calls `ApplyRally`:
- `Heal(missingHp, true)`, `AddStamina(GetMaxStamina())`, `AddEitr(GetMaxEitr())` — full restore.
- `AddAdrenaline(GetMaxAdrenaline())` — only if `Humanoid.m_trinketItem` is non-null (read via
  `AccessTools.Field` since the field is private — any vanilla trinket counts).
- `GrantMaxStaffShield` — resolves the `StaffShield` item's `m_attackStatusEffect` (an
  `SE_Shield`) once, caches its hash + `m_maxQuality`; removes any existing shield, then
  `SEMan.AddStatusEffect(hash, true, itemLevel, 100f)` (4-arg overload runs `SetLevel`, so the
  absorb scales to max quality + skill 100).
- `GrantRested` — removes any existing `Rested` SE, re-adds it, overrides `m_ttl` to
  `LordConfig.ValkyrieRallyRestedSeconds` (default 1200 s / 20 min).

**RPC registration:** `RegisterRpc()` is called from the `Game.Start` postfix in
`ValkyrieRallyRpcPatch` (`ZRoutedRpc.instance` is recreated per world-join); guards against
duplicate registration on the same instance via `_registeredOn`.

---

## RootwardService (`Phase1D/RootwardService.cs`)

Drives **Rootward** (`GP_Rootward`), the Greydwarf Shaman Lord's Forsaken Power — introduced
in 0.6.3 as a replacement for the old Forest's Embrace FP (whose tree-rest effect moved to the
Greydwarf blessing; see `ForestEmbraceService`). Ticked by `PowerEffectsService.Tick()`.

**Activation detection:** same transition pattern as Howl of the Pack / Valkyrie's Rally —
compares the marker SE instance reference each tick; fires exactly once per F-press, on old
ref ≠ new ref.

**On activation (`Activate`):**
1. Heals the caster for up to 100 HP (`HealAmount`), clamped to missing health so a
   full-health cast wastes nothing.
2. Plays `fx_gdking_rootspawn` + `vfx_lootspawn` at the caster.
3. `FindClosestEnemies` — scans `Character.GetAllCharacters()` within 40 m
   (`EnemyScanRadius`), keeping only characters `BaseAI.IsEnemy(player, c)` reports hostile
   (excludes tamed companions, other players, and passive wildlife), sorts by squared
   distance, and takes the closest 5 (`MaxRoots`). Fewer hostiles in range ⇒ fewer roots —
   never padded back up to 5.
4. `SpawnWardRoot` per target position: snaps to `ZoneSystem.GetGroundHeight`, instantiates the
   resolved `TentaRoot` prefab (candidate list mirrors `GreydwarfLordBrain`'s Root Spawn:
   `TentaRoot`, `gd_king_root`, `gdking_root`, `Root`), marks the ZDO non-persistent,
   `Character.SetTamed(true)` so `BaseAI.IsEnemy` flips it to fight the player's enemies and it
   can never target the player, and attaches a `WardRoot` MonoBehaviour.

**`WardRoot` (`Phase1D/RootwardService.cs`):** same despawn pattern as `PhantomWolf` — destroys
the root after `Lifetime` seconds (30 s safety cap; the vanilla TentaRoot usually retracts
sooner on its own) or immediately if the local player disappears, with a small poof FX, torn
down through `ZNetScene.Destroy` when networked.

---

## HowlAura (`Phase1D/HowlAura.cs`)

MonoBehaviour attached to each empowered tame and the Phantom Wolf during Howl activation.

- Spawns a child `Light` (point, colored, pulsing)
- Optionally attaches a loop particle
- Self-destructs when: Lifetime elapses, host character dies, or the marker SE expires

Phantom Wolf gets larger/brighter aura:
```
AuraColor     = (0.55, 0.35, 1.0)  // violet
AuraIntensity = 4.0
AuraRange     = 4.0
```

---

## PhantomWolf (`Phase1D/PhantomWolf.cs`)

MonoBehaviour attached to each phantom wolf `GameObject`.

- Counts down `Lifetime` seconds
- Despawns early if `Player.m_localPlayer` is gone (logout / death-to-menu) so phantoms never linger
- On despawn: spawns poof VFX, then tears down via `ZNetScene.instance.Destroy` (removes the ZDO)
  when networked, or a plain `Object.Destroy` otherwise
- `Invulnerable` flag (set in synergy) is read by `PhantomWolfInvulnPatch` to nullify incoming damage
- Combined with the non-persistent ZDO set at spawn, phantoms are never written to the save

---

## BlessingSystem (`Phase1C/BlessingSystem.cs`)

Handles the pedestal → player blessing flow:
- Player mounts a Lord trophy on a Lord's Pedestal
- Pedestal stores charge count in ZDO (`BlessingChargesPerTrophy` config, default 5)
- On interact: removes one charge, applies corresponding `SE_*Spirit` to nearby players
- Applying a new blessing removes all other blessing SEs (mutual exclusion via `BlessingHashes`)
- Trophy item is destroyed when charges reach 0

**Persistence:** the active blessing's SE name is stored in
`Player.m_customData["biomelords.blessing"]` (serialized with the character), so a blessing
**survives logout and death** — `Player_OnSpawned_BlessingPersistence` re-applies it from the
SE registry on every spawn (no pedestal charge consumed). A blessing only changes when the
player applies a different one. The re-apply is a **prefix** on `Player.OnSpawned`, so the
blessing is already present while the vanilla body runs (see
[Retired Featherweight rows](#retired-featherweight-rows-0616)).

---

## Chooser's Reprieve (Fallen Valkyrie Lord blessing)

`Phase1D/ChoosersReprieveService.cs`, `Patches/ChoosersReprievePatch.cs`,
`Patches/ValkyrieSightPatch.cs`. Both effects are gated on `SE_FallerValkyrieLordSpirit`
(a marker SE with no stat fields). Replaced Featherweight in 0.6.16; the SE name is unchanged,
so the blessing carries over on existing characters.

**Why this blessing.** Featherweight's extra rows duplicated Valheim 1.0's purchasable Haldor
rows and clashed with every inventory mod (PackPanel, ExtraSlots, AzuExtendedPlayerInventory,
ComfyQuickSlots), and its carry cap overlapped Moder, Megingjord and the Mead of Strength. The
replacement was picked against a dump of every vanilla status effect (armour set bonuses,
capes, meads, trinkets, Forsaken Powers): nothing in vanilla prevents a death (SoftDeath only
spares skills after one) and nothing widens map exploration. Run/jump/swim stamina, regen,
move speed, slow fall, tailwind, carry weight and resistances were all ruled out as taken.

### Chooser's Reprieve — cheat death

`Character_ApplyDamage_ChoosersReprieve` prefixes `Character.ApplyDamage` at `Priority.Last`.
Every player HP loss ends there after armour and resistances (`RPC_Damage`, `SE_Burning`,
`SE_Poison`, `SE_Smoke`, falls), and it runs on the character's owner — for a player, their
own client — so the check is local-only. `ChoosersReprieveService.BeforeDamage`:

1. Barrier up and the hit still carries damage (a burning/poison/smoke tick: those call
   `ApplyDamage` directly and skip `SEMan.OnDamaged`) → the barrier absorbs it
   (`SE_Shield.OnDamaged`). Hits from `RPC_Damage` were already zeroed by the barrier there.
2. Works out what `ApplyDamage` is about to subtract: `hit.GetTotalDamage() ×
   Game.m_localDamgeTakenRate` (the one modifier still to come for players). Non-lethal,
   god/ghost mode, or reprieve still recharging → vanilla runs untouched.
3. Lethal and ready → scales the hit with `hit.ApplyModifier((health − 1) / incoming)` so the
   player is left at **1 HP**, and lets vanilla apply it (damage text, stagger and hit effects
   still play). If the player is already at ~1 HP the whole hit is swallowed instead. Raises the
   barrier, starts the cooldown, the HUD countdown, FX (`fx_himminafl_aoe`, `vfx_lootspawn`) and
   a centre message.

**Barrier** (`SE_ReprieveShield`): built once at first use by `Object.Instantiate` of vanilla
`Staff_shield` from ObjectDB — the same bubble and hit/break effects, but its own HUD name
*Valkyrie's Aegis* (`$se_reprieveshield`) and the Fallen Valkyrie trophy icon, so it can't be
mistaken for a staff-cast barrier — with
`m_levelUpSkillOnBreak = None` (no free Blood Magic), `m_ttlPerItemLevel = 0`,
`m_absorbDamagePerSkillLevel = 0` and no activation animation. `m_absorbDamage` and `m_ttl` come
from `ChoosersReprieveShieldAbsorb` (200) / `ChoosersReprieveShieldDuration` (60) — a level-1
staff barrier; vanilla `SE_Shield.SetLevel` still adds 300 per world level. Added with
`SEMan.AddStatusEffect(StatusEffect, resetTime: true)`, so it needn't be in ObjectDB. Its own
name means it never refreshes or weakens a staff-cast `Staff_shield`; both can be up at once. After adding it, the live
instance's `m_ttl` is set to the configured duration again (`SE_Shield.SetLevel` would otherwise
make it 60 s × item level), and the `Player.Update` tick holds it there; the log line
`barrier raised (… absorb, …s)` shows the timer actually used.

**Cooldown** (`ChoosersReprieveCooldown`, default 900 s): a ZNet world-time stamp in
`Player.m_customData["BiomeLords.ReprieveReadyAt"]`, so relogging or dying doesn't reset it.
`Remaining` clamps to the configured cooldown, so a stamp from another world (a different
clock) or a longer old setting never locks the reprieve out for longer. The HUD countdown is
the `SE_ReprieveSpent` sub-effect (`SubEffectFactory`, Valkyrie trophy icon) with its TTL set to
the remaining time; status effects aren't saved, so the `OnSpawned` postfix restores it. The
`Player.Update` tick removes it if the blessing is switched away and adds it back (with the
remaining time) when the blessing is taken up again mid-cooldown.

### Valkyrie's Sight — wider map reveal

`Minimap_UpdateExplore_ValkyrieSight`: vanilla `Minimap.UpdateExplore` calls
`Explore(position, m_exploreRadius)` (100 m) every `m_exploreInterval` (2 s). The prefix
multiplies `m_exploreRadius` by `ValkyrieSightRadiusMultiplier` (default 2 → 200 m) for that
one call while the local player is blessed, and a finalizer restores it — so a map mod that sets
its own radius keeps its value and simply gets multiplied too. Cost: the explore loop scales
with the radius squared in map pixels (64 m each), so 200 m scans a 9×9-pixel block (vanilla: 5×5) every 2 s.

### Retired Featherweight rows (0.6.16)

A character saved under ≤ 0.6.15 while blessed by the Fallen Valkyrie can come back with items
in rows **below** the grid. `Inventory.Load` keeps them (it passes
`skipValidPositionCheck: true`), but the next step of the spawn, `Player.SetInventorySize(invrows)`
→ `Humanoid.DropInvalidItems`, would throw them on the ground. `Util/LegacyFeatherweightRows`
(hooked by `Humanoid_DropInvalidItems_LegacyFeatherweightRows`, `Priority.First`) crates them
into `CargoCrate`s at the player's feet instead — several default crates, never one enlarged
crate, since a Container rebuilds its inventory from prefab size on reload. It only runs:

- for the local player, on the first spawn after the update (the `OnSpawned` postfix sets
  `m_customData["BiomeLords.FeatherweightRowsRetired"]`);
- when the saved blessing is the Fallen Valkyrie's (switching blessings always crated the rows,
  so nobody else can have items there);
- on items vanilla is about to drop anyway, so it is never worse than no rescue;
- never with ExtraSlots / AzuExtendedPlayerInventory installed (Featherweight never added rows
  there), and never on ComfyQuickSlots' 5th row (`y == 4`).

Inventory mods that replace `Player.SetInventorySize` (PackPanel) never reach
`DropInvalidItems`; they re-place the items with their own logic. Remove the class and its patch
once 0.6.15 saves are no longer a concern.

### Inventory mods

Since 0.6.16 BiomeLords patches **nothing** that reads or sets the player grid's size or
capacity: no `Inventory.Load`, `FindEmptySlot`, `CanAddItem`, `HaveEmptySlot`,
`GetEmptySlots`, `AddItem`, `Player.SetInventorySize` or `InventoryGui.SetInventorySize` patches.
PackPanel, ExtraSlots, AzuExtendedPlayerInventory and ComfyQuickSlots own the grid outright.
The only inventory-adjacent pieces left are the one-time rescue above and the chest window
placement below, which moves `m_container` and needs no mod awareness.

### Storage window placement

`Util/StorageWindowPosition.cs` + `Patches/StorageWindowPositionPatch.cs`

The chest/storage window (`InventoryGui.m_container`) sits wherever the player puts it. Two
inputs, both writing the same pair of client-side (**non**-admin, not server-sync'd) config
values under section `UI`:

| Key | Default | Meaning |
|---|---|---|
| `StorageUiOffsetColumns` | `0` | Horizontal offset from the vanilla spot, in inventory cell widths (+ = right) |
| `StorageUiOffsetRows` | `0` | Vertical offset from the vanilla spot, in inventory row heights (+ = down) |

- **Config** — offsets are measured in **cells** (`m_playerGrid.m_elementSpace`), not pixels, so
  a given setting looks the same at any UI scale or resolution. Re-read on every
  `InventoryGui.Show` and on `SettingChanged`, so config-manager edits apply live.
- **Drag** — `StorageWindowDragger` (a `MonoBehaviour` on `m_container` using the
  `UnityEngine.EventSystems` drag interfaces) lets the player grab the window anywhere except the
  item slots and drop it anywhere on screen; on release the position is converted back to cell
  offsets and saved. Drags starting on a slot are ignored (`StartedOnSlots`) so item handling is
  untouched — without that check Unity's event bubbling would route slot drags to the window.
  A screen-pixel clamp, applied only on placement and when a drag ends, keeps part of the window
  on screen.

`StorageUiOffsetRows` defaulted to `2` until 0.6.15, to clear Featherweight's rows. The default
is `0` from 0.6.16; existing config files keep the value they already have (BepInEx never
rewrites a saved value), so players who want the vanilla spot set it to 0 or drag the window.

**Why no mod detection.** Nothing here inspects the plugin list. Vanilla never writes
`m_container.anchoredPosition` (`UpdateContainer` only toggles its active state), and mods that
reposition the container — ComfyQuickSlots among them — move the container *grid root*, a
**child** of `m_container`. Moving `m_container` therefore carries the whole chest (backdrop +
header + grid) and preserves any other mod's grid-relative offset, so one placement is correct
with or without them.

---

## Item icon rendering (`Phase1B/ItemFactory.cs`)

The Lord's Horn icon is generated at runtime, not authored as a sprite asset, via
Jotunn's `RenderManager.Render(new RenderManager.RenderRequest(item.ItemPrefab) { ... })`
— rendered *after* the prefab is cloned (`TankardAnniversary`) and retinted, so the
icon always matches the current visuals.

**Icon cache gotcha:** Jotunn caches rendered icons on disk keyed by
`prefabName-version-cacheRevision.png` (`Paths.IconCachePath`), not by a content hash
of the mesh/materials. If `RenderRequest.TargetPlugin` is left unset, `version` falls
back to the *game* version only — so a stale icon rendered under an earlier clone
source (e.g. the original `Wishbone` clone) could be served forever via `UseCache =
true`, surviving across restarts until the game version or Jotunn's internal
`cacheRevision` changes. Fixed by setting `TargetPlugin = Plugin.Instance.Info.Metadata`,
which ties the cache key to `BiomeLords`' own mod version so bumping `ModVersion`
forces a fresh render.

---

## PowerClaimSystem (`Phase1C/PowerClaimSystem.cs`)

Runs on Lord death:
- Identifies the Lord by `RegisteredLords.LordIdFor(character)`
- Calls `Player.SetGuardianPower(gpName)` on the killing player
- Shows a HUD message
- Ends the world event via `RandEventSystem.Instance.ResetEvent()`

---

## Network compatibility: joining a server without the mod

`Plugin` is marked `[NetworkCompatibility(CompatibilityLevel.EveryoneMustHaveMod,
VersionStrictness.Minor)]`, which makes `ModModule.IsNeededOnServer()` and `IsNeededOnClient()`
both true, so Jotunn refuses any mismatched connection before the player spawns. Two paths,
both ending in `ConnectionStatus.ErrorVersion`:

| Server | Who refuses, and where | Log line |
|---|---|---|
| Fully vanilla (no Jotunn) | The **client**, in Jotunn's `ZNet.SendPeerInfo` prefix: the server never answered `RPC_Jotunn_ReceiveVersionData`, so `LastServerVersionData` is invalid and a mandatory mod is loaded → `Disconnect` is invoked and peer info is never sent | `Jötunn is not installed on the server. Client has mandatory mods, cancelling connection` |
| Has Jotunn, not BiomeLords | The **server**, in `RPC_Jotunn_ReceiveVersionData` / `ZNet.RPC_PeerInfo`: `CompareVersionData` → `FindAdditionalMods` finds a client module that `IsNeededOnServer` with no server counterpart → `Error(ErrorVersion)` | `Client loaded additional mod: BiomeLords` |

Either way Jotunn's `FejdStartup.ShowConnectError` postfix replaces the vanilla "connection
failed" panel with its own compatibility window, listing BiomeLords under **Additional Mods
Loaded** ("was not loaded on the server"). `VersionStrictness.Minor` compares major+minor only,
so 0.6.13 ↔ 0.6.14 connect fine while 0.6.x ↔ 0.7.x does not.
