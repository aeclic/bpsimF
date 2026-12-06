Shader "Bpsim/TiledGrid"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _TileSize ("Tile Size", Float) = 1.0
        _TileOffset ("Tile Offset", Vector) = (0.5, 0.5, 0, 0)
    }

    SubShader
    {
        Tags
        {
            "Queue"="Transparent"
            "IgnoreProjector"="True"
            "RenderType"="Transparent"
            "PreviewType"="Plane"
            "CanUseSpriteAtlas"="False"
        }

        Cull Off
        Lighting Off
        ZWrite Off
        Blend One OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            fixed4 _Color;
            float _TileSize;
            float4 _TileOffset;

            struct AppData
            {
                float4 vertex : POSITION;
                fixed4 color : COLOR;
            };

            struct Varyings
            {
                float4 position : SV_POSITION;
                fixed4 color : COLOR;
                float2 worldPos : TEXCOORD0;
            };

            Varyings vert(AppData input)
            {
                Varyings output;
                output.position = UnityObjectToClipPos(input.vertex);
                output.color = input.color * _Color;
                output.worldPos = mul(unity_ObjectToWorld, input.vertex).xy;
                return output;
            }

            fixed4 frag(Varyings input) : SV_Target
            {
                float tileSize = max(_TileSize, 1e-4);
                float2 scaled = (input.worldPos + _TileOffset.xy) / tileSize;
                float2 uv = frac(scaled);
                fixed4 c = tex2Dgrad(_MainTex, uv, ddx(scaled), ddy(scaled)) * input.color;
                c.rgb *= c.a;
                return c;
            }
            ENDCG
        }
    }
}
