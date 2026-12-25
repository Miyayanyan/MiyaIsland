using System.Windows;
using System.Windows.Controls;
using MiyaIsland.Services;
namespace MiyaIsland;
public partial class SettingsWindow
{
    partial void BuildAutostart(StackPanel panel)
    {
        var service=new AutostartService();var path=System.Reflection.Assembly.GetEntryAssembly()?.Location;
        var status=Label(L10n.T("默认关闭", "Off by default"),"Brush.Ink3");
        try
        {
            var stale=path is not null && service.IsPathStale(path);
            var check=new CheckBox {Style=(Style)FindResource("ToggleSwitch"),IsChecked=service.IsEnabled(),VerticalAlignment=VerticalAlignment.Center};
            Row(panel, L10n.T("开机自启动", "Launch at Sign-in"), check);
            void Update(bool enabled)
            {
                if(_loading)return;
                try{if(enabled){if(path is null)throw new InvalidOperationException(L10n.T("无法获取程序路径。","Could not resolve executable path."));service.Enable(path);}else service.Disable();Refresh();}
                catch(Exception ex){MessageBox.Show(this,ex.Message,L10n.T("开机自启动","Launch at Sign-in"));Refresh();}
            }
            check.Checked+=(_,_)=>Update(true);check.Unchecked+=(_,_)=>Update(false);
            if(stale)panel.Children.Add(ActionButton(L10n.T("路径已变化，点击修复","Path changed — click to repair"),()=>{try{service.Enable(path!);Refresh();}catch(Exception ex){MessageBox.Show(this,ex.Message,L10n.T("开机自启动","Launch at Sign-in"));}}));
            return;
        }
        catch(Exception ex){status.Text=ex.Message;}
        panel.Children.Add(status);
    }
}
