// Coordinates and optical distances are in unscaled WPF DIPs.
sampler2D Backdrop : register(s0);
float4 Canvas : register(c0);   // width, height, 1/width, 1/height
float4 Lens : register(c1);     // center X/Y, half-width/height
float4 Optics : register(c2);   // corner radius, 1/rim width, refraction depth, blur spread
float4 Pointer : register(c3);  // X/Y, intensity
float4 Aspect : register(c4);   // 1/half-width, 1/half-height

float4 main(float2 uv : TEXCOORD0) : COLOR
{
    float2 position = uv * Canvas.xy;
    float2 local = position - Lens.xy;
    float2 corner = abs(local) - Lens.zw + Optics.x;
    float distance = length(max(corner, 0.0)) + min(max(corner.x, corner.y), 0.0) - Optics.x;
    float rim = saturate(1.0 + distance * Optics.y);
    float2 radial = local * Aspect.xy;

    float2 fromPointer = position - Pointer.xy;
    float focus = saturate(1.0 - dot(fromPointer, fromPointer) * 0.00055) * Pointer.z;
    float2 bend = radial * (rim * rim * Optics.z) - fromPointer * (focus * 0.18);
    float2 sampleUv = uv - bend * Canvas.zw;
    float2 blur = Optics.w * Canvas.zw;
    float2 prism = bend * (0.22 * Canvas.zw);

    float4 center = tex2D(Backdrop, sampleUv);
    float3 nearRim = tex2D(Backdrop, sampleUv + blur + prism).rgb;
    float3 farRim = tex2D(Backdrop, sampleUv - blur - prism).rgb;
    float2 cross = float2(blur.x, -blur.y);
    float3 diffuse = tex2D(Backdrop, sampleUv + cross).rgb + tex2D(Backdrop, sampleUv - cross).rgb;

    // Opposite wavelengths lean towards opposite sides of the sampled backdrop.
    float3 color = center.rgb * 0.44 + (nearRim + farRim + diffuse) * 0.14;
    color.rb += (nearRim.rb - farRim.rb) * float2(0.12, -0.12) * rim;
    float light = rim * (0.018 + 0.032 * saturate(-radial.y)) + 0.06 * focus;
    return float4(saturate(color + light) * center.a, center.a);
}
