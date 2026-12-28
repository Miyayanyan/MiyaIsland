namespace System.Runtime.CompilerServices { internal static class IsExternalInit {} }
// Only the members referenced by GlassPalette.Resolve. No access to the app's settings store.
namespace MiyaIsland.Models
{
    public sealed class AppearanceSettings
    {
        public string GlassPreset => "Midnight";
        public double? GlassOpacity => null;
        public string? CustomTint => null;
    }
}
