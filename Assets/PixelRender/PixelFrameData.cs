using UnityEngine;

namespace TA.PixelRender
{
    // One immutable matrix snapshot per capture, shared by all downstream passes.
    public readonly struct PixelFrameData
    {
        public Matrix4x4 View { get; }
        public Matrix4x4 InverseView { get; }
        public Matrix4x4 GPUProjection { get; }
        public Matrix4x4 InverseGPUProjection { get; }
        public Matrix4x4 ViewProjection { get; }
        public Vector2 PixelWorldSize { get; }
        public Vector2 ViewSnapOffset { get; }
        public bool CameraSnapped { get; }

        public PixelFrameData(Camera camera,int width,int height,bool snap,Vector2 projectionScale=default)
        {
            var projection=camera.projectionMatrix;
            if(projectionScale.x>0&&projectionScale.y>0)
                for(int j=0;j<4;j++){projection[0,j]*=projectionScale.x;projection[1,j]*=projectionScale.y;}
            var view=camera.worldToCameraMatrix;
            var pixelSize=camera.orthographic
                ? new Vector2(2f/(Mathf.Abs(projection.m00)*Mathf.Max(1,width)),2f/(Mathf.Abs(projection.m11)*Mathf.Max(1,height)))
                : Vector2.zero;
            // Custom oblique/sheared projections need a separate lattice definition.
            bool snapped=snap && camera.orthographic && pixelSize.x>0 && pixelSize.y>0 &&
                float.IsFinite(pixelSize.x) && float.IsFinite(pixelSize.y) &&
                Mathf.Abs(projection.m01)<1e-6f && Mathf.Abs(projection.m10)<1e-6f &&
                Mathf.Abs(projection.m02)<1e-6f && Mathf.Abs(projection.m12)<1e-6f &&
                Mathf.Abs(projection.m20)<1e-6f && Mathf.Abs(projection.m21)<1e-6f;
            var offset=Vector2.zero;
            if(snapped)
            {
                float x=Mathf.Round(view.m03/pixelSize.x)*pixelSize.x;
                float y=Mathf.Round(view.m13/pixelSize.y)*pixelSize.y;
                offset=new Vector2(x-view.m03,y-view.m13);view.m03=x;view.m13=y;
            }
            PixelWorldSize=pixelSize;CameraSnapped=snapped;ViewSnapOffset=offset;
            View=view;InverseView=view.inverse;
            var gpuProjection=GL.GetGPUProjectionMatrix(projection,true);
            GPUProjection=gpuProjection;
            InverseGPUProjection=gpuProjection.inverse;
            ViewProjection=gpuProjection*view;
        }
    }
}
