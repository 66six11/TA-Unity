using UnityEngine;

namespace TA.PixelRender
{
    // Opt-in to visual residue, independently of animation frame holding.
    [DisallowMultipleComponent]
    public sealed class PixelTrailEmitter : MonoBehaviour
    {
        [Min(.01f)] public float teleportDistance=2;
        [Range(1,180)] public float teleportAngle=120;
        static int nextId=1;
        int id;
        public float SurfaceId => id==0?id=nextId++:id;
        internal static Matrix4x4 RelativeMatrix(Transform root,Transform child)
        {
            var result=Matrix4x4.identity;
            for(var node=child;node&&node!=root;node=node.parent)
                result=Matrix4x4.TRS(node.localPosition,node.localRotation,node.localScale)*result;
            return result;
        }
    }
}
