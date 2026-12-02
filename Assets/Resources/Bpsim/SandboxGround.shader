Shader "Bpsim/SandboxGround"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _GroundTop ("Ground Top", Float) = -9.5
    }
    SubShader
    {
        Tags { "Queue"="Geometry" "RenderType"="Opaque" "CanUseSpriteAtlas"="False" }
        Cull Off
        ZWrite On

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            float _GroundTop;

            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 world : TEXCOORD0;
            };

            Varyings vert(float4 vertex : POSITION)
            {
                Varyings output;
                output.position = UnityObjectToClipPos(vertex);
                output.world = mul(unity_ObjectToWorld, vertex).xy;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float belowTop = _GroundTop - input.world.y;
                if (belowTop >= 0.14) return half4(0.49804, 0.49804, 0.49804, 1.0);

                float tile = abs(frac(input.world.x + 0.5) - 0.5);
                if (belowTop < 0.05 || tile >= 0.4) return half4(1, 1, 1, 1);

                return half4(0.89804, 0.89804, 0.89020, 1.0);
            }
            ENDCG
        }
    }
}
