using System.Windows.Controls;
using MiyaIsland.Services;
namespace MiyaIsland;
public partial class SettingsWindow
{
    partial void BuildLyricSettings(StackPanel panel)
    {
        Choice(panel, L10n.T("主歌词字号", "Lyric Font Size"),
            [L10n.T("小 16", "Small 16"), L10n.T("中 18", "Medium 18"), L10n.T("大 22", "Large 22")],
            _settings.LyricFontSize == 16 ? 0 : _settings.LyricFontSize == 22 ? 2 : 1,
            i => _settings.LyricFontSize = new[] { 16, 18, 22 }[i]);
        Toggle(panel, L10n.T("显示下一句", "Show Next Line"), _settings.LyricShowNext, v => _settings.LyricShowNext = v);
        Toggle(panel, L10n.T("显示歌词译文", "Show Translation"), _settings.LyricShowTranslation, v => _settings.LyricShowTranslation = v,
            L10n.T("双语 LRC 或网易云译文时，在当前句下面显示", "Shows translated lyrics below the current line when available"));
        Toggle(panel, L10n.T("显示时钟", "Show Clock"), _settings.LyricShowClock, v => _settings.LyricShowClock = v);
        Choice(panel, L10n.T("对齐", "Alignment"),
            [L10n.T("居中", "Center"), L10n.T("左对齐", "Left")],
            _settings.LyricAlignment == "Left" ? 1 : 0,
            i => _settings.LyricAlignment = i == 1 ? "Left" : "Center");
        Toggle(panel, L10n.T("显示专辑封面", "Show Album Cover"), _settings.LyricShowCover, v => _settings.LyricShowCover = v);
    }
}
