using System.Windows.Media;
using MiyaIsland.Models;

namespace MiyaIsland.Services;

internal static class UiFonts
{
    private const string Fallback = "Microsoft YaHei UI, Segoe UI";
    private static readonly FontFamily Embedded = new(
        new Uri("pack://application:,,,/"), "/MiyaIsland;component/Assets/Fonts/#Miya Round, " + Fallback);

    private static readonly Lazy<string[]> Available = new(() => [
        AppearanceSettings.BuiltInFont,
        .. Fonts.SystemFontFamilies.Select(font => font.Source).OrderBy(name => name)
    ]);

    public static string[] Choices => Available.Value;

    public static int ChoiceIndex(string? family) =>
        Math.Max(0, Array.FindIndex(Choices, name => string.Equals(name, family, StringComparison.OrdinalIgnoreCase)));

    public static FontFamily Resolve(string? family)
    {
        if (string.IsNullOrWhiteSpace(family) || family == AppearanceSettings.BuiltInFont) return Embedded;
        var index = ChoiceIndex(family);
        return index == 0 ? Embedded : new FontFamily(Choices[index] + ", " + Fallback);
    }
}
