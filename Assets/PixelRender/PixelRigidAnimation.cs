using System.Collections.Generic;
using UnityEngine;

namespace TA.PixelRender
{
    // One immutable pose per observed animation tick. Never interpolates or changes scene TRS.
    [DisallowMultipleComponent]
    public sealed class PixelRigidAnimation : MonoBehaviour
    {
        [Min(.01f)] public float teleportDistance=2;
        [Range(1,180)] public float teleportAngle=120;
        public int SampleCount => samples.Count;
        public struct Pose
        {
            public long frame;
            public Vector3 position,scale;
            public Quaternion rotation;
            public Matrix4x4 Matrix => Matrix4x4.TRS(position,rotation,scale);
        }
        readonly List<Pose> samples=new List<Pose>(8);
        Transform previousParent;
        int recordedRate;
        public void ResetHistory(){samples.Clear();previousParent=transform.parent;recordedRate=0;}
        void OnEnable(){ResetHistory();}
        void OnDisable(){ResetHistory();}
        public void Capture(PixelAnimationClock clock)
        {
            int rate=Mathf.Clamp(clock.presentationRate,1,60);long frame=clock.FrameIndex;
            if(recordedRate!=0&&recordedRate!=rate)ResetHistory();
            if(samples.Count>0)
            {
                var last=samples[samples.Count-1];
                if(frame<last.frame||previousParent!=transform.parent||Vector3.Distance(last.position,transform.position)>teleportDistance||Quaternion.Angle(last.rotation,transform.rotation)>teleportAngle)ResetHistory();
            }
            RecordFrame(frame);recordedRate=rate;
        }
        public void RecordFrame(long frame)
        {
            if(samples.Count>0)
            {
                var last=samples[samples.Count-1];
                if(frame==last.frame)return;
                if(frame<last.frame || previousParent!=transform.parent)
                    ResetHistory();
            }
            previousParent=transform.parent;
            samples.Add(new Pose{frame=frame,position=transform.position,rotation=transform.rotation,scale=transform.lossyScale});
            while(samples.Count>6)samples.RemoveAt(0);
        }
        public bool TryGetFrame(long frame,out Pose pose)
        {
            for(int i=samples.Count-1;i>=0;i--)if(samples[i].frame==frame){pose=samples[i];return true;}
            pose=default;return false;
        }
        public bool TryDelta(long frame,out Matrix4x4 delta)
        {
            delta=Matrix4x4.identity;
            if(!isActiveAndEnabled||!TryGetFrame(frame,out var pose))return false;
            var actual=transform.localToWorldMatrix;
            var trs=Matrix4x4.TRS(transform.position,transform.rotation,transform.lossyScale);
            float error=0;for(int i=0;i<16;i++)error=Mathf.Max(error,Mathf.Abs(trs[i]-actual[i]));
            if(error>.001f||Mathf.Abs(actual.determinant)<1e-8f||pose.scale.x<=0||pose.scale.y<=0||pose.scale.z<=0)return false;
            delta=pose.Matrix*actual.inverse;return true;
        }
        internal Matrix4x4 RelativeMatrix(Transform child)
        {
            var result=Matrix4x4.identity;
            for(var node=child;node&&node!=transform;node=node.parent)
                result=Matrix4x4.TRS(node.localPosition,node.localRotation,node.localScale)*result;
            return result;
        }
    }
}
