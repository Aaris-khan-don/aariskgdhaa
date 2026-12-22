using System;
using UnityEngine;

namespace Aaris.MapReview
{
    public enum AarisDamageKind : byte { Bullet, Explosion, Environment, Impact }

    // A value snapshot belongs to this exact accepted hit, even if another
    // listener heals or applies nested damage while callbacks are running.
    public readonly struct AarisDamageNotice
    {
        public readonly float Amount;
        public readonly Vector3 Origin;
        public readonly bool HasDirection, Headshot;
        public readonly AarisDamageKind Kind;
        internal AarisDamageNotice(float amount, Vector3 origin, bool directional,
            bool headshot, AarisDamageKind kind)
        { Amount = amount; Origin = origin; HasDirection = directional; Headshot = headshot; Kind = kind; }
    }

    /// <summary>
    /// Offline health receiver shared by player and future AI bot prefabs.
    /// Existing guns and frag explosions already use IAarisDamageable.
    /// The player match controller consumes the same death event available to bots.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class AarisOfflineHealth : MonoBehaviour, IAarisDamageable
    {
        [SerializeField, Min(1f)] private float maximumHealth = 200f;
        [SerializeField, Min(1f)] private float maximumHelmetDurability = 75f;
        [SerializeField, Range(0f, 1f)] private float helmetProtection = 0.35f;
        private const float MaximumVestDurability = 90f;
        private const float SupplyHelmetDurability = 120f, SupplyVestDurability = 150f;
        private float current, helmetDurability, vestDurability;
        private bool supplyHelmet, supplyVest;
        public float VestDurability => vestDurability;
        internal float VestProtection => Mathf.Clamp01(vestDurability /
            (supplyVest ? SupplyVestDurability : MaximumVestDurability));
        internal float HelmetProtection => Mathf.Clamp01(helmetDurability / Mathf.Max(1f,
            supplyHelmet ? Mathf.Max(SupplyHelmetDurability, maximumHelmetDurability) : maximumHelmetDurability));
        internal bool CanEquipHelmet => !dead && (!supplyHelmet || helmetDurability <= .01f) &&
            helmetDurability < maximumHelmetDurability - .01f;
        internal bool CanEquipVest => !dead && (!supplyVest || vestDurability <= .01f) &&
            vestDurability < MaximumVestDurability - .01f;
        public bool CanEquipSupplyHelmet => !dead &&
            (!supplyHelmet || helmetDurability < SupplyHelmetDurability - .01f);
        public bool CanEquipSupplyVest => !dead &&
            (!supplyVest || vestDurability < SupplyVestDurability - .01f);

        public bool TryEquipSupplyHelmet()
        {
            if (!CanEquipSupplyHelmet) return false;
            supplyHelmet = true;
            helmetDurability = Mathf.Max(SupplyHelmetDurability, maximumHelmetDurability);
            HealthChanged?.Invoke(this);
            return true;
        }

        public bool TryEquipSupplyVest()
        {
            if (!CanEquipSupplyVest) return false;
            supplyVest = true;
            vestDurability = SupplyVestDurability;
            HealthChanged?.Invoke(this);
            return true;
        }

        public bool TryEquipVest()
        {
            if (!CanEquipVest) return false;
            supplyVest = false;
            vestDurability = MaximumVestDurability;
            HealthChanged?.Invoke(this);
            return true;
        }
        internal bool GetArmor(bool helmet, out bool premium, out float durability)
        {
            premium = helmet ? supplyHelmet : supplyVest;
            durability = helmet ? helmetDurability : vestDurability;
            return !dead && durability > .01f;
        }

        internal bool CanEquipRecoveredArmor(bool helmet, bool premium, float durability)
        {
            if (dead || durability <= .01f) return false;
            if (!GetArmor(helmet, out bool currentPremium, out float currentDurability)) return true;
            return currentPremium == premium ? durability > currentDurability + .01f : premium;
        }

        internal bool TryEquipRecoveredArmor(bool helmet, bool premium, float durability)
        {
            if (!CanEquipRecoveredArmor(helmet, premium, durability)) return false;
            if (helmet)
            {
                supplyHelmet = premium;
                helmetDurability = durability;
            }
            else
            {
                supplyVest = premium;
                vestDurability = durability;
            }
            HealthChanged?.Invoke(this);
            return true;
        }

        internal void RemoveArmor(bool helmet)
        {
            if (helmet)
            {
                supplyHelmet = false;
                helmetDurability = 0f;
            }
            else
            {
                supplyVest = false;
                vestDurability = 0f;
            }
            HealthChanged?.Invoke(this);
        }

        private bool dead;
        private uint damageRevision;

        public float CurrentHealth => current;
        public float MaximumHealth => maximumHealth;
        public bool IsDead => dead;
        public float HelmetDurability => helmetDurability;
        // A real HP loss remains observable even when a synchronous listener
        // restores health before the HUD's next Update (medkit interruption).
        public uint DamageRevision => damageRevision;
        // Death is terminal for this component. Record its cause before any
        // callback can apply a nested hit or mutate an observer's state.
        public GameObject KillingAttacker { get; private set; }
        public bool KillingHeadshot { get; private set; }
        public bool TryEquipHelmet()
        {
            if (!CanEquipHelmet) return false;
            supplyHelmet = false;
            helmetDurability = maximumHelmetDurability;
            HealthChanged?.Invoke(this);
            return true;
        }
        public event Action<AarisOfflineHealth> Died;
        public event Action<AarisOfflineHealth> HealthChanged;
        // Authoritative combat feedback; listeners receive only actual HP loss.
        public event Action<AarisOfflineHealth, float, GameObject> Damaged;
        public event Action<AarisOfflineHealth, AarisDamageNotice> DamageReceived;

        private void Awake() => current = maximumHealth;

        private void OnControllerColliderHit(ControllerColliderHit hit)
        {
            if (dead || hit == null || hit.rigidbody == null || hit.controller == null) return;
            // CharacterController.Move reports contacts here rather than
            // relying on a Rigidbody collision callback on the character.
            // Both contact paths share the vehicle's per-combatant cooldown.
            var vehicle = hit.rigidbody.GetComponent<AarisVehicleMotor>();
            if (vehicle != null)
                vehicle.ApplyControllerImpact(this, hit.controller.velocity, hit.normal, hit.point);
        }

        // Generic explosions, environmental damage and body hits do not consume helmets.
        public void ApplyDamage(float amount, GameObject attacker)
        {
            ResolveDamage(amount, attacker, false, false,
                attacker != null ? attacker.transform.position : transform.position,
                attacker != null ? AarisDamageKind.Impact : AarisDamageKind.Environment);
        }

        // The thrower's current position is not the blast's origin. In
        // particular, a player's own grenade can hit from behind after a turn.
        public void ApplyExplosionDamage(float amount, GameObject attacker, Vector3 blastOrigin)
        {
            ResolveDamage(amount, attacker, false, false, blastOrigin, AarisDamageKind.Explosion);
        }

        internal float ApplyImpactDamage(float amount, GameObject attacker, Vector3 impactOrigin) =>
            ResolveDamage(amount, attacker, false, false, impactOrigin, AarisDamageKind.Impact);

        public void ApplyHitDamage(float amount, GameObject attacker, bool headshot)
        {
            ApplyHitDamageAndGetLoss(amount, attacker, headshot);
        }

        // The shooter's hit marker needs this immutable per-call result.
        // Reading CurrentHealth after callbacks can include a nested hit or
        // healing from another listener and misattribute outgoing damage.
        internal float ApplyHitDamageAndGetLoss(float amount, GameObject attacker, bool headshot)
            => ResolveDamage(amount, attacker, headshot, true,
                attacker != null ? attacker.transform.position : transform.position, AarisDamageKind.Bullet);

        private float ResolveDamage(float amount, GameObject attacker, bool headshot, bool directHit,
            Vector3 origin, AarisDamageKind kind)
        {
            if (dead || float.IsNaN(amount) || float.IsInfinity(amount) || amount <= 0f) return 0f;
            float previous = current;
            float absorbed = headshot
                ? Mathf.Min(helmetDurability, amount * (supplyHelmet ? Mathf.Max(.50f, helmetProtection) : helmetProtection))
                : directHit ? Mathf.Min(vestDurability, amount * (supplyVest ? .45f : .30f)) : 0f;
            if (headshot) helmetDurability -= absorbed;
            else vestDurability -= absorbed;
            current = Mathf.Max(0f, current - (amount - absorbed));
            float appliedLoss = previous - current;
            bool becameDead = current <= 0f;
            // Publish fatality before notifying HUD/AI health observers:
            // a zero-HP notification must already report IsDead = true.
            if (becameDead)
            {
                dead = true;
                KillingAttacker = attacker;
                KillingHeadshot = headshot && directHit;
            }
            Vector3 incoming = origin - transform.position;
            incoming.y = 0f;
            bool hasDirection = kind != AarisDamageKind.Environment &&
                !float.IsNaN(origin.x) && !float.IsInfinity(origin.x) &&
                !float.IsNaN(origin.y) && !float.IsInfinity(origin.y) &&
                !float.IsNaN(origin.z) && !float.IsInfinity(origin.z) &&
                incoming.sqrMagnitude > .01f;
            var notice = new AarisDamageNotice(appliedLoss, origin, hasDirection, headshot, kind);
            if (appliedLoss > 0f) unchecked { damageRevision++; }
            HealthChanged?.Invoke(this);
            // Each notification describes THIS hit, not a nested damage/heal
            // performed by another listener. Only its own lethal transition
            // may publish death; an outer nonfatal call must not repeat it.
            if (appliedLoss > 0f) Damaged?.Invoke(this, appliedLoss, attacker);
            if (appliedLoss > 0f) DamageReceived?.Invoke(this, notice);
            if (!becameDead) return appliedLoss;
            Died?.Invoke(this);
            // Keep the development event without walking the damage stack for
            // every elimination. Warnings and errors retain their normal traces.
            if (Debug.isDebugBuild)
                Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, this,
                    "Aaris offline combat: combatant defeated.", Array.Empty<object>());
            return appliedLoss;
        }

        public void RestoreHealth(float amount)
        {
            if (dead || amount <= 0f || float.IsNaN(amount) || float.IsInfinity(amount)) return;
            current = Mathf.Min(maximumHealth, current + amount);
            HealthChanged?.Invoke(this);
        }
    }
}
