using UnityEngine;

namespace TA.PixelRender
{
    [ExecuteAlways,DisallowMultipleComponent]
    public sealed class PixelSnapGroup : MonoBehaviour
    {
        [Tooltip("Shared pivot for this group and its child renderers. Empty uses this Transform's origin. Disabling a group bypasses alignment for its subtree.")]
        public Transform anchor;

        // A world-space translation matrix, applied after each renderer's model matrix.
        public Matrix4x4 RenderOffset(PixelFrameData frame)
        {return RenderOffset(frame,anchor?anchor.position:transform.position);}
        public Matrix4x4 RenderOffset(PixelFrameData frame,Vector3 worldOrigin)
        {
            var step=frame.PixelWorldSize;var p=frame.GPUProjection;
            if(!isActiveAndEnabled || step.x<=0 || step.y<=0 || !float.IsFinite(step.x+step.y) ||
                Mathf.Abs(p.m01)>1e-6f || Mathf.Abs(p.m10)>1e-6f || Mathf.Abs(p.m02)>1e-6f || Mathf.Abs(p.m12)>1e-6f || Mathf.Abs(p.m20)>1e-6f || Mathf.Abs(p.m21)>1e-6f)
                return Matrix4x4.identity;
            Vector3 origin=frame.View.MultiplyPoint3x4(worldOrigin);
            var delta=new Vector3(Mathf.Round(origin.x/step.x)*step.x-origin.x,Mathf.Round(origin.y/step.y)*step.y-origin.y,0);
            return Matrix4x4.Translate(frame.InverseView.MultiplyVector(delta));
        }
    }
}
