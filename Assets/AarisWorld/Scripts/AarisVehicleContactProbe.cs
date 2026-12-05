#if UNITY_EDITOR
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

        private void OnControllerColliderHit(ControllerColliderHit hit)
        {
            if (hit == null || hit.rigidbody == null ||
                hit.rigidbody.GetComponent<AarisVehicleMotor>() == null) return;
            ControllerContacts++;
            LastControllerNormal = hit.normal;
        }

        private void OnCollisionEnter(Collision collision)
        {
            if (collision == null || collision.collider == null ||
                collision.collider.GetComponentInParent<AarisOfflineHealth>() == null) return;
            VehicleCollisions++;
            if (collision.collider is CharacterController) ControllerBodyCollisions++;
            else OtherBodyCollisions++;
            LargestCollisionSpeed = Mathf.Max(LargestCollisionSpeed, collision.relativeVelocity.magnitude);
        }
    }
}
#endif
