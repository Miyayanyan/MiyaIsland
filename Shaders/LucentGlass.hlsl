// Adapted from Lucent Obsidian glass.wgsl, MIT, see THIRD-PARTY/Lucent.txt.
// Two samplers and a single ps_2_0 pass so WPF can also render entirely in software.
sampler2D Backdrop : register(s0);
sampler2D Profile : register(s1);
float4 Canvas : register(c0);
float4 Lens : register(c1);
float4 Optics : register(c2);
float4 Pointer : register(c3);

float4 main(float2 uv : TEXCOORD0) : COLOR
{
    float2 position = uv * Canvas.xy;
    float2 p = position - Lens.xy;
    float2 profile = tex2D(Profile, float2(uv.x, .5)).rg;
    // Profile.r encodes displacement in 1/8 DIP, Profile.g its derivative.
    float2 lift = profile * float2(31.875, 1.9921875) - float2(16, 1);
    float2 q = abs(p) - Lens.zw;
    q.y = max(p.y - Lens.w, -p.y - Lens.w - lift.x);
    q = max(q + Optics.x, 0);
    float inv = rsqrt(max(dot(q,q), .00001));
    float2 n = (p < 0 ? -q : q) * inv;
    n.x += min(n.y, 0) * lift.y;

    // Circular meniscus, approximating the original 1.85 exponent with a square.
    float d = dot(q,q) * inv - Optics.x;
    float s = saturate(1 + d * Optics.y);
    float rim = 1 - sqrt(saturate(1 - s*s));
    float2 delta = position - Pointer.xy;
    float focus = saturate(1 - dot(delta, delta) * .00046) * Pointer.z;
    float2 shift = n * (Optics.z * rim * rim) + delta * (.12 * focus);
    float2 coord = uv - shift * Canvas.zw;

    // Blur in the body, clear dispersive bevel at the outside.
    float2 b = (Optics.w * (1 - rim)) * Canvas.zw;
    float2 c = float2(b.x, -b.y);
    float3 diffuse = (tex2D(Backdrop, coord+b).rgb + tex2D(Backdrop, coord-b).rgb
                   + tex2D(Backdrop, coord+c).rgb + tex2D(Backdrop, coord-c).rgb) * .25;
    float2 prism = n * (1.35 * saturate(1 + d * .32)) * Canvas.zw;
    float4 middle = tex2D(Backdrop, coord);
    float3 crystal = float3(tex2D(Backdrop, coord+prism).r, middle.g, tex2D(Backdrop, coord-prism).b);
    float3 color = lerp(diffuse, crystal, .35 + .65 * rim);
    float light = (.068 - .049 * n.y) * rim + .06 * focus;
    return float4(saturate(color + light) * middle.a, middle.a);
}
