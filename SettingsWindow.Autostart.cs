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
            Row(panel, L10n.T("开机自启动", "Launch at Login"), check);
            Button? repair=null;
            void Update(bool enabled)
            {
                if(_loading)return;
                try
                {
                    if(enabled){if(path is null)throw new InvalidOperationException(L10n.T("无法获取程序路径。","Could not find app path."));service.Enable(path);}
                    else service.Disable();
                    if(repair is not null) repair.Visibility=Visibility.Collapsed;
                }
                catch(Exception ex)
                {
                    MessageBox.Show(this,ex.Message,L10n.T("开机自启动","Launch at Login"));
                    _loading=true;
                    try { check.IsChecked=service.IsEnabled(); }
                    catch { check.IsChecked=!enabled; }
                    finally { _loading=false; }
                }
            }
            check.Checked+=(_,_)=>Update(true);check.Unchecked+=(_,_)=>Update(false);
            if(stale)
            {
                repair=ActionButton(L10n.T("路径已变化，点击修复","Path Changed · Repair"),()=>
                {
                    try
                    {
                        service.Enable(path!);
                        if(repair is not null) repair.Visibility=Visibility.Collapsed;
                        _loading=true;
                        try { check.IsChecked=true; }
                        finally { _loading=false; }
                    }
                    catch(Exception ex){MessageBox.Show(this,ex.Message,L10n.T("开机自启动","Launch at Login"));}
                });
                panel.Children.Add(repair);
            }
            return;
        }
        catch(Exception ex){status.Text=ex.Message;}
        panel.Children.Add(status);
    }
}
