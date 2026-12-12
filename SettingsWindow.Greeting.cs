using System.Windows;
using System.Windows.Controls;
using MiyaIsland.Models;
using MiyaIsland.Services;
namespace MiyaIsland;
public partial class SettingsWindow
{
    partial void BuildGreeting(StackPanel panel)
    {
        if (_settings.QuietMode) { panel.Children.Add(Hint("安静模式已暂停问候，原有设置会保留。")); return; }
        Toggle(panel,"显示问候",_settings.GreetingEnabled,v=>{_settings.GreetingEnabled=v;Dispatcher.InvokeAsync(Refresh);},"启动问候最多每 4 小时一次，填写称呼后展开时也会问好");
        if (!_settings.GreetingEnabled) return;
        Text(panel,"我的称呼",_settings.Nickname,12,v=>_settings.Nickname=v);
        var editor = new StackPanel();
        var details = new Expander { Header="自定义启动问候", Content=editor, Margin=new Thickness(0,8,0,4), IsExpanded=_settings.GreetingSource==GreetingSource.CustomOnly };
        details.SetResourceReference(ForegroundProperty,"Brush.Ink2");
        panel.Children.Add(details);
        panel = editor;
        Choice(panel,"文案来源",new[]{"内置 + 自定义","只用自定义"},_settings.GreetingSource==GreetingSource.CustomOnly?1:0,i=>_settings.GreetingSource=i==1?GreetingSource.CustomOnly:GreetingSource.BuiltInAndCustom);
        panel.Children.Add(Hint("还没有自定义问候时会使用内置文案。"));
        var input=new TextBox {MaxLength=40,Margin=new Thickness(0,8,0,0)};panel.Children.Add(input);
        var placeholders=new WrapPanel();panel.Children.Add(placeholders);
        foreach(var value in new[]{"{name}","{count}","{next}","{nexttime}","{weekday}"})placeholders.Children.Add(ActionButton(value,()=>{var text=input.Text.Insert(input.CaretIndex,value);if(text.Length<=40){var cursor=input.CaretIndex+value.Length;input.Text=text;input.Focus();input.CaretIndex=cursor;}} ,"Button.Ghost"));
        var lines=new StackPanel();panel.Children.Add(lines);
        void Render(){lines.Children.Clear();foreach(var value in _settings.CustomGreetings.ToArray()){var row=new DockPanel();var remove=ActionButton("删除",()=>{_settings.CustomGreetings.Remove(value);Changed();Render();},"Button.Ghost");DockPanel.SetDock(remove,Dock.Right);row.Children.Add(remove);row.Children.Add(Label(value,"Brush.Ink2"));lines.Children.Add(row);}}
        panel.Children.Add(ActionButton("添加问候",()=>{var text=input.Text.Trim();if(text.Length==0 || _settings.CustomGreetings.Count>=50)return;_settings.CustomGreetings.Add(text);input.Clear();Changed();Render();}));Render();
        panel.Children.Add(ActionButton("预览问候卡",()=>((App)Application.Current).PreviewGreetingCard()));
    }
}
