// Adapted from Lucent Obsidian glass.wgsl, MIT. See THIRD-PARTY/Lucent.txt.
// The precomputed quadrant keeps this within WPF's software ps_2_0 budget.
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
    float2 b = (Optics.w * (1 - curve.b)) * Canvas.zw;
    float2 c = float2(b.x,-b.y);
    float3 diffuse = tex2D(Backdrop,coord+b).rgb + tex2D(Backdrop,coord-b).rgb
                   + tex2D(Backdrop,coord+c).rgb + tex2D(Backdrop,coord-c).rgb;
    float2 prism = bend * (1.75 * Material.y * Canvas.zw);
    float3 color = tex2D(Backdrop,coord).rgb * .44 + diffuse * .14;
    color.rb += (tex2D(Backdrop,coord+prism).rb - tex2D(Backdrop,coord-prism).rb) * float2(.3,-.3) * Material.y;
    float light = (.026 * curve.b - .009 * bend.y) * Material.z + .06 * focus;
    color = lerp(dot(color, float3(.299,.587,.114)), color, Material.w);
    // The GDI desktop is always opaque Bgr32. WPF clips the final shape.
    return float4(saturate(color + light), 1);
}
