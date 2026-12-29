using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace ViewEverything.Native;

// Keep editing actions in one command vocabulary across readers. Each group
// stays together when the available width changes.
internal static class Commands
{
    internal static Button Create(string label,Action execute,string? hint=null)
    {
        string? glyph=label switch{
            "编辑" or "编辑文字"=>"\uE70F","源码"=>"\uE943","预览"=>"\uE890","换行"=>"\uE8E4",
            "查找"=>"\uE721","定位"=>"\uE707","格式化"=>"\uE8FD",
            "A−" or "缩小"=>"\uE71F","A+" or "放大"=>"\uE8A3","打印"=>"\uE749",
            "另存为" or "导出文本" or "导出 XLSX"=>"\uE792",
            "当前表 CSV"=>"\uE896","撤销"=>"\uE7A7","重做"=>"\uE7A6",
            "提取所选…"=>"\uE896","复制路径"=>"\uE8C8",
            "复位"=>"\uE777","自动旋转"=>"\uE7AD","导出视图"=>"\uEB9F","导出模型"=>"\uE74E",
            "上一段"=>"\uE70E","下一段"=>"\uE70D",_=>null
        };
        if(glyph==null)return Ui.Action(label,execute,hint);
        var text=label switch{"A+"=>"放大","A−"=>"缩小","换行"=>"自动换行",_=>label};
        var b=Ui.Icon(glyph,text,execute);
        b.ToolTip=hint==null?text:hint.StartsWith("Ctrl")?text+"  "+hint:hint;
        Tooltip(b);
        return b;
    }
    internal static void Tooltip(Button b){
        ToolTipService.SetInitialShowDelay(b,360);
        ToolTipService.SetBetweenShowDelay(b,70);
        if(string.IsNullOrEmpty(AutomationProperties.GetName(b)) && b.ToolTip is string label)AutomationProperties.SetName(b,label);
    }
    internal static Border Split(){
        var line=new Border {Width=1,Height=17,Margin=new Thickness(6,0,6,0),VerticalAlignment=VerticalAlignment.Center,IsHitTestVisible=false};
        line.SetResourceReference(Border.BackgroundProperty,"Line");return line;
    }
}
