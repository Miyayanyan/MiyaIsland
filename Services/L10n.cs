namespace MiyaIsland.Services;

/// <summary>
/// Lightweight built-in Chinese / English localization helper.
/// Zero external dependencies or satellite resource DLLs; switches live across all windows.
/// </summary>
public static class L10n
{
    public const string ZhCn = "zh-CN";
    public const string EnUs = "en-US";

    public static readonly string[] LanguageKeys = [ZhCn, EnUs];
    public static readonly string[] LanguageLabels = ["简体中文", "English"];

    public static string Current { get; private set; } = ZhCn;
    public static bool IsEnglish => Current == EnUs;

    public static event Action? Changed;

    public static string Normalize(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return ZhCn;
        var trimmed = language!.Trim();
        if (trimmed.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            return EnUs;
        return ZhCn;
    }

    public static int LanguageIndex(string? language) => Normalize(language) == EnUs ? 1 : 0;

    public static bool Apply(string? language)
    {
        var next = Normalize(language);
        if (Current == next) return false;
        Current = next;
        Changed?.Invoke();
        return true;
    }

    public static string T(string zh, string en) => IsEnglish ? en : zh;
}
