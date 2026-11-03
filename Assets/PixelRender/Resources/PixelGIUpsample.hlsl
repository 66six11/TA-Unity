// Four-tap joint bilateral reconstruction of low-resolution GI, guided by full information buffers.
float2 GIInformationUV(float2 uv) { return (floor(uv*_InformationSize.xy)+.5)*_InformationSize.zw; }
float3 PixelGIReconstruct(sampler2D gi,float2 uv,float4 size,float sigma)
{
    float2 centerUV=GIInformationUV(uv);
    float4 center=tex2Dlod(_DepthBuffer,float4(centerUV,0,0));
    if(center.a<.5)return 0;
    float3 n=normalize(tex2Dlod(_NormalBuffer,float4(centerUV,0,0)).xyz);
    float2 coord=uv*size.xy-.5,base=floor(coord),f=frac(coord);
    float3 sum=0;float weight=0;
    [unroll]for(int y=0;y<2;y++)[unroll]for(int x=0;x<2;x++)
    {
        float2 sample=(base+float2(x,y)+.5)*size.zw;
        if(any(sample<0)||any(sample>=1))continue;
        float2 info=GIInformationUV(sample);
        float4 depth=tex2Dlod(_DepthBuffer,float4(info,0,0));
        if(depth.a<.5)continue;
        float3 normal=normalize(tex2Dlod(_NormalBuffer,float4(info,0,0)).xyz);
        float agreement=dot(n,normal),gap=abs(center.r-depth.r);
        if(agreement<.85 || gap>3*sigma)continue;
        float w=(x==0?1-f.x:f.x)*(y==0?1-f.y:f.y)*pow(saturate(agreement),32)*exp(-gap/sigma);
        sum+=tex2Dlod(gi,float4(sample,0,0)).rgb*w;weight+=w;
    }
    // Zero is safer than borrowing another surface when no matching GI sample exists.
    return weight>1e-6 ? sum/weight : 0;
}
