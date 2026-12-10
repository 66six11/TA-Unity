Shader "Hidden/TA/PixelTrailResolve"
{
    SubShader
    {
        HLSLINCLUDE
        #include "UnityCG.cginc"
        sampler2D _TrailBaseDepth,_TrailBaseAlbedo,_TrailResolvedDepth;
        float4 _TrailInfo,_TrailOutput;
        int _TrailScale,_TrailCacheScale;
        float2 Center(float2 uv){return (floor(uv*_TrailOutput.xy)*_TrailScale+floor(_TrailScale*.5)+.5)*_TrailInfo.zw;}
        bool Inside(float2 uv){return all(uv>=0)&&all(uv<1);}
        bool Actor(float4 d){return d.a>.5&&d.b>.5;}
        ENDHLSL
        Pass
        {
            Name "ResolveCachedAttributes"
            ZTest Always ZWrite Off Cull Off
            HLSLPROGRAM
            #pragma target 4.0
            #pragma require mrt8
            #pragma vertex Vert
            #pragma fragment Frag
            sampler2D _TrailCurrentAlbedo,_TrailCurrentNormal,_TrailCurrentDepth,_TrailCurrentEmission,_TrailCurrentBakedGI;
            sampler2D _TrailCacheAlbedo,_TrailCacheNormal,_TrailCacheDepth,_TrailCacheEmission,_TrailCacheBakedGI;
            float4 _TrailOffset,_TrailCacheSize,_TrailBackground,_TrailGenerationAge;
            float _TrailStrength,_TrailTolerance;
            int _TrailLevels,_TrailBoundary;
            struct Varying{float4 position:SV_POSITION;};
            Varying Vert(float3 p:POSITION){Varying o;o.position=float4(p,1);return o;}
            struct Buffers{float4 albedo:SV_Target0;float4 normal:SV_Target1;float4 depth:SV_Target2;float4 emission:SV_Target3;float4 bakedGI:SV_Target4;};
            Buffers Frag(Varying input)
            {
                float2 uv=input.position.xy*_TrailInfo.zw;
                Buffers o;o.albedo=tex2Dlod(_TrailCurrentAlbedo,float4(uv,0,0));o.normal=tex2Dlod(_TrailCurrentNormal,float4(uv,0,0));
                o.depth=tex2Dlod(_TrailCurrentDepth,float4(uv,0,0));o.emission=tex2Dlod(_TrailCurrentEmission,float4(uv,0,0));
                o.bakedGI=tex2Dlod(_TrailCurrentBakedGI,float4(uv,0,0));
                // Map information samples to the selected history grid. Full-resolution
                // mode preserves independent depths; output mode repeats the selected sample.
                float2 pixel=floor(input.position.xy*_TrailCacheScale/_TrailScale),cachePixel=pixel-_TrailOffset.xy+_TrailOffset.w;
                float2 cacheUV=(cachePixel+.5)*_TrailCacheSize.zw;
                if(!Inside(cacheUV))return o;
                float4 candidate=tex2Dlod(_TrailCacheDepth,float4(cacheUV,0,0));
                if(!Actor(candidate))return o;
                candidate.r+=_TrailOffset.z;if(candidate.r<=0)return o;
                float4 center=tex2Dlod(_TrailBaseDepth,float4(Center(uv),0,0));
                float4 base=tex2Dlod(_TrailBaseDepth,float4(uv,0,0));
                // Actual displayed body pixels win. No any-sample block expansion.
                if(Actor(center)||Actor(base))return o;
                if(base.a>.5&&base.r<candidate.r-_TrailTolerance)return o;
                if(_TrailBoundary>0)
                {
                    bool boundary=false;
                    [loop]for(int r=1;r<=_TrailBoundary*_TrailCacheScale;r++)[unroll]for(int k=0;k<4;k++)
                    {
                        float2 direction=k==0?float2(1,0):k==1?float2(-1,0):k==2?float2(0,1):float2(0,-1);
                        float2 neighbor=cacheUV+direction*r*_TrailCacheSize.zw;
                        float4 d=Inside(neighbor)?tex2Dlod(_TrailCacheDepth,float4(neighbor,0,0)):0;
                        boundary=boundary||!Actor(d)||abs(d.b-candidate.b)>.25;
                    }
                    if(!boundary)return o;
                }
                float4 source=tex2Dlod(_TrailCacheAlbedo,float4(cacheUV,0,0));float4 emission=tex2Dlod(_TrailCacheEmission,float4(cacheUV,0,0));
                // Discrete temporal classes, not repeated transparent overlays. Newest class wins;
                // equal-class candidates are processed oldest-to-newest and replace the old colour.
                float age=(_TrailGenerationAge.x+1-saturate(emission.a))/max(1,_TrailGenerationAge.y);
                float band=min(_TrailLevels-1,floor(saturate(age)*_TrailLevels));
                float weight=(_TrailLevels-band)/(_TrailLevels+1.0)*_TrailStrength;
                bool accumulated=Actor(o.depth)&&!Actor(base);
                if(accumulated&&o.emission.a>weight+.00001)return o;
                float4 background=tex2Dlod(_TrailBaseAlbedo,float4(uv,0,0));
                o.albedo=float4(lerp(background.a>.5?background.rgb:_TrailBackground.rgb,source.rgb,weight),1);
                o.normal=tex2Dlod(_TrailCacheNormal,float4(cacheUV,0,0));o.depth=candidate;o.emission=float4(emission.rgb*weight,weight);
                o.bakedGI=tex2Dlod(_TrailCacheBakedGI,float4(cacheUV,0,0))*weight;return o;
            }
            ENDHLSL
        }
        Pass
        {
            Name "PreserveActualBodyOnly"
            ZTest Always ZWrite Off Cull Off
            HLSLPROGRAM
            #pragma target 4.0
            #pragma vertex vert_img
            #pragma fragment Frag
            sampler2D _TrailBaseline,_TrailFinal,_TrailNewLinks;
            float _TrailOutline;
            float2 Direction(int k){return k==0?float2(1,0):k==1?float2(-1,0):k==2?float2(0,1):float2(0,-1);}
            bool Residual(float2 uv)
            {
                if(!Inside(uv))return false;
                float2 center=Center(uv);return Actor(tex2Dlod(_TrailResolvedDepth,float4(center,0,0)))&&!Actor(tex2Dlod(_TrailBaseDepth,float4(center,0,0)));
            }
            float4 Frag(v2f_img i):SV_Target
            {
                bool body=Actor(tex2Dlod(_TrailBaseDepth,float4(Center(i.uv),0,0))),residual=Residual(i.uv);
                if(_TrailOutline>.5)
                {
                    float4 newLinks=tex2Dlod(_TrailNewLinks,float4(i.uv,0,0));
                    [unroll]for(int k=0;k<4;k++)
                    {
                        float2 neighbor=i.uv+Direction(k)*_TrailOutput.zw;
                        uint updated=(uint)round(newLinks[k]);
                        bool newInk=(updated&1)==0&&(updated&2)==0;
                        residual=residual||(newInk&&Residual(neighbor));
                    }
                }
                return body||!residual?tex2Dlod(_TrailBaseline,float4(i.uv,0,0)):tex2Dlod(_TrailFinal,float4(i.uv,0,0));
            }
            ENDHLSL
        }
        Pass
        {
            Name "TrailCoverage"
            ZTest Always ZWrite Off Cull Off
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment Frag
            float4 Frag(v2f_img i):SV_Target
            {
                float4 d=tex2Dlod(_TrailResolvedDepth,float4(Center(i.uv),0,0));bool residual=Actor(d)&&!Actor(tex2Dlod(_TrailBaseDepth,float4(Center(i.uv),0,0)));return float4(residual?float3(1,1,1):float3(0,0,0),1);
            }
            ENDHLSL
        }
    }
}
