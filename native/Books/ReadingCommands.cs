using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace ViewEverything.Native;

internal static class ReadingCommands
{
    internal static StackPanel Group(WrapPanel bar)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (bar.Children.Count > 0) row.Margin = new Thickness(6, 0, 0, 0);
        bar.Children.Add(row);
        return row;
    }

    internal static Button Icon(Panel group, string glyph, string name, Action? action, string? shortcut = null)
    {
        var button = action is null
            ? new Button
            {
                Content = Ui.Glyph(glyph), Width = 34, Height = 32, Padding = new Thickness(0),
                Margin = new Thickness(2), VerticalAlignment = VerticalAlignment.Center
            }
            : Ui.Icon(glyph, name, action);
        Label(button, name, shortcut);
        group.Children.Add(button);
        return button;
    }

    internal static void Label(Button button, string name, string? shortcut)
    {
        AutomationProperties.SetName(button, name);
        button.ToolTip = shortcut is null ? name : $"{name} · {shortcut}";
    }

    internal static void Host(DockPanel layout, WrapPanel bar, bool hosted)
    {
        if (hosted) layout.Children.Remove(bar);
        else if (!layout.Children.Contains(bar))
        {
            DockPanel.SetDock(bar, Dock.Top);
            layout.Children.Insert(0, bar);
        }
    }
}
