using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace ViewEverything.Native;

// A document's commands remain in the visual tree, including their input
// bindings and popup anchors. Only the viewport changes in a narrow window.
internal sealed class CommandRail : Grid
{
    readonly ScrollViewer viewport = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        PanningMode = PanningMode.HorizontalOnly,
        CanContentScroll = false,
        Focusable = false,
        Padding = new Thickness(0),
        BorderThickness = new Thickness(0),
        VerticalContentAlignment = VerticalAlignment.Center
    };
    readonly Button back, forward;
    readonly DispatcherTimer timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
    double destination;

    internal CommandRail(FrameworkElement content)
    {
        back = Arrow("\uE76B", "向左显示工具", -1);
        forward = Arrow("\uE76C", "向右显示工具", 1);
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ColumnDefinitions.Add(new ColumnDefinition());
        ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        SetColumn(viewport, 1);
        SetColumn(forward, 2);
        Children.Add(back);
        Children.Add(viewport);
        Children.Add(forward);
        viewport.Content = content;
        Resources[typeof(Button)] = Application.Current.FindResource(Theme.Fluent?"FluentCommand":Theme.Glass?"GlassCommand":"MistCommand");
        viewport.ScrollChanged += (_, e) => { if (e.OriginalSource == viewport) Update(); };
        viewport.PreviewMouseWheel += (_, e) =>
        {
            if (viewport.ScrollableWidth < 1 || Keyboard.Modifiers != ModifierKeys.None) return;
            Shift(-e.Delta * .7);
            e.Handled = true;
        };
        viewport.PreviewMouseDown += (_, _) => timer.Stop();
        viewport.PreviewGotKeyboardFocus += (_, _) => timer.Stop();
        SizeChanged += (_, _) => { timer.Stop(); Update(); };
        timer.Tick += (_, _) =>
        {
            var diff = destination - viewport.HorizontalOffset;
            if (Math.Abs(diff) < 1.5 || !IsVisible || !Theme.Motion)
            {
                timer.Stop();
                viewport.ScrollToHorizontalOffset(destination);
            }
            else viewport.ScrollToHorizontalOffset(viewport.HorizontalOffset + diff * .38);
        };
        Unloaded += (_, _) => timer.Stop();
    }

    Button Arrow(string glyph, string name, int direction)
    {
        var b = Ui.Icon(glyph, name, () => Shift(direction * Math.Max(75, viewport.ViewportWidth - 48)));
        b.Width = 26;
        b.Margin = new Thickness(1, 0, 1, 0);
        b.Visibility = Visibility.Collapsed;
        b.SetResourceReference(Control.ForegroundProperty, "Accent");
        return b;
    }

    internal double Offset => viewport.HorizontalOffset;
    internal bool Overflow => forward.Visibility == Visibility.Visible;
    internal void Shift(double amount)
    {
        destination = Math.Clamp((timer.IsEnabled ? destination : viewport.HorizontalOffset) + amount, 0, viewport.ScrollableWidth);
        if (!Theme.Motion) viewport.ScrollToHorizontalOffset(destination);
        else timer.Start();
    }
    void Update()
    {
        var show = viewport.ExtentWidth > ActualWidth + 1;
        back.Visibility = forward.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        back.IsEnabled = viewport.HorizontalOffset > .5;
        forward.IsEnabled = viewport.ScrollableWidth - viewport.HorizontalOffset > .5;
        if (!show && viewport.HorizontalOffset > 0) viewport.ScrollToHome();
        destination = Math.Min(destination, viewport.ScrollableWidth);
    }
    internal void Detach()
    {
        timer.Stop();
        viewport.Content = null;
    }
}
