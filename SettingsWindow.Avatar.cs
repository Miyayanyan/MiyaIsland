using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MiyaIsland.Services;
namespace MiyaIsland;
public partial class SettingsWindow
{
    private void BuildAvatar(StackPanel panel)
    {
        var service=new AvatarService();
        StackPanel? body=null;
        Toggle(panel, L10n.T("显示头像", "Show Avatar"), _settings.AvatarEnabled, v =>
        {
            _settings.AvatarEnabled = v;
            if (body is not null) SetGroupVisible(body, v);
            _syncAvatarIndicatorStyle?.Invoke();
        });
        body = ConditionalGroup(panel, _settings.AvatarEnabled);
        var preview=new Image {Source=service.LoadCurrent(),Width=64,Height=64,Margin=new Thickness(0,8,0,0),Clip=new EllipseGeometry(new Point(32,32),32,32)};body.Children.Add(preview);
        body.Children.Add(ActionButton(L10n.T("更换图片", "Change Image"), () =>
        {
            var picker=new Microsoft.Win32.OpenFileDialog {Filter=L10n.T("图片|*.png;*.jpg;*.jpeg;*.bmp;*.gif","Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif")};if(picker.ShowDialog(this)!=true)return;
            try{var source=AvatarService.LoadFile(picker.FileName);var crop=new AvatarCropWindow(source){Owner=this};if(crop.ShowDialog()!=true)return;service.SaveCustom(source,crop.CropRect);preview.Source=service.LoadCurrent();Changed();}
            catch(Exception ex){MessageBox.Show(this,L10n.T("无法使用这张图片：","Could not use this image: ")+ex.Message,L10n.T("头像","Avatar"),MessageBoxButton.OK,MessageBoxImage.Information);}
        }));
        body.Children.Add(ActionButton(L10n.T("恢复默认头像", "Reset Avatar"), () => { try { service.ResetToDefault(); preview.Source=service.LoadCurrent(); Changed(); } catch (Exception ex) { MessageBox.Show(this, ex.Message, L10n.T("头像", "Avatar")); } }));
    }
    partial void BuildGreeting(StackPanel panel);
}
