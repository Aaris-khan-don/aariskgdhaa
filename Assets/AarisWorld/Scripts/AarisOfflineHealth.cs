using System;
using UnityEngine;

namespace Aaris.MapReview
{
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
        private float current, helmetDurability, vestDurability;
        public float VestDurability => vestDurability;
        internal bool CanEquipHelmet => !dead && helmetDurability < maximumHelmetDurability - .01f;
        internal bool CanEquipVest => !dead && vestDurability < MaximumVestDurability - .01f;

        public bool TryEquipVest()
        {
            if (!CanEquipVest) return false;
            vestDurability = MaximumVestDurability;
            HealthChanged?.Invoke(this);
            return true;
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
        public bool TryEquipHelmet()
        {
            if (!CanEquipHelmet) return false;
            helmetDurability = maximumHelmetDurability;
            HealthChanged?.Invoke(this);
            return true;
        }
        public event Action<AarisOfflineHealth> Died;
        public event Action<AarisOfflineHealth> HealthChanged;
        // Authoritative combat feedback; listeners receive only actual HP loss.
        public event Action<AarisOfflineHealth, float, GameObject> Damaged;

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

        // Generic explosions, zone damage and body hits do not consume helmets.
        public void ApplyDamage(float amount, GameObject attacker)
        {
            ResolveDamage(amount, attacker, false, false);
        }

        public void ApplyHitDamage(float amount, GameObject attacker, bool headshot)
        {
            ApplyHitDamageAndGetLoss(amount, attacker, headshot);
        }

        // The shooter's hit marker needs this immutable per-call result.
        // Reading CurrentHealth after callbacks can include a nested hit or
        // healing from another listener and misattribute outgoing damage.
        internal float ApplyHitDamageAndGetLoss(float amount, GameObject attacker, bool headshot)
            => ResolveDamage(amount, attacker, headshot, true);

        private float ResolveDamage(float amount, GameObject attacker, bool headshot, bool directHit)
        {
            if (dead || float.IsNaN(amount) || float.IsInfinity(amount) || amount <= 0f) return 0f;
            float previous = current;
            float absorbed = headshot
                ? Mathf.Min(helmetDurability, amount * helmetProtection)
                : directHit ? Mathf.Min(vestDurability, amount * .30f) : 0f;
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
            }
            if (appliedLoss > 0f) unchecked { damageRevision++; }
            HealthChanged?.Invoke(this);
            // Each notification describes THIS hit, not a nested damage/heal
            // performed by another listener. Only its own lethal transition
            // may publish death; an outer nonfatal call must not repeat it.
            if (appliedLoss > 0f) Damaged?.Invoke(this, appliedLoss, attacker);
            if (!becameDead) return appliedLoss;
            Died?.Invoke(this);
            // Elimination logs should not capture stack traces for up to 100 bots
            // in a production Android match. Keep development diagnostics.
            if (Debug.isDebugBuild)
                Debug.Log("Aaris offline combat: combatant defeated.");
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
