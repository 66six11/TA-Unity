using System;
using UnityEngine;

namespace TA.PixelRender
{
    // Only controls visual frame selection; simulation and rendering continue normally.
    [DisallowMultipleComponent, RequireComponent(typeof(PixelCamera))]
    public sealed class PixelAnimationClock : MonoBehaviour
    {
        [Range(1,60)] public int presentationRate=12;
        public bool previewInEditMode;
        public double SampleTimeOverride { get; set; }=double.NaN;
        public double SampleTime => double.IsNaN(SampleTimeOverride) ? Time.timeAsDouble : SampleTimeOverride;
        public bool IsRunning => (Application.isPlaying || previewInEditMode) && isActiveAndEnabled;
        public long FrameIndex => FrameAt(SampleTime);
        public long FrameAt(double time) => (long)Math.Floor(time*Mathf.Clamp(presentationRate,1,60));
        public double DisplayTime => (double)FrameIndex/Mathf.Clamp(presentationRate,1,60);
    }
}
