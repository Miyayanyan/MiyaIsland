using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;

namespace MiyaIsland.Services;

internal sealed class LiquidGlassEffect : ShaderEffect
{
    private static readonly Lazy<PixelShader> Shader = new(() => CompileShader("LiquidGlass"));
    private static readonly Lazy<PixelShader> Lucent = new(() => CompileShader("LucentGlass"));
    private static readonly DependencyProperty ProfileProperty =
        RegisterPixelShaderSamplerProperty("Profile", typeof(LiquidGlassEffect), 1, SamplingMode.Bilinear);
    private static readonly DependencyProperty MeniscusProperty =
        RegisterPixelShaderSamplerProperty("Meniscus", typeof(LiquidGlassEffect), 2, SamplingMode.Bilinear);
    public bool IsLucent { get; }

    private static readonly DependencyProperty InputProperty =
        RegisterPixelShaderSamplerProperty("Input", typeof(LiquidGlassEffect), 0, SamplingMode.Bilinear);
    private static readonly DependencyProperty CanvasProperty = RegisterConstant("Canvas", 0);
    private static readonly DependencyProperty LensProperty = RegisterConstant("Lens", 1);
    private static readonly DependencyProperty OpticsProperty = RegisterConstant("Optics", 2);
    private static readonly DependencyProperty PointerProperty = RegisterConstant("Pointer", 3);
    private static readonly DependencyProperty AspectProperty = RegisterConstant("Aspect", 4);
    private static readonly DependencyProperty MaterialProperty = RegisterConstant("Material", 5);

    public LiquidGlassEffect() : this(false) { }

    public LiquidGlassEffect(bool lucent, Brush? profile = null)
    {
        IsLucent = lucent;
        PixelShader = lucent ? Lucent.Value : Shader.Value;
        if (lucent)
        {
            SetValue(ProfileProperty, profile ?? LucentProfile.FlatBrush());
            UpdateShaderValue(ProfileProperty);
            SetValue(MeniscusProperty, LucentProfile.Meniscus.Value);
            UpdateShaderValue(MeniscusProperty);
        }
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(CanvasProperty);
        UpdateShaderValue(LensProperty);
        UpdateShaderValue(OpticsProperty);
        UpdateShaderValue(PointerProperty);
        UpdateShaderValue(AspectProperty);
        SetMaterial(100, 100, 100, 100);
    }

    private static DependencyProperty RegisterConstant(string name, int index) =>
        DependencyProperty.Register(name, typeof(Point4D), typeof(LiquidGlassEffect),
            new UIPropertyMetadata(new Point4D(), PixelShaderConstantCallback(index)));

    public void SetLens(Size canvas, Rect lens, double radius, double blurStrength, double motion)
    {
        var halfWidth = lens.Width / 2;
        var halfHeight = lens.Height / 2;
        radius = DesktopCompat.Clamp(radius, 0, Math.Min(halfWidth, halfHeight));
        var rimWidth = DesktopCompat.Clamp(lens.Height * 0.25, 6, 22);
        if (IsLucent) rimWidth = Math.Max(1, Math.Min(radius, DesktopCompat.Clamp(lens.Height * .45, 8, 26)));
        var blur = DesktopCompat.Clamp(lens.Height * 0.04, 1.5, 9) * GlassPalette.BlurFactor(blurStrength);
        SetValue(CanvasProperty, new Point4D(canvas.Width, canvas.Height, 1 / canvas.Width, 1 / canvas.Height));
        SetValue(LensProperty, new Point4D(lens.X + halfWidth, lens.Y + halfHeight, halfWidth, halfHeight));
        SetValue(OpticsProperty, new Point4D(radius, 1 / rimWidth, rimWidth * (IsLucent ? .90 + .18 * motion : .82 + .32 * motion), blur));
        SetValue(AspectProperty, IsLucent
            ? new Point4D(radius - halfWidth, radius - halfHeight, 1 / Math.Max(1, radius), 0)
            : new Point4D(1 / halfWidth, 1 / halfHeight, 0, 0));
    }

    // Percent sliders; 100/100/100/100 is the pre-editor fixed material.
    public void SetMaterial(double refraction, double dispersion, double highlight, double saturation) =>
        SetValue(MaterialProperty, new Point4D(
            DesktopCompat.Clamp(refraction, 0, 200) / 100,
            DesktopCompat.Clamp(dispersion, 0, 200) / 100,
            DesktopCompat.Clamp(highlight, 0, 200) / 100,
            DesktopCompat.Clamp(saturation, 0, 200) / 100));

    public void SetPointer(Point point, double intensity) =>
        SetValue(PointerProperty, new Point4D(point.X, point.Y, intensity, 0));

    private static PixelShader CompileShader(string name)
    {
        // ps_2_0 also works on software-rendered WPF surfaces, including RenderTargetBitmap.
        using var source = typeof(LiquidGlassEffect).Assembly.GetManifestResourceStream($"MiyaIsland.Shaders.{name}.hlsl")
            ?? throw new InvalidOperationException("Liquid Glass shader resource is missing.");
        using var sourceBytes = new MemoryStream();
        source.CopyTo(sourceBytes);
        var bytes = sourceBytes.ToArray();
        var result = D3DCompile(bytes, (nuint)bytes.Length, $"{name}.hlsl", IntPtr.Zero, IntPtr.Zero,
            "main", "ps_2_0", 1u << 15, 0, out var code, out var messages);
        try
        {
            if (result < 0)
            {
                var details = messages == IntPtr.Zero ? null : Marshal.PtrToStringAnsi(BlobMethod(messages, 3));
                throw new InvalidOperationException(details ?? "Windows could not compile the Liquid Glass shader.",
                    Marshal.GetExceptionForHR(result));
            }

            var bytecode = new byte[BlobMethod(code, 4).ToInt32()];
            Marshal.Copy(BlobMethod(code, 3), bytecode, 0, bytecode.Length);
            using var stream = new MemoryStream(bytecode, writable: false);
            var shader = new PixelShader();
            shader.SetStreamSource(stream);
            shader.Freeze();
            return shader;
        }
        finally
        {
            if (messages != IntPtr.Zero) Marshal.Release(messages);
            if (code != IntPtr.Zero) Marshal.Release(code);
        }
    }

    // ID3DBlob inherits IUnknown. Slots 3 and 4 return its buffer and size.
    private static IntPtr BlobMethod(IntPtr blob, int slot)
    {
        var method = Marshal.ReadIntPtr(Marshal.ReadIntPtr(blob), slot * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<ReadBlob>(method)(blob);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr ReadBlob(IntPtr blob);

    [DllImport("d3dcompiler_47.dll", ExactSpelling = true, CharSet = CharSet.Ansi)]
    private static extern int D3DCompile(byte[] source, nuint sourceSize, string sourceName, IntPtr defines,
        IntPtr include, string entryPoint, string target, uint flags, uint effectFlags,
        out IntPtr code, out IntPtr messages);
}
