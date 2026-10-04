using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using MiyaIsland.Models;
namespace MiyaIsland;
public partial class FloatingLyricsWindow
{
    private readonly AppearanceSettings _preferences;
    private Popup? _morePopup;
    private BitmapSource? _cover;
    public event Action? PreferencesChanged;
    public void ApplyPreferences()
    {
        _expanded=_preferences.LyricShowNext;
        var size=_preferences.LyricFontSize is 16 or 18 or 22?_preferences.LyricFontSize:18;
        CurrentLyricText.FontSize=size+(_expanded?2:0);NextLyricText.FontSize=size-4;
        NextLyricText.Visibility=_expanded?Visibility.Visible:Visibility.Collapsed;
        ClockText.Visibility=_preferences.LyricShowClock?Visibility.Visible:Visibility.Hidden;
        CurrentLyricText.HorizontalAlignment=NextLyricText.HorizontalAlignment=HorizontalAlignment.Stretch;
        CurrentLyricText.TextAlignment=NextLyricText.TextAlignment=_preferences.LyricAlignment=="Left"?TextAlignment.Left:TextAlignment.Center;
        var height=_expanded?ExpandedHeight:CollapsedHeight;
        LyricBorder.CornerRadius=ShadowPlate.CornerRadius=new CornerRadius(_expanded?24:22);
        GlassEdgeBlur.Radius=Math.Clamp(height*.2,6,22);
        
        var resize = new DoubleAnimation(height,TimeSpan.FromMilliseconds(240)){EasingFunction=new CubicEase {EasingMode=EasingMode.EaseOut}};
        resize.Completed += (_, _) => ApplyBlur();LyricHost.BeginAnimation(HeightProperty,resize);
        ExpandButton.ToolTip=_expanded?"只显示当前句":"显示下一句";
        SetCover(_cover);UpdateClip();
    }
    private void SetCover(BitmapSource? cover)
    {
        _cover=cover;AlbumCover.Visibility=_preferences.LyricShowCover?Visibility.Visible:Visibility.Collapsed;
        AlbumCover.Width=AlbumCover.Height=_expanded?56:28;AlbumCover.CornerRadius=new CornerRadius(_expanded?12:8);
        AlbumCover.Background=cover is null?(Brush)FindResource("Brush.Primary"):new ImageBrush(cover){Stretch=Stretch.UniformToFill};
    }
    private void More_Click(object sender,RoutedEventArgs e)
    {
        var panel=new StackPanel();
        void Label(string value)=>panel.Children.Add(MiyaIsland.Services.ThemeService.Dynamic(new TextBlock {Text=value,Margin=new Thickness(0,4,0,4)},TextBlock.ForegroundProperty,"Brush.Ink2"));
        void Check(string label,bool value,Action<bool> update)
        {
            var check=new CheckBox {Content=label,Style=(Style)FindResource("ToggleSwitch"),IsChecked=value,Margin=new Thickness(0,4,0,4)};
            check.Checked+=(_,_)=>{update(true);ApplyPreferences();PreferencesChanged?.Invoke();};check.Unchecked+=(_,_)=>{update(false);ApplyPreferences();PreferencesChanged?.Invoke();};panel.Children.Add(check);
        }
        Label("字号");var sizes=new UniformGrid {Columns=3};panel.Children.Add(sizes);
        foreach(var (name,size) in new[]{("小",16),("中",18),("大",22)})
        {var choice=new RadioButton {Content=name,Style=(Style)FindResource("TaskSegment"),GroupName="LyricSize",IsChecked=_preferences.LyricFontSize==size};choice.Checked+=(_,_)=>{_preferences.LyricFontSize=size;ApplyPreferences();PreferencesChanged?.Invoke();};sizes.Children.Add(choice);}
        Check("显示下一句",_preferences.LyricShowNext,v=>_preferences.LyricShowNext=v);
        Check("显示时钟",_preferences.LyricShowClock,v=>_preferences.LyricShowClock=v);
        Label("对齐");var align=new ComboBox {ItemsSource=new[]{"居中","左对齐"},SelectedIndex=_preferences.LyricAlignment=="Left"?1:0};align.SelectionChanged+=(_,_)=>{_preferences.LyricAlignment=align.SelectedIndex==1?"Left":"Center";ApplyPreferences();PreferencesChanged?.Invoke();};panel.Children.Add(align);
        Check("显示专辑封面",_preferences.LyricShowCover,v=>_preferences.LyricShowCover=v);
        panel.Children.Add(new Separator());var close=new Button {Content="关闭悬浮歌词",Style=(Style)FindResource("Button.Ghost")};close.Click+=(_,_)=>{_morePopup!.IsOpen=false;HideRequested?.Invoke();};panel.Children.Add(close);
        var shell=new Grid {Margin=new Thickness(10)};
        shell.Children.Add(MiyaIsland.Services.ThemeService.Dynamic(new Border {CornerRadius=new CornerRadius(14),Effect=new System.Windows.Media.Effects.DropShadowEffect {BlurRadius=18,ShadowDepth=4,Opacity=.3}},Border.BackgroundProperty,"Brush.PopupBase"));
        shell.Children.Add(MiyaIsland.Services.ThemeService.Dynamic(MiyaIsland.Services.ThemeService.Dynamic(new Border {CornerRadius=new CornerRadius(14),BorderThickness=new Thickness(1),Padding=new Thickness(12),Width=220,Child=panel},Border.BackgroundProperty,"Brush.GlassSheen"),Border.BorderBrushProperty,"Brush.Separator"));
        _morePopup?.SetCurrentValue(Popup.IsOpenProperty,false);
        _morePopup=new Popup {AllowsTransparency=true,StaysOpen=false,PlacementTarget=MoreButton,Placement=PlacementMode.Top,Child=shell,IsOpen=true};
    }
}
