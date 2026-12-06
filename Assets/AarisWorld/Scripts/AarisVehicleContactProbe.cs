#if UNITY_EDITOR
using System;
using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>Editor-only witness of actual Unity callbacks; contains no damage logic.</summary>
    [DisallowMultipleComponent]
    public sealed class AarisVehicleContactProbe : MonoBehaviour
    {
        public int ControllerContacts { get; private set; }
        public int VehicleCollisions { get; private set; }
        public int ControllerBodyCollisions { get; private set; }
        public int OtherBodyCollisions { get; private set; }
        public Vector3 LastControllerNormal { get; private set; }
        public float LargestCollisionSpeed { get; private set; }

        // Optional Editor diagnostics subscribe only during setup and remove
        // their own handlers after capture. Native callbacks/counters stay real.
        public event Action<AarisVehicleContactProbe, AarisVehicleMotor, ControllerColliderHit> ControllerContactObserved;
        public event Action<AarisVehicleContactProbe, Collision, bool> BodyContactObserved;

        private void OnControllerColliderHit(ControllerColliderHit hit)
        {
            if (hit == null || hit.rigidbody == null) return;
            var vehicle = hit.rigidbody.GetComponent<AarisVehicleMotor>();
            if (vehicle == null) return;
            ControllerContacts++;
            LastControllerNormal = hit.normal;
            ControllerContactObserved?.Invoke(this, vehicle, hit);
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (collision == null || collision.collider == null) return;
            if (collision.collider.GetComponentInParent<AarisOfflineHealth>() != null)
            {
                VehicleCollisions++;
                if (collision.collider is CharacterController) ControllerBodyCollisions++;
                else OtherBodyCollisions++;
                LargestCollisionSpeed = Mathf.Max(LargestCollisionSpeed, collision.relativeVelocity.magnitude);
            }
            BodyContactObserved?.Invoke(this, collision, false);
        }

        private void OnCollisionStay(Collision collision)
        {
            if (BodyContactObserved == null || collision == null || collision.collider == null) return;
            BodyContactObserved?.Invoke(this, collision, true);
        }
    }
}
#endif
