using UnityEngine;

namespace Aaris.MapReview
{
    // A reference on the imported wall keeps its matching preview available
    // through the same async model request, including in stripped players.
    [DisallowMultipleComponent]
    public sealed class AarisGlooPreviewGeometry : MonoBehaviour
    {
        [HideInInspector] public Mesh mesh;
    }
}
