using System.Globalization;
using UnityEngine;
using BiomeLords.Config;
using BiomeLords.Phase1C;
using BiomeLords.Util;

namespace BiomeLords.Phase1D
{
    /// <summary>
    /// Fallen Valkyrie Lord blessing — Chooser's Reprieve.
    ///
    /// The Valkyrie chooses who lives: while the blessing is active, the first blow
    /// that would kill the local player leaves them at 1 HP instead and wraps them
    /// in the Staff of Protection's barrier (a copy of vanilla Staff_shield that
    /// absorbs LordConfig.ChoosersReprieveShieldAbsorb damage, plus vanilla's
    /// per-world-level bonus, for LordConfig.ChoosersReprieveShieldDuration seconds).
    /// Then the reprieve is spent for LordConfig.ChoosersReprieveCooldown seconds.
    ///
    /// Nothing in vanilla prevents a death: SoftDeath only spares skills after one.
    ///
    /// Hooked from Character.ApplyDamage (ChoosersReprievePatch), the single place
    /// every player HP loss goes through — melee, projectiles, falls, burning,
    /// poison, smoke — after armour and resistances. It runs on the character's
    /// owner, which for a player is that player's own client, so this is local-only.
    ///
    /// The cooldown is a ZNet world-time stamp in Player.m_customData
    /// (<see cref="ReadyAtKey"/>), so relogging or dying doesn't reset it. A HUD
    /// countdown (SE_ReprieveSpent) shows while it recharges; status effects are
    /// not saved, so <see cref="OnSpawned"/> restores it after a spawn and
    /// <see cref="Tick"/> restores it when the blessing is taken up again mid-cooldown.
    /// </summary>
    public static class ChoosersReprieveService
    {
        /// <summary>Player.m_customData: world time (seconds) at which the reprieve is ready.</summary>
        public const string ReadyAtKey = "BiomeLords.ReprieveReadyAt";

        private static int _blessingHash;
        private static int _spentHash;
        private static SE_Shield _shieldProto;

        /// <summary>Internal name of the reprieve's barrier. Distinct from vanilla
        /// Staff_shield so it never refreshes or downgrades a staff-cast shield.</summary>
        public const string ShieldSE = "SE_ReprieveShield";
        private const string VanillaStaffShield = "Staff_shield";

        private static int BlessingHash =>
            _blessingHash != 0 ? _blessingHash
                : (_blessingHash = StatusEffectFactory.FallerValkyrieLordSpiritSE.GetStableHashCode());

        private static int SpentHash =>
            _spentHash != 0 ? _spentHash
                : (_spentHash = SubEffectFactory.ReprieveSpentSE.GetStableHashCode());

        public static bool HasBlessing(Player p)
        {
            var seman = p?.GetSEMan();
            return seman != null && seman.HaveStatusEffect(BlessingHash);
        }

        private static float Cooldown => Mathf.Max(0f, LordConfig.ChoosersReprieveCooldown?.Value ?? 900f);

        private static double Now => ZNet.instance != null ? ZNet.instance.GetTimeSeconds() : 0d;

        /// <summary>Seconds until the reprieve is ready again (0 = ready). A stamp from
        /// another world (whose clock is far ahead) or from a longer old setting is pulled
        /// back to one configured cooldown from now and saved. Only clamping the returned
        /// number is not enough: the old stamp would keep it at a full cooldown forever.</summary>
        public static float Remaining(Player p)
        {
            if (p?.m_customData == null || !p.m_customData.TryGetValue(ReadyAtKey, out var raw)) return 0f;
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var readyAt)) return 0f;
            double left = readyAt - Now;
            if (left <= 0d) return 0f;

            float cooldown = Cooldown;
            if (left <= cooldown) return (float)left;
            // No world clock yet (still connecting): report it, don't rewrite the stamp.
            if (ZNet.instance != null)
                p.m_customData[ReadyAtKey] = (Now + cooldown).ToString("R", CultureInfo.InvariantCulture);
            return cooldown;
        }

        /// <summary>
        /// Called before vanilla applies damage to the local player. On a lethal hit
        /// with the reprieve ready, scales the hit down so the player is left at 1 HP
        /// and lets it land (damage text, stagger and hit effects still play), then
        /// raises the barrier. Later hits reach the barrier first: SEMan.OnDamaged
        /// runs in Character.RPC_Damage before ApplyDamage.
        /// </summary>
        public static bool BeforeDamage(Player p, HitData hit)
        {
            if (p == null || hit == null || p.IsDead()) return true;

            AbsorbDamageOverTime(p, hit);
            if (!HasBlessing(p)) return true;

            // The same number ApplyDamage is about to subtract: armour and resistances
            // are already in the hit; only the world's damage-taken rate is still to come.
            // Falls, lava and the boiling Ashlands sea use the untyped m_damage field, which
            // HitData.ApplyModifier leaves alone, so that part is never scaled by the rate.
            float untyped  = hit.m_damage.m_damage;
            float incoming = (hit.GetTotalDamage() - untyped) * Game.m_localDamgeTakenRate + untyped;
            float health   = p.GetHealth();
            if (incoming <= 0f || health - incoming > 0f) return true;
            if (p.InGodMode() || p.InGhostMode()) return true;
            if (Remaining(p) > 0f) return true;

            Trigger(p);

            float keep = health - 1f;
            if (keep <= 0.1f) return false;   // already at ~1 HP: the whole hit is turned aside
            hit.ApplyModifier(keep / incoming);
            hit.m_damage.m_damage = untyped * (keep / incoming);
            return true;
        }

        private static void Trigger(Player p)
        {
            float cooldown = Cooldown;
            p.m_customData[ReadyAtKey] = (Now + cooldown).ToString("R", CultureInfo.InvariantCulture);
            ShowCountdown(p, cooldown);
            RaiseShield(p);

            var pos = p.transform.position + Vector3.up;
            FxLibrary.TrySpawn("fx_himminafl_aoe", pos);
            FxLibrary.TrySpawn("vfx_lootspawn",   pos);

            p.Message(MessageHud.MessageType.Center, "$biomelords_reprieve_triggered");
            Jotunn.Logger.LogInfo($"[BiomeLords] Chooser's Reprieve: death turned aside; next in {cooldown:F0}s.");
        }

        /// <summary>Spawn: restore the HUD countdown if the reprieve is still recharging.</summary>
        public static void OnSpawned(Player p)
        {
            if (!HasBlessing(p)) return;
            float remaining = Remaining(p);
            if (remaining > 0f) ShowCountdown(p, remaining);
        }

        /// <summary>Per-frame: keep the countdown in step with the blessing — drop it
        /// when the blessing is switched away, and bring it back when the blessing is
        /// taken up again before the cooldown has run out.</summary>
        public static void Tick()
        {
            var p = Player.m_localPlayer;
            var seman = p?.GetSEMan();
            if (seman == null || p.IsDead()) return;
            ClampShield(seman);

            var icon = seman.GetStatusEffect(SpentHash);
            if (!HasBlessing(p))
            {
                if (icon != null) seman.RemoveStatusEffect(SpentHash);
                return;
            }

            // Half a second of slack so the icon isn't re-added in the frame its own
            // TTL ran out (float TTL vs double world clock). An icon that no longer agrees
            // with the clock (cooldown setting lowered, night slept through) is reset.
            float remaining = Remaining(p);
            if (icon != null)
            {
                if (Mathf.Abs(icon.GetRemaningTime() - remaining) <= 2f) return;
                if (remaining <= 0.5f) { seman.RemoveStatusEffect(SpentHash); return; }
            }
            if (remaining > 0.5f) ShowCountdown(p, remaining);
        }

        /// <summary>Valkyrie's Aegis: a copy of vanilla Staff_shield (same bubble, hit
        /// and break effects) with its own HUD name and the Fallen Valkyrie trophy icon,
        /// so it can't be mistaken for a staff-cast barrier, our own absorb amount and
        /// duration, and no Blood Magic skill gain when it breaks.</summary>
        private static void RaiseShield(Player p)
        {
            float absorb   = Mathf.Max(0f, LordConfig.ChoosersReprieveShieldAbsorb?.Value ?? 200f);
            float duration = Mathf.Max(0f, LordConfig.ChoosersReprieveShieldDuration?.Value ?? 60f);
            if (absorb <= 0f || duration <= 0f) return;

            var proto = GetShieldProto();
            if (proto == null)
            {
                Jotunn.Logger.LogWarning($"[BiomeLords] Chooser's Reprieve: vanilla {VanillaStaffShield} not found; no barrier raised.");
                return;
            }
            proto.m_absorbDamage = absorb;
            proto.m_ttl          = duration;

            // resetTime re-arms a barrier that is still up from an earlier reprieve.
            var seman = p.GetSEMan();
            if (seman == null) return;
            seman.AddStatusEffect(proto, resetTime: true);

            // Pin the live instance's timer: SE_Shield.SetLevel rewrites m_ttl to
            // 60 s × item level whenever m_ttlPerItemLevel is set, so never trust the
            // copy to keep what the prototype carried.
            var live = seman.GetStatusEffect(ShieldHash);
            if (live == null) return;
            live.m_ttl = duration;
            live.ResetTime();
            Jotunn.Logger.LogInfo($"[BiomeLords] Chooser's Reprieve: barrier raised ({absorb:F0} absorb, {live.m_ttl:F0}s).");
        }

        /// <summary>Hold the barrier to the configured duration: if anything has
        /// stretched its timer, cut it back.</summary>
        private static void ClampShield(SEMan seman)
        {
            var live = seman.GetStatusEffect(ShieldHash);
            if (live == null) return;
            float duration = Mathf.Max(0f, LordConfig.ChoosersReprieveShieldDuration?.Value ?? 60f);
            if (duration > 0f && (live.m_ttl <= 0f || live.m_ttl > duration))
            {
                Jotunn.Logger.LogWarning($"[BiomeLords] Chooser's Reprieve: barrier timer was {live.m_ttl:F0}s; held to {duration:F0}s.");
                live.m_ttl = duration;
            }
        }

        /// <summary>
        /// Vanilla barriers only see hits that come through Character.RPC_Damage
        /// (SEMan.OnDamaged). Burning, poison and smoke ticks call ApplyDamage directly
        /// and go straight past them, so a player saved at 1 HP while burning would
        /// die on the next tick. While the reprieve's barrier is up, hand those hits
        /// to it as well. Hits that already went through RPC_Damage arrive here zeroed
        /// by the barrier, so nothing is counted twice.
        /// </summary>
        private static void AbsorbDamageOverTime(Player p, HitData hit)
        {
            if (hit.GetTotalDamage() <= 0f) return;
            var shield = p.GetSEMan()?.GetStatusEffect(ShieldHash);
            if (shield == null) return;

            // Falls, lava and the boiling sea come through RPC_Damage, so the barrier has
            // already counted them, but it cannot zero their untyped damage. Finish that
            // here without counting the hit a second time.
            if (hit.m_hitType == HitData.HitType.Fall
                || hit.m_hitType == HitData.HitType.AshlandsLava
                || hit.m_hitType == HitData.HitType.AshlandsOcean)
            {
                hit.ApplyModifier(0f);
                hit.m_damage.m_damage = 0f;
                return;
            }

            // DoT hits carry no point/direction; the barrier's hit effect needs both.
            if (hit.m_point == Vector3.zero) hit.m_point = p.GetCenterPoint();
            if (hit.m_dir == Vector3.zero)   hit.m_dir   = -p.transform.forward;
            shield.OnDamaged(hit, null);
        }

        private static int _shieldHash;
        private static int ShieldHash =>
            _shieldHash != 0 ? _shieldHash : (_shieldHash = ShieldSE.GetStableHashCode());

        private static SE_Shield GetShieldProto()
        {
            if (_shieldProto != null) return _shieldProto;
            var staff = ObjectDB.instance?.GetStatusEffect(VanillaStaffShield.GetStableHashCode()) as SE_Shield;
            if (staff == null) return null;

            var se = Object.Instantiate(staff);
            se.name                        = ShieldSE;
            se.m_levelUpSkillOnBreak       = Skills.SkillType.None;  // no free Blood Magic
            se.m_ttlPerItemLevel           = 0;                      // keep our m_ttl (SetLevel gets item level 0)
            se.m_absorbDamagePerSkillLevel = 0f;                     // no skill to scale from
            se.m_activationAnimation       = "";                     // don't play the cast animation mid-fight
            se.m_name                      = "$se_reprieveshield";   // "Valkyrie's Aegis", not the staff's name
            se.m_tooltip                   = "$se_reprieveshield_tooltip";
            se.m_icon                      = null;
            SubEffectFactory.EnsureIcon(se, "TrophyFallenValkyrie");
            if (se.m_icon == null) se.m_icon = staff.m_icon;
            return _shieldProto = se;
        }

        private static void ShowCountdown(Player p, float seconds)
        {
            var seman = p.GetSEMan();
            if (seman == null || seconds <= 0f) return;

            if (SubEffectFactory.ByName.TryGetValue(SubEffectFactory.ReprieveSpentSE, out var proto) && proto != null)
                SubEffectFactory.EnsureIcon(proto, "TrophyFallenValkyrie");

            var se = seman.AddStatusEffect(SpentHash, resetTime: true);
            if (se != null) se.m_ttl = seconds;
        }
    }
}
