using UnityEngine;

namespace Aaris.MapReview
{
    /// <summary>
    /// Authored passive visual attachment. Its shared material is already final;
    /// its geometry must not change weapon-body normalization or grip/muzzle math.
    /// Floor clearance can explicitly include the attachment after body scaling.
    /// No runtime callback, material instance, collider or extra camera is needed.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public sealed class AarisWeaponAttachmentVisual : MonoBehaviour
    {
        [SerializeField, HideInInspector] private string authoringId;
        public string AuthoringId => authoringId;
    }
}
