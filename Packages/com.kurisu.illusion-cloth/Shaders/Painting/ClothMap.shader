Shader "Hidden/Illusion Cloth/Paint Map"
{
    SubShader
    {
        Pass
        {
            Cull Off
            ZWrite On
            ZTest LEqual
            Blend Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            struct Vertex
            {
                float3 view;
                uint color;
            };

            StructuredBuffer<Vertex> _Vertices;
            StructuredBuffer<uint> _Triangles;
            float4x4 _ClipFromView;
            float _WireWidth;

            struct Varyings
            {
                float4 position : SV_POSITION;
                float3 view : TEXCOORD0;
                float3 color : TEXCOORD1;
                float3 bary : TEXCOORD2;
            };

            Varyings Vert(uint id : SV_VertexID)
            {
                Vertex v = _Vertices[_Triangles[id]];
                Varyings o;
                // Picking uses forward +Z; Unity's orthographic matrix expects forward -Z.
                o.position = mul(_ClipFromView, float4(v.view.xy, -v.view.z, 1));
                o.view = v.view;
                o.color = float3(v.color & 255u, (v.color >> 8) & 255u, (v.color >> 16) & 255u) / 255.0;
                uint corner = id % 3;
                o.bary = float3(corner == 0, corner == 1, corner == 2);
                return o;
            }

            float4 Frag(Varyings i) : SV_Target
            {
                float3 n = normalize(cross(ddx(i.view), ddy(i.view)));
                if (n.z > 0) n = -n;
                float diffuse = saturate(dot(n, normalize(float3(-.4, .55, -.8))));
                float3 rgb = saturate(i.color);
                #ifndef UNITY_COLORSPACE_GAMMA
                    rgb = lerp(rgb / 12.92, pow((rgb + .055) / 1.055, 2.4), step(.04045, rgb));
                #endif
                rgb *= .76 + .28 * diffuse;
                if (_WireWidth > 0)
                {
                    float3 dx = ddx(i.bary), dy = ddy(i.bary);
                    float3 distances = i.bary * rsqrt(max(dx * dx + dy * dy, 1e-16));
                    float edge = min(distances.x, min(distances.y, distances.z));
                    rgb *= lerp(.47, 1, smoothstep(_WireWidth - .5, _WireWidth + .5, edge));
                }
                return float4(rgb, 1);
            }
            ENDHLSL
        }
    }
}
