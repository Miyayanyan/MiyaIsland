using System.Security.Cryptography;

namespace MiyaIsland;

internal static class DesktopCompat
{
#if !NETFRAMEWORK
    [System.Runtime.Versioning.SupportedOSPlatformGuard("windows")]
#endif
    public static bool IsWindows => Environment.OSVersion.Platform == PlatformID.Win32NT;
    public static int Clamp(int n,int min,int max) => Math.Max(min,Math.Min(n,max));
    public static float Clamp(float n,float min,float max) => Math.Max(min,Math.Min(n,max));
    public static double Clamp(double n,double min,double max) => Math.Max(min,Math.Min(n,max));
    public static bool IsFinite(double n) => !double.IsInfinity(n) && !double.IsNaN(n);
    public static bool IsAsciiLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';
    public static string Hash(byte[] data)
    {
        using var sha = SHA256.Create();
        return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "");
    }
#if NETFRAMEWORK
    public static bool Contains(this string text,string part,StringComparison comparison) =>
        text.IndexOf(part,comparison) >= 0;
    public static IEnumerable<T> TakeLast<T>(this IEnumerable<T> values,int count) =>
        values.Reverse().Take(count).Reverse();
    public static TValue GetValueOrDefault<TKey,TValue>(this Dictionary<TKey,TValue> data,TKey key,TValue fallback=default!) =>
        data.TryGetValue(key,out var v) ? v : fallback;
    public static void Deconstruct<TKey,TValue>(this KeyValuePair<TKey,TValue> kv,out TKey key,out TValue value)
    {
        key=kv.Key;
        value=kv.Value;
    }
#endif
}
