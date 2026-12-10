using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace TA.PixelRender
{
    [ExecuteAlways,DisallowMultipleComponent,RequireComponent(typeof(PixelCamera))]
    public sealed class PixelSubpixelTrail : MonoBehaviour
    {
        [Range(1,60),Tooltip("Trail publication frequency when the animation clock is inactive.")]
        public int updateRate=12;
        [Tooltip("Lifetime in animation frames while the clock is active, otherwise in trail updates.")]
        [Range(0,4)] public int lifetimeFrames=1;
        [Range(1,4),Tooltip("Temporal colour classes. Same class keeps the newest colour; overlaps never accumulate opacity.")]
        public int colorLevels=2;
        [Range(0,1)] public float strength=.45f;
        [Range(0,4),Tooltip("Zero keeps full coverage; positive values retain the outer boundary in output pixels.")]
        public int boundaryWidth;
        [Range(0,64),Tooltip("Off-screen cache margin in output pixels. Newly exposed areas beyond this margin have no history.")]
        public int cacheMargin=16;
        [Tooltip("Capture independent information samples. Disable to capture one sample per output pixel for comparison and lower history memory use.")]
        public bool highResolutionHistory=false;
        [Range(1,32),Tooltip("Angular subdivision budget. Adaptive half-information-pixel path sampling can exceed this budget to retain coverage.")]
        public int maxSubdivisions=16;
        [Min(.001f)] public float depthTolerance=.03f;
        [Header("Effective pixel motion")]
        [Min(.00001f),Tooltip("Minimum eye-depth change for accepting a new surface state.")]
        public float motionDepthThreshold=.001f;
        [Range(.01f,10),Tooltip("Minimum world-normal angle change in degrees.")]
        public float motionNormalAngle=.5f;
        [Min(.00001f)] public float motionColorThreshold=.001f;
        public bool previewInEditMode;
        public double SampleTimeOverride {get;set;}=double.NaN;
        public double SampleTime => double.IsNaN(SampleTimeOverride)?Time.timeAsDouble:SampleTimeOverride;
        public long FrameIndex => (long)Math.Floor(SampleTime*Mathf.Clamp(updateRate,1,60));
        PixelTrailHistory history;
        public bool HasGenerations => history!=null&&history.Count>0;
        public int GenerationCount => history?.Count??0;
        public int PublishedCount => history?.PublishedCount??0;
        public RenderTexture LatestDepth => history?.LatestDepth;
        public bool CameraSupported {get;private set;}
        internal bool Prepare(PixelCamera surface,Camera camera,PixelAnimationClock clock)
        {
            var p=surface.Frame.GPUProjection;
            CameraSupported=camera.orthographic&&surface.Frame.PixelWorldSize.x>0&&
                Mathf.Abs(p.m01)+Mathf.Abs(p.m10)+Mathf.Abs(p.m02)+Mathf.Abs(p.m12)+Mathf.Abs(p.m20)+Mathf.Abs(p.m21)<1e-6f;
            if(!isActiveAndEnabled||(!Application.isPlaying&&!previewInEditMode)||!CameraSupported||lifetimeFrames<=0||strength<=0)
            {ResetHistory();return false;}
            if(history==null)history=new PixelTrailHistory();
            history.Prepare(surface,this,clock);return true;
        }
        public void ResetHistory(){history?.Dispose();history=null;}
        internal void SaveScene(CommandBuffer cmd,PixelCamera surface){history.SaveScene(cmd,surface);}
        internal void SaveOutput(CommandBuffer cmd,PixelCamera surface){history.SaveOutput(cmd,surface);}
        internal void RecordResolve(CommandBuffer cmd,PixelCamera surface,Color background){history.Resolve(cmd,surface,this,background);}
        internal void ProtectBody(CommandBuffer cmd,PixelCamera surface){history.Protect(cmd,surface);}
        internal void RecordDebug(CommandBuffer cmd,PixelCamera surface){history?.DebugView(cmd,surface);}
        void OnDisable(){ResetHistory();}
    }
}
