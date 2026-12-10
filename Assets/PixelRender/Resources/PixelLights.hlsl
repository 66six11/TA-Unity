#ifndef TA_PIXEL_LIGHTS_INCLUDED
#define TA_PIXEL_LIGHTS_INCLUDED
        float4 _LightPositions[16],_LightColors[16],_LightDirections[16],_LightSpots[16];
        float4 _LightMasks[16];
        int _LightCount;
        bool AffectsLayer(int lightIndex,uint layer)
        {
            uint mask=(uint)_LightMasks[lightIndex].x | ((uint)_LightMasks[lightIndex].y << 16);
            return (mask&layer)!=0;
        }
        void SampleLight(int j,float3 p,out float3 direction,out float attenuation)
        {
            direction=_LightDirections[j].xyz;
            attenuation=1;
            if(_LightPositions[j].w<=.5) return;
            float3 delta=_LightPositions[j].xyz-p;
            float d2=max(dot(delta,delta),.0001);
            direction=delta*rsqrt(d2);
            float fade=saturate(1-d2*_LightDirections[j].w);
            attenuation=fade*fade/max(1,d2);
            if(_LightSpots[j].z>.5)
                attenuation*=saturate((dot(direction,_LightDirections[j].xyz)-_LightSpots[j].x)*_LightSpots[j].y);
        }
#endif
