using MiyaIsland.Models;

namespace MiyaIsland.Services;

// CurrentTranslation 带默认值，旧的三参数构造和相等比较都不变。
public readonly record struct LyricPosition(string Previous, string Current, string Next, string CurrentTranslation = "");

public static class LyricCursor
{
    public static LyricPosition Locate(IReadOnlyList<LyricLine> lines, TimeSpan position)
    {
        if (lines.Count == 0) return new("", "♪", "");
        var index = -1;
        for (var i = 0; i < lines.Count && lines[i].Time <= position; i++) index = i;
        return index < 0 ? new("", "♪", lines[0].Text) :
            new(index > 0 ? lines[index - 1].Text : "", lines[index].Text, index + 1 < lines.Count ? lines[index + 1].Text : "",
                lines[index].Translation ?? "");
    }
}
