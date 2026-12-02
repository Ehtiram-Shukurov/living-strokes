Shader "Custom/LivingStroke_GPU"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (1,1,1,1)
        _MotionTex ("Motion Texture (Float)", 2D) = "black" {}
        _Speed ("Playback Speed", Float) = 0.2
        // Loop position = _StartPhase + (time - _ClockStart) * _Speed, so a speed change does not jump.
        _ClockStart ("Playback Start Time", Float) = 0
        _StartPhase ("Playback Start Phase", Float) = 0
        // Stroke length in object units. Used to tilt each ring of the tube with the bend. 0 = rings only slide.
        _Length ("Stroke Length", Float) = 0
        // Travelling light: a point brightens when the part of the movement it is playing was fast.
        // Hand speed below _LightLow adds nothing, _LightLow + _LightRange is full light. 0 range = no light.
        _LightLow ("Light From Speed", Float) = 0
        _LightRange ("Light Speed Range", Float) = 0
        _WaveDensity ("Wave Density", Float) = 1.0
        _Amplitude ("Gesture Amplitude", Float) = 1.0
        // Delay shape along the stroke. 1 = linear. Above 1 = delay grows toward the end.
        _DelayPower ("Delay Power", Float) = 1.0
        // 0 = ends move at three quarters strength. 1 = both ends stay still. 2 = no envelope.
        // 3 = rope anchored at the stroke start. 4 = rope anchored at the stroke end.
        // 5 = rope on a closed shape (the join stays still, the opposite side moves fully).
        _EnvelopeMode ("Envelope Mode", Float) = 0.0
        // 0 = flat color. 1 = soft lighting with a highlight and an edge glow.
        _Lighting ("Lighting", Float) = 0.0
        // Pulse: the stroke stays in place and turns as one solid object. Rotations (quaternions) over one loop.
        _RotTex ("Rotation Texture (Float)", 2D) = "black" {}
        _RigidMode ("Rigid Mode", Float) = 0.0
        _Pivot ("Pivot (object space)", Vector) = (0,0,0,0)
        // 0 = every cycle identical. Small values (about 0.15) let size and timing drift slightly between cycles.
        _Variation ("Variation", Float) = 0.0
        // 1 = play the movement forward, then backward (keeps a straight sweep). 0 = loop.
        _PingPong ("Back and forth", Float) = 0.0
        // Shake: a recorded grab-and-shake. Displacement per stroke point (x) per frame (y).
        _ShakeTex ("Shake Texture (Float)", 2D) = "black" {}
        _ShakeMode ("Shake Mode", Float) = 0.0
        _ShakeNodes ("Shake Points", Float) = 32.0
        // Rope from the grab point (envelope modes 6 and 7): where along the stroke it was held (0 to 1).
        _GrabU ("Grab Position", Float) = 1.0
        // 1 = the end farthest from the grab point stays still (like a rope tied at the other end).
        _PinFar ("Pin Far End", Float) = 1.0
        // Follow-through (Rope with Lag, Swing or Settle): the whole motion baked per point (x) per moment (y), meters.
        _FollowTex ("Follow-through Texture (Float)", 2D) = "black" {}
        _FollowMode ("Follow-through", Float) = 0.0
        // Stretch (follow-through, open Rope only): baked into the texture; alpha says how much thinner the tube gets.
        _Stretch ("Stretch", Float) = 0.0
        // 1 = selected for a group (shown lighter).
        _Highlight ("Highlight", Float) = 0.0
        // Two colors: the stroke fades from _BaseColor at its start to _ColorEnd at its end when _Gradient is 1.
        _ColorEnd ("End Color", Color) = (1,1,1,1)
        _Gradient ("Two Colors", Float) = 0.0
        // Glow: a see-through shell around the stroke, brighter at its edges and where the travelling light is.
        _Shell ("Glow Shell", Float) = 0.0
        _ShellWidth ("Glow Width", Float) = 0.008
    }
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" }
        LOD 100

        HLSLINCLUDE
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS   : POSITION;
                float2 uv           : TEXCOORD0;
                float3 normalOS     : NORMAL;
                float3 fromCenter   : TEXCOORD1;   // offset from the centerline
                float3 tangentOS    : TEXCOORD2;   // centerline direction
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionHCS  : SV_POSITION;
                float2 uv           : TEXCOORD0;
                float3 normalWS     : TEXCOORD1;
                float3 positionWS   : TEXCOORD2;
                float glow          : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                float _Speed;
                float _ClockStart;
                float _StartPhase;
                float _Length;
                float _LightLow;
                float _LightRange;
                float _WaveDensity;
                float _Amplitude;
                float _DelayPower;
                float _EnvelopeMode;
                float _Lighting;
                float _RigidMode;
                float4 _Pivot;
                float _Variation;
                float _PingPong;
                float4 _MotionTex_TexelSize;
                float _ShakeMode;
                float _ShakeNodes;
                float _GrabU;
                float _PinFar;
                float _FollowMode;
                float _Stretch;
                float _Highlight;
                half4 _ColorEnd;
                float _Gradient;
                float _Shell;
                float _ShellWidth;
                float4 _FollowTex_TexelSize;
            CBUFFER_END

            TEXTURE2D(_MotionTex);
            SAMPLER(sampler_MotionTex);
            TEXTURE2D(_RotTex);
            SAMPLER(sampler_RotTex);
            TEXTURE2D(_ShakeTex);
            SAMPLER(sampler_ShakeTex);
            TEXTURE2D(_FollowTex);
            SAMPLER(sampler_FollowTex);

            float _LivingLight;   // global switch for all strokes
            float _HideGlow;      // global: 1 turns every glow shell off (menu)

            float3 RotateByQuat(float4 q, float3 v)
            {
                return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v);
            }

            // Position in the recording (0 to 1) for loop time x. Back and forth: 0 to 1 then 1 to 0,
            // sampled between the first and last texel so the turning points never blend start with end.
            float LoopCoord(float x)
            {
                float f = frac(x);
                if (_PingPong > 0.5)
                {
                    float s = 1.0 - abs(2.0 * f - 1.0);
                    float w = max(_MotionTex_TexelSize.z, 2.0);
                    return (s * (w - 1.0) + 0.5) / w;
                }
                return f;
            }

            // Follow-through: the baked displacement of the point at u at loop time x (meters, before variation).
            // Texel k of a row is the moment k / frames, so sample half a texel later to land on it.
            float3 FollowAt(float u, float x)
            {
                float points = max(_FollowTex_TexelSize.z, 2.0);
                float cu = (saturate(u) * (points - 1.0) + 0.5) / points;
                float cv = frac(x) + 0.5 * _FollowTex_TexelSize.y;
                return SAMPLE_TEXTURE2D_LOD(_FollowTex, sampler_FollowTex, float2(cu, cv), 0).xyz;
            }

            // How far the centerline point at u (0 to 1 along the stroke) is moved at this moment (Rope, Wave).
            // Also returns which moment of the recording this point is playing, and how strongly.
            float3 Displace(float u, float timeOffset, float amplitude, out float sampleTime, out float envelope)
            {
                sampleTime = timeOffset;
                envelope = 0.0;
                // Distance from the anchor. Mode 4 counts from the other end, mode 5 from the join of a closed shape.
                float ua;
                if (_EnvelopeMode > 6.5)
                {
                    // Closed shape held at _GrabU: distance around the loop, 1 on the opposite side.
                    float dd = abs(u - _GrabU);
                    ua = saturate(min(dd, 1.0 - dd) * 2.0);
                }
                else if (_EnvelopeMode > 5.5)
                {
                    // Open stroke held at _GrabU: distance to the grab point, 1 at the farther end.
                    ua = saturate(abs(u - _GrabU) / max(max(_GrabU, 1.0 - _GrabU), 0.0001));
                }
                else
                {
                    ua = _EnvelopeMode > 4.5 ? 1.0 - abs(2.0 * u - 1.0) : (_EnvelopeMode > 3.5 ? 1.0 - u : u);
                }
                float3 result;
                if (_FollowMode > 0.5)
                {
                    envelope = ua;
                    result = FollowAt(u, timeOffset) * (amplitude / max(_Amplitude, 0.00001));
                }
                else
                {
                float delay = pow(max(ua, 0.00001), _DelayPower) * _WaveDensity;
                sampleTime = timeOffset - delay;
                float samplePoint = LoopCoord(sampleTime);

                float4 rawOffset = SAMPLE_TEXTURE2D_LOD(_MotionTex, sampler_MotionTex, float2(samplePoint, 0.5), 0);

                float envelopeHalf = 0.75 + sin(u * 3.14159) * 0.25;
                float envelopeAnchored = sin(u * 3.14159);
                // Rope (3, 4, 5): zero at the anchor, growing to full at the free end.
                envelope = _EnvelopeMode > 5.5 ? (_PinFar > 0.5 ? 1.0 - ua : 1.0)
                               : (_EnvelopeMode > 2.5 ? ua : (_EnvelopeMode > 1.5 ? 1.0 : (_EnvelopeMode > 0.5 ? envelopeAnchored : envelopeHalf)));

                result = rawOffset.xyz * envelope * amplitude;
                }
                return result;
            }

            // 0 to 1: how fast the hand was at this moment of the recording, compared with the rest of it.
            float LightAt(float x)
            {
                if (_LivingLight < 0.5 || _LightRange <= 0.0) return 0.0;
                float3 now = SAMPLE_TEXTURE2D_LOD(_MotionTex, sampler_MotionTex, float2(LoopCoord(x), 0.5), 0).xyz;
                float3 before = SAMPLE_TEXTURE2D_LOD(_MotionTex, sampler_MotionTex, float2(LoopCoord(x - 0.03), 0.5), 0).xyz;
                return saturate((length(now - before) / 0.03 - _LightLow) / _LightRange);
            }

            // Follow-through light: how fast this point itself moves now, compared with the free end over the loop.
            float FollowLight(float u, float x, float ua)
            {
                if (_LivingLight < 0.5 || _LightRange <= 0.0) return 0.0;
                float speed = length(FollowAt(u, x) - FollowAt(u, x - 0.03)) / 0.03;
                return saturate((speed - _LightLow * ua) / _LightRange);
            }

            // Stretch: how much longer this part of the stroke is right now (0 to 0.25), baked in the alpha channel.
            float StretchAt(float u, float x)
            {
                float points = max(_FollowTex_TexelSize.z, 2.0);
                float cu = (saturate(u) * (points - 1.0) + 0.5) / points;
                float cv = frac(x) + 0.5 * _FollowTex_TexelSize.y;
                return SAMPLE_TEXTURE2D_LOD(_FollowTex, sampler_FollowTex, float2(cu, cv), 0).w;
            }

            // Rotates v by the rotation that has axis * sin = k and cos = c.
            float3 Tilt(float3 v, float3 k, float c)
            {
                return v * c + cross(k, v) + k * (dot(k, v) / (1.0 + c));
            }

            // The moving stroke: where this vertex is now, its normal, and how much travelling light it has.
            void Deform(Attributes IN, out float3 animatedPos, out float3 normalOS, out float glow)
            {
                float timeOffset = _StartPhase + (_Time.y - _ClockStart) * _Speed;
                // Slight drift between cycles so the loop does not look like a recording on repeat.
                float vary = 1.0 + _Variation * sin(timeOffset * 6.2831853 * 0.37 + 1.3);
                timeOffset += _Variation * 0.04 * sin(timeOffset * 6.2831853 * 0.23);
                animatedPos = IN.positionOS.xyz;
                normalOS = IN.normalOS;
                glow = 0.0;

                if (_ShakeMode > 0.5)
                {
                    // Grab and shake: look up this point's recorded displacement for the current moment of the loop.
                    float nodes = max(_ShakeNodes, 2.0);
                    float cu = (saturate(IN.uv.x) * (nodes - 1.0) + 0.5) / nodes;
                    float3 d = SAMPLE_TEXTURE2D_LOD(_ShakeTex, sampler_ShakeTex, float2(cu, frac(timeOffset)), 0).xyz;
                    animatedPos = IN.positionOS.xyz + d * vary;
                }
                else if (_RigidMode > 0.5)
                {
                    // Pulse: turn the whole stroke around its own center. A zero quaternion (no texture) means no rotation.
                    float4 q = SAMPLE_TEXTURE2D_LOD(_RotTex, sampler_RotTex, float2(LoopCoord(timeOffset), 0.5), 0);
                    float len = length(q);
                    q = len > 0.00001 ? q / len : float4(0, 0, 0, 1);
                    q = normalize(lerp(float4(0, 0, 0, 1), q, vary));
                    animatedPos = RotateByQuat(q, IN.positionOS.xyz - _Pivot.xyz) + _Pivot.xyz;
                    normalOS = RotateByQuat(q, normalOS);
                    glow = LightAt(timeOffset);   // the whole stroke turns at once, so it lights at once
                }
                else if (_Amplitude > 0.0)
                {
                    float u = IN.uv.x;
                    float amplitude = _Amplitude * vary;
                    float sampleTime, envelope, t0, e0, t1, e1;
                    float3 d = Displace(u, timeOffset, amplitude, sampleTime, envelope);
                    animatedPos = IN.positionOS.xyz + d;
                    glow = _FollowMode > 0.5 ? FollowLight(u, timeOffset, envelope) : LightAt(sampleTime) * saturate(envelope);

                    // Tilt the ring with the bend, so the tube stays round and the highlight follows it.
                    float3 T = IN.tangentOS;
                    float3 k = float3(0, 0, 0);
                    float c = 1.0;
                    if (_Length > 0.0 && dot(T, T) > 0.5)
                    {
                        float u0 = max(u - 0.02, 0.0);
                        float u1 = min(u + 0.02, 1.0);
                        float3 slope = (Displace(u1, timeOffset, amplitude, t1, e1) - Displace(u0, timeOffset, amplitude, t0, e0)) / ((u1 - u0) * _Length);
                        float along = dot(slope, T);
                        // Never let the new direction point backwards: the rotation would flip where the line folds.
                        float3 bent = normalize(T * max(1.0 + along, 0.25) + (slope - T * along));
                        k = cross(T, bent);
                        c = dot(T, bent);
                        animatedPos = IN.positionOS.xyz - IN.fromCenter + d + Tilt(IN.fromCenter, k, c);
                        normalOS = Tilt(normalOS, k, c);
                    }

                    // Stretch: the longer shape is already in the texture; keep the volume by making the tube thinner there.
                    if (_FollowMode > 0.5 && _Stretch > 0.0)
                    {
                        float e = StretchAt(u, timeOffset);
                        float3 center = IN.positionOS.xyz - IN.fromCenter + d;
                        animatedPos = center + (animatedPos - center) / sqrt(1.0 + e);
                    }
                }
                else
                {
                    animatedPos = IN.positionOS.xyz;   // still: drawn as it is, or already moved on the CPU
                }

            }

            half4 StrokeColor(float u)
            {
                return lerp(_BaseColor, _ColorEnd, saturate(u) * _Gradient);
            }

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_TRANSFER_INSTANCE_ID(IN, OUT);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                float3 animatedPos, normalOS;
                float glow;
                Deform(IN, animatedPos, normalOS, glow);
                OUT.positionHCS = TransformObjectToHClip(animatedPos);
                OUT.positionWS = TransformObjectToWorld(animatedPos);
                OUT.uv = IN.uv;
                OUT.glow = glow;
                OUT.normalWS = TransformObjectToWorldNormal(normalOS);
                return OUT;
            }

            // Glow shell: the same moving stroke, pushed out along its normals. Off = every vertex collapses to one point.
            Varyings vertShell(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_TRANSFER_INSTANCE_ID(IN, OUT);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);
                OUT.positionHCS = float4(0, 0, 0, 1);
                OUT.positionWS = float3(0, 0, 0);
                OUT.uv = IN.uv;
                OUT.glow = 0.0;
                OUT.normalWS = float3(0, 1, 0);
                if (_Shell > 0.5 && _HideGlow < 0.5)
                {
                    float3 animatedPos, normalOS;
                    float glow;
                    Deform(IN, animatedPos, normalOS, glow);
                    animatedPos += normalize(normalOS) * _ShellWidth * (1.0 + 1.5 * saturate(glow));
                    OUT.positionHCS = TransformObjectToHClip(animatedPos);
                    OUT.positionWS = TransformObjectToWorld(animatedPos);
                    OUT.glow = glow;
                    OUT.normalWS = TransformObjectToWorldNormal(normalOS);
                }
                return OUT;
            }

            half4 fragShell(Varyings IN) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                float3 n = normalize(IN.normalWS);
                float3 v = normalize(_WorldSpaceCameraPos.xyz - IN.positionWS);
                float rim = 1.0 - saturate(abs(dot(n, v)));
                // Brightest just outside the stroke, fading to nothing at the shell's own edge: a halo, not an outline.
                float strength = 2.2 * rim * (1.0 - rim) * (0.4 + 0.6 * saturate(IN.glow));
                half3 c = lerp(StrokeColor(IN.uv.x).rgb, half3(1, 1, 1), 0.3 * saturate(IN.glow)) * strength;
                return half4(c, 0);
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);
                half4 col = StrokeColor(IN.uv.x);
                if (_Lighting > 0.5)
                {
                    float3 n = normalize(IN.normalWS);
                    float3 l = normalize(_MainLightPosition.xyz);
                    float3 v = normalize(_WorldSpaceCameraPos.xyz - IN.positionWS);
                    // Soft wrap-around diffuse, so the dark side is never black.
                    float wrap = saturate(dot(n, l) * 0.5 + 0.5);
                    // Small highlight, like wet paint.
                    float3 h = normalize(l + v);
                    float spec = pow(saturate(dot(n, h)), 40.0) * 0.35;
                    // Edge glow, so strokes stand out against the room in passthrough.
                    float rim = pow(1.0 - saturate(abs(dot(n, v))), 3.0) * 0.45;
                    float3 c = col.rgb * (0.55 + 0.6 * wrap) + col.rgb * rim + spec;
                    col.rgb = (half3)c;
                }
                col.rgb = (half3)lerp(col.rgb, float3(1.0, 1.0, 1.0), 0.75 * saturate(IN.glow));
                col.rgb = (half3)lerp(col.rgb, float3(1.0, 1.0, 1.0), 0.45 * _Highlight);
                return col;
            }
        ENDHLSL

        Pass
        {
            Name "Body"
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            // Drawn after the body (URP draws SRPDefaultUnlit, then UniversalForward). Adds light, never hides anything.
            Name "Glow"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One
            ZWrite Off
            HLSLPROGRAM
            #pragma vertex vertShell
            #pragma fragment fragShell
            #pragma multi_compile_instancing
            ENDHLSL
        }
    }
}
