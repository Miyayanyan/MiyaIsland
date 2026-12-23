using System.Windows;
namespace MiyaIsland;
public partial class MainWindow
{
    private void UpdateAvatarGeometry()
    {
        IslandAvatar.Visibility=_appearance.AvatarEnabled?Visibility.Visible:Visibility.Collapsed;
        ReminderBell.Visibility=_appearance.AvatarEnabled?Visibility.Hidden:Visibility.Visible;
        GreetingWords.Margin = new Thickness(_appearance.AvatarEnabled ? 68 : 38,0,18,0);
        if(!_appearance.AvatarEnabled){CompactContent.Margin=new Thickness(_lastMediaPlaying?11:26,0,11,0);return;}
        bool orb = _compact && !_expanded && !_greetingVisible && _activeReminder is null && EffectiveRestStyle=="Orb";
        IslandAvatar.SetOrb(orb, _appearance);
        if (_greetingVisible)
        {
            IslandAvatar.Width = IslandAvatar.Height = 40;
            IslandAvatar.Margin = new Thickness(16, 16, 0, 0);
        }
        else if (_activeReminder is not null)
        {
            IslandAvatar.Width = IslandAvatar.Height = 34;
            IslandAvatar.Margin = new Thickness(16, 13, 0, 0);
        }
        else if (IsTopDocked)
        {
            // 吸顶模式：收起与展开保持完全一致的头像尺寸和左上坐标，消除展开/收起时的任何跳动。
            double restH = Services.TopDockPolicy.ClampHeight(_appearance.TopDockHeight);
            double avSize = Math.Min(22, Math.Max(16, restH - 10));
            double avTop = Math.Max(4, (restH - avSize) * 0.5);
            IslandAvatar.Width = IslandAvatar.Height = avSize;
            IslandAvatar.Margin = new Thickness(14, avTop, 0, 0);
        }
        else if (_compact && !_expanded)
        {
            IslandAvatar.Width = IslandAvatar.Height = 20;
            IslandAvatar.Margin = orb ? new Thickness(6) : new Thickness(5);
        }
        else
        {
            // 悬浮模式：收起（42px 高）与展开保持完全一致的 24px 尺寸与 (14, 9) 坐标，零跳动。
            IslandAvatar.Width = IslandAvatar.Height = 24;
            IslandAvatar.Margin = new Thickness(14, 9, 0, 0);
        }
        HeaderContent.Margin=new Thickness(0);
        CompactContent.Margin=new Thickness(31,0,11,0);
    }
}
