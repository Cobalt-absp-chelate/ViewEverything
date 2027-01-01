using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace ViewEverything.Native;

// A document's commands remain in the visual tree, including their input
// bindings and popup anchors. Only the viewport changes in a narrow window.
internal sealed class CommandRail : Panel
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
        ClipToBounds = true;
        Children.Add(viewport);
        Children.Add(back);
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
        SizeChanged += (_, _) => timer.Stop();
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
        b.Visibility = Visibility.Hidden;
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
    const double ArrowSpace = 28;
    double naturalWidth;
    bool NeedsArrows(double width) => width > 2 * ArrowSpace && naturalWidth - width > (Overflow ? .5 : 1.5);
#if DEBUG
    internal int Transitions { get; private set; }
#endif

    // Always report the unadorned content width. In a centered, shrink-to-fit
    // glass lens the arrows must never affect the size used to decide overflow.
    protected override Size MeasureOverride(Size constraint)
    {
        if (viewport.Content is not FrameworkElement content) return new Size();
        var unconstrained = new Size(double.PositiveInfinity, constraint.Height);
        viewport.Measure(unconstrained);
        naturalWidth = Math.Max(viewport.DesiredSize.Width,content.DesiredSize.Width);
        var width = Math.Min(constraint.Width, naturalWidth);
        back.Measure(unconstrained);
        forward.Measure(unconstrained);
        if(width<naturalWidth)viewport.Measure(new Size(width - (NeedsArrows(width) ? 2 * ArrowSpace : 0), constraint.Height));
        return new Size(width, Math.Min(constraint.Height, Math.Max(content.DesiredSize.Height, back.DesiredSize.Height)));
    }

    protected override Size ArrangeOverride(Size size)
    {

        bool show = NeedsArrows(size.Width);
        var visibility = show ? Visibility.Visible : Visibility.Hidden;
        if (back.Visibility != visibility)
        {
            back.Visibility = forward.Visibility = visibility;
#if DEBUG
            Transitions++;
#endif
            timer.Stop();
        }
        double gutter = show ? ArrowSpace : 0;
        viewport.Arrange(new Rect(gutter, 0, Math.Max(0, size.Width - 2 * gutter), size.Height));
        back.Arrange(new Rect(0, 0, ArrowSpace, size.Height));
        forward.Arrange(new Rect(Math.Max(0,size.Width - ArrowSpace), 0, ArrowSpace, size.Height));
        if (!show && viewport.HorizontalOffset > 0) viewport.ScrollToHorizontalOffset(0);
        Update();
        return size;
    }

    void Update()
    {
        back.IsEnabled = viewport.HorizontalOffset > .5;
        forward.IsEnabled = viewport.ScrollableWidth - viewport.HorizontalOffset > .5;
        destination = Math.Min(destination, viewport.ScrollableWidth);
    }
    internal void Detach()
    {
        timer.Stop();
        viewport.Content = null;
    }
}
