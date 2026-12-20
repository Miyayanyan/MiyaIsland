// Adapted from Lucent Obsidian glass.wgsl, MIT. See THIRD-PARTY/Lucent.txt.
// Rim light follows the optical model of Liquid Glass Engineering
// (spec/OPTICS.md), MIT. See THIRD-PARTY/LiquidGlassEngineering.txt: a clear
// centre, refraction concentrated in an edge bevel, a thin specular line
// along the top and bottom, a soft diffuse glow just inside it, and dark
// shade on the left and right sides. The backdrop arrives already frosted by
// a real CPU blur (BackdropCapture), so the old four diffuse taps are gone;
// that is what pays for the rim terms inside WPF's software ps_2_0 budget.
// The precomputed quadrant keeps the geometry in a texture, not in math.
sampler2D Backdrop : register(s0);
sampler2D Profile : register(s1);
sampler2D Meniscus : register(s2);
float4 Canvas : register(c0);
float4 Lens : register(c1);
float4 Optics : register(c2);
float4 Pointer : register(c3);
float4 Quadrant : register(c4);
float4 Material : register(c5); // refraction, dispersion, highlight, saturation (1 = default)

float4 main(float2 uv : TEXCOORD0) : COLOR
{
    float2 position = uv * Canvas.xy;
    float2 p = position - Lens.xy;
    float2 lift = tex2D(Profile, float2(uv.x,.5)).rg * float2(31.875,1.9921875) - float2(16,1);
    float2 q = float2(abs(p.x), max(p.y, -p.y - lift.x)) + Quadrant.xy;
    float3 curve = tex2D(Meniscus, saturate(q * Quadrant.z)).rgb;
    float2 bend = p < 0 ? -curve.rg : curve.rg;
    bend.x += min(bend.y, 0) * lift.y;

    float2 delta = position - Pointer.xy;
    float focus = saturate(1 - dot(delta,delta) * .00046) * Pointer.z;
    float2 coord = uv - (bend * Optics.z * Material.x + delta * (.12 * focus)) * Canvas.zw;
    float2 prism = bend * (1.75 * Material.y * Canvas.zw);
    float3 color = tex2D(Backdrop,coord).rgb;
    color.rb += (tex2D(Backdrop,coord+prism).rb - tex2D(Backdrop,coord-prism).rb) * float2(.3,-.3);
    // curve.b is the bevel field: 0 across the clear centre, 1 at the edge.
    // rim tightens it for the diffuse glow and shade; spec keeps only the
    // outermost sliver for the specular line. bend doubles as the outward
    // normal: |bend.y| picks top/bottom, |bend.x| the shaded sides. The
    // contrast term is bevel-gated too, so the centre stays the untouched
    // frosted backdrop while the rim does not wash out to grey.
    float rim = curve.b * curve.b;
    float2 dir = abs(bend);
    color += (color - .5) * (.08 * rim);
    float light = ((.018 + .025 * dir.y - .030 * dir.x) * rim
                 + (.12 * dir.y - .10 * dir.x) * saturate(curve.b * 3 - 2)) * Material.z
                + .06 * focus;
    // The GDI desktop is always opaque Bgr32. WPF clips the final shape.
    return float4(saturate(color + light), 1);
}
