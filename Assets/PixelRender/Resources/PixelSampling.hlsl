#ifndef TA_PIXEL_SAMPLING_INCLUDED
#define TA_PIXEL_SAMPLING_INCLUDED
// Output pixels own disjoint integer s*s blocks. Even s consistently chooses
// the upper-index central sample, matching floor(s/2) used by the AA seed.
float2 PixelBlockStart(float2 uv,float2 outputSize,int scale)
{
    return floor(uv*outputSize)*scale;
}
float2 PixelBlockCenterUV(float2 uv,float2 outputSize,float2 informationTexel,int scale)
{
    return (PixelBlockStart(uv,outputSize,scale)+floor(scale*.5)+.5)*informationTexel;
}
#endif
