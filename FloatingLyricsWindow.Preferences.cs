using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using MiyaIsland.Models;
using MiyaIsland.Services;
namespace MiyaIsland;
public partial class FloatingLyricsWindow
{
    private readonly AppearanceSettings _preferences;
    private Popup? _morePopup;
    private BitmapSource? _cover;
    public event Action? PreferencesChanged;
    public void ApplyPreferences()
    {
        Controls.IslandText.SetMode(this, Controls.IslandTextMode.Outline);
        Title = L10n.T("Miya Island 悬浮歌词", "Miya Island Floating Lyrics");
        MoreButton.ToolTip = L10n.T("更多", "More");
        var resizeTip = L10n.T("拖动调整长度，双击恢复默认", "Drag to resize · Double-click to reset");
        LyricResizeLeft.ToolTip = LyricResizeRight.ToolTip = resizeTip;
        UpdateClock();
        ApplyLyricWidth(_preferences.FloatingLyricsWidth);
        _expanded=_preferences.LyricShowNext || (_preferences.LyricShowTranslation && _hasTranslation);
        var size=_preferences.LyricFontSize is 16 or 18 or 22?_preferences.LyricFontSize:18;
        CurrentLyricText.FontSize=size;NextLyricText.FontSize=size-4;
        NextLyricText.Visibility=_expanded?Visibility.Visible:Visibility.Collapsed;
        ClockText.Visibility=_preferences.LyricShowClock?Visibility.Visible:Visibility.Hidden;
        CurrentLyricText.HorizontalAlignment=NextLyricText.HorizontalAlignment=HorizontalAlignment.Stretch;
        CurrentLyricText.TextAlignment=NextLyricText.TextAlignment=_preferences.LyricAlignment=="Left"?TextAlignment.Left:TextAlignment.Center;
        var height=_expanded?ExpandedHeight:CollapsedHeight;
        LyricBorder.CornerRadius=ShadowPlate.CornerRadius=new CornerRadius(_expanded?24:22);
        GlassEdgeBlur.Radius=DesktopCompat.Clamp(height*.2,6,22);
        
        var resize = new DoubleAnimation(height,TimeSpan.FromMilliseconds(240)){EasingFunction=new CubicEase {EasingMode=EasingMode.EaseOut}};
        resize.Completed += (_, _) => ApplyBlur();LyricHost.BeginAnimation(HeightProperty,resize);
        SetCover(_cover);UpdateClip();UpdateVisualizer();
        if (_music is not null && !_inRenderMusic) RenderMusic(_music.State);
    }
    private void SetCover(BitmapSource? cover)
    {
        _cover=cover;AlbumCover.Visibility=_preferences.LyricShowCover?Visibility.Visible:Visibility.Collapsed;
        AlbumCover.Width=AlbumCover.Height=_expanded?56:28;AlbumCover.CornerRadius=new CornerRadius(_expanded?12:8);
        AlbumCover.Background=cover is null?(Brush)FindResource("Brush.Primary"):new ImageBrush(cover){Stretch=Stretch.UniformToFill};
    }
    private void UpdateHover()
    {
        var hover=LyricHost.IsMouseOver || _morePopup?.IsOpen==true;
        ClockText.BeginAnimation(OpacityProperty,new DoubleAnimation(hover?0:1,TimeSpan.FromMilliseconds(120)));
        ControlStrip.BeginAnimation(OpacityProperty,new DoubleAnimation(hover?1:0,TimeSpan.FromMilliseconds(120)));
    }
    private void More_Click(object sender,RoutedEventArgs e)
    {
        if(_morePopup?.IsOpen==true){_morePopup.IsOpen=false;return;}
        var panel=new StackPanel();
        void Label(string text)=>panel.Children.Add(MiyaIsland.Services.ThemeService.Dynamic(new TextBlock {Text=text,Margin=new Thickness(6,4,6,4),FontSize=11},TextBlock.ForegroundProperty,"Brush.Ink2"));
        void Check(string label,bool value,Action<bool> update)
        {
            var check=new CheckBox {Content=label,Style=(Style)FindResource("ToggleSwitch"),IsChecked=value,Margin=new Thickness(6,4,6,4)};
            check.Checked+=(_,_)=>{update(true);ApplyPreferences();PreferencesChanged?.Invoke();};check.Unchecked+=(_,_)=>{update(false);ApplyPreferences();PreferencesChanged?.Invoke();};panel.Children.Add(check);
        }
        Check(_isLocked?L10n.T("解锁位置","Unlock Position"):L10n.T("锁定位置","Lock Position"),_isLocked,v=>{_isLocked=v;UpdateLockVisual();LockChangedByUser?.Invoke(v);});
        var center=new Button {Content=L10n.T("水平居中","Center"),Style=(Style)FindResource("Button.Ghost"),IsEnabled=!_isLocked};center.Click+=(_,_)=>{_morePopup!.IsOpen=false;CenterHorizontally();};panel.Children.Add(center);
        Check(L10n.T("显示下一句","Next Line"),_preferences.LyricShowNext,v=>_preferences.LyricShowNext=v);
        Check(L10n.T("显示歌词译文","Translation"),_preferences.LyricShowTranslation,v=>_preferences.LyricShowTranslation=v);
        Label(L10n.T("字号","Font Size"));
        var sizesHost=new Grid {Margin=new Thickness(4,0,4,0)}; MiyaMotion.Host.SetKind(sizesHost,"Segments");
        var sizes=new UniformGrid {Columns=3}; sizesHost.Children.Add(sizes); panel.Children.Add(sizesHost);
        foreach(var (name,size) in new[]{(L10n.T("小","S"),16),(L10n.T("中","M"),18),(L10n.T("大","L"),22)})
        {var choice=new RadioButton {Content=name,Style=(Style)FindResource("TaskSegment"),GroupName="LyricSize",Margin=new Thickness(2,0,2,0),IsChecked=_preferences.LyricFontSize==size};choice.Checked+=(_,_)=>{_preferences.LyricFontSize=size;ApplyPreferences();PreferencesChanged?.Invoke();};sizes.Children.Add(choice);}
        Label(L10n.T("对齐","Align"));
        var alignHost=new Grid {Margin=new Thickness(4,0,4,0)}; MiyaMotion.Host.SetKind(alignHost,"Segments");
        var alignment=new UniformGrid {Columns=2}; alignHost.Children.Add(alignment); panel.Children.Add(alignHost);
        foreach(var (label,key) in new[]{(L10n.T("居中","Center"),"Center"),(L10n.T("左对齐","Left"),"Left")})
        {var choice=new RadioButton {Content=label,Style=(Style)FindResource("TaskSegment"),GroupName="LyricAlign",Margin=new Thickness(2,0,2,0),IsChecked=_preferences.LyricAlignment==key};choice.Checked+=(_,_)=>{_preferences.LyricAlignment=key;ApplyPreferences();PreferencesChanged?.Invoke();};alignment.Children.Add(choice);}
        Check(L10n.T("显示时钟","Clock"),_preferences.LyricShowClock,v=>_preferences.LyricShowClock=v);
        Check(L10n.T("显示专辑封面","Album Art"),_preferences.LyricShowCover,v=>_preferences.LyricShowCover=v);
        panel.Children.Add(new Separator());var close=new Button {Content=L10n.T("关闭悬浮歌词","Close Lyrics"),Style=(Style)FindResource("Button.Ghost")};close.Click+=(_,_)=>{_morePopup!.IsOpen=false;HideRequested?.Invoke();};panel.Children.Add(close);
        var shell=new Grid {Margin=new Thickness(12)};
        shell.Children.Add(MiyaIsland.Services.ThemeService.Dynamic(new Border {CornerRadius=new CornerRadius(14),Effect=new System.Windows.Media.Effects.DropShadowEffect {BlurRadius=34,ShadowDepth=10,Opacity=.32}},Border.BackgroundProperty,"Brush.PopupBase"));
        shell.Children.Add(MiyaIsland.Services.ThemeService.Dynamic(MiyaIsland.Services.ThemeService.Dynamic(new Border {CornerRadius=new CornerRadius(14),BorderThickness=new Thickness(1),Padding=new Thickness(6),Width=220,Child=panel},Border.BackgroundProperty,"Brush.GlassSheen"),Border.BorderBrushProperty,"Brush.Separator"));
        _morePopup=new Popup {AllowsTransparency=true,StaysOpen=false,PlacementTarget=LyricHost,Placement=PlacementMode.Custom,Child=shell};
        _morePopup.CustomPopupPlacementCallback=(popup,target,offset)=>new[]{new CustomPopupPlacement(new Point(target.Width-popup.Width-12,-popup.Height-20),PopupPrimaryAxis.None),new CustomPopupPlacement(new Point(target.Width-popup.Width-12,target.Height-4),PopupPrimaryAxis.None)};
        _morePopup.Opened+=(_,_)=>{UpdateHover();shell.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(160)));var shift=new TranslateTransform(0,6);shell.RenderTransform=shift;shift.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(6,0,TimeSpan.FromMilliseconds(160)));};
        _morePopup.Closed+=(_,_)=>UpdateHover();_morePopup.IsOpen=true;
    }
}

