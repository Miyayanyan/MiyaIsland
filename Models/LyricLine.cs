namespace MiyaIsland.Models;

/// <summary>一句同步歌词；Translation 只在双语 LRC / 网易云 tlyric 提供译文时非空。</summary>
public sealed record LyricLine(TimeSpan Time, string Text, string? Translation = null);
