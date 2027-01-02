using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;

namespace ViewEverything.Native;

/// <summary>Composites a refractive lens over a WPF visual while preserving a sharp foreground child.</summary>
public sealed class GlassPanel : Decorator
{
    private const double SamplePadding = 32;
    private static readonly DependencyPropertyDescriptor SceneTransform =
        DependencyPropertyDescriptor.FromProperty(RenderTransformProperty, typeof(FrameworkElement));

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(FrameworkElement), typeof(GlassPanel),
        new FrameworkPropertyMetadata(null, OnSourceChanged));

    public static readonly DependencyProperty ClarityProperty = DependencyProperty.Register(
        nameof(Clarity), typeof(double), typeof(GlassPanel),
        new FrameworkPropertyMetadata(0.74, OnMaterialChanged, CoerceClarity));

    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(double), typeof(GlassPanel),
        new FrameworkPropertyMetadata(24d, OnMaterialChanged, CoerceRadius));

    private readonly BackdropLayer backdrop = new();
    private readonly Grid lensVisual = new() { IsHitTestVisible = false };
    private readonly Border lensClip = new();
    private readonly Border refractor = new();
    private readonly BlurEffect frosting = new() { Radius=7, KernelType=KernelType.Gaussian, RenderingBias=RenderingBias.Performance };
    private readonly Rectangle shadow = new()
    {
        Margin = new Thickness(SamplePadding, SamplePadding + 4, SamplePadding, SamplePadding - 4),
        Fill = new SolidColorBrush(Color.FromArgb(32, 22, 26, 34)),
        Effect = new BlurEffect
        {
            Radius = 11,
            RenderingBias = RenderingBias.Performance
        }
    };
    private GlassEffect? lens;
    private FrameworkElement? watchedSource;
    private Transform? watchedSourceTransform;

    public GlassPanel()
    {
        backdrop.Effect=frosting;
        refractor.Child=backdrop;
        lensClip.Child=refractor;
        lensVisual.Children.Add(shadow);
        lensVisual.Children.Add(lensClip);
        AddVisualChild(lensVisual);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnVisibilityChanged;
    }

    public FrameworkElement? Source
    {
        get => (FrameworkElement?)GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    internal bool IsDroplet { get => backdrop.IsDroplet; init => backdrop.IsDroplet = value; }

    public double Clarity
    {
        get => (double)GetValue(ClarityProperty);
        set => SetValue(ClarityProperty, value);
    }

    public double Radius
    {
        get => (double)GetValue(RadiusProperty);
        set => SetValue(RadiusProperty, value);
    }

    protected override int VisualChildrenCount => base.VisualChildrenCount + 1;

    protected override Visual GetVisualChild(int index)
    {
        if (index == 0) return lensVisual;
        return base.GetVisualChild(index - 1);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        lensVisual.Measure(new Size(0, 0));
        return base.MeasureOverride(constraint);
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        var result = base.ArrangeOverride(arrangeSize);
        lensVisual.Arrange(new Rect(-SamplePadding, -SamplePadding,
            result.Width + SamplePadding * 2, result.Height + SamplePadding * 2));
        UpdateMaterial();
        return result;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateMaterial();
        UpdateScene();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == RenderTransformProperty && IsLoaded) UpdateScene();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (lens is null || !Theme.Motion || ActualWidth < 1 || ActualHeight < 1) return;

        Point cursor = e.GetPosition(this);
        double x = Math.Clamp(2 * cursor.X / ActualWidth - 1, -1, 1);
        double y = Math.Clamp(2 * cursor.Y / ActualHeight - 1, -1, 1);
        lens.BeginAnimation(GlassEffect.PointerProperty, null);
        lens.Pointer = new Point3D(x, y, e.LeftButton == MouseButtonState.Pressed ? 1 : 0.6);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (lens is null || !Theme.Motion) return;

        var animation = new Point3DAnimation(lens.Pointer, new Point3D(), TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        lens.Pointer = new Point3D();
        lens.BeginAnimation(GlassEffect.PointerProperty, animation);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        LayoutUpdated += OnLayoutUpdated;
        RenderCapability.TierChanged += OnRenderTierChanged;
        WatchSource(Source);
        UpdateEffect();
        UpdateScene();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        LayoutUpdated -= OnLayoutUpdated;
        RenderCapability.TierChanged -= OnRenderTierChanged;
        WatchSource(null);
        backdrop.UpdateSource(null, Rect.Empty, Matrix.Identity);
    }

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateScene();

    private void OnLayoutUpdated(object? sender, EventArgs e) => UpdateScene();

    private void OnRenderTierChanged(object? sender, EventArgs e) => UpdateEffect();

    private void WatchSource(FrameworkElement? source)
    {
        if (watchedSource is not null) SceneTransform.RemoveValueChanged(watchedSource, OnSourceTransformChanged);
        watchedSource = source;
        if (watchedSource is not null) SceneTransform.AddValueChanged(watchedSource, OnSourceTransformChanged);
        OnSourceTransformChanged(null, EventArgs.Empty);
    }

    private void OnSourceTransformChanged(object? sender, EventArgs e)
    {
        if (watchedSourceTransform is { IsFrozen: false }) watchedSourceTransform.Changed -= OnSourceTransformAnimation;
        watchedSourceTransform = watchedSource?.RenderTransform;
        if (watchedSourceTransform is { IsFrozen: false }) watchedSourceTransform.Changed += OnSourceTransformAnimation;
        UpdateScene();
    }

    private void OnSourceTransformAnimation(object? sender, EventArgs e) => UpdateScene();

    private void UpdateEffect()
    {
        bool hardware = RenderOptions.ProcessRenderMode != System.Windows.Interop.RenderMode.SoftwareOnly
                     && (PresentationSource.FromVisual(this)?.CompositionTarget as System.Windows.Interop.HwndTarget)?.RenderMode != System.Windows.Interop.RenderMode.SoftwareOnly
                     && RenderCapability.IsPixelShaderVersionSupported(3, 0);

        if (lens?.UsesHardware != hardware)
        {
            lens = GlassEffect.TryCreate(hardware);
            refractor.Effect = lens;
            backdrop.Effect = lens == null ? null : frosting;
        }

        UpdateMaterial();
    }

    private void UpdateMaterial()
    {
        Size size = RenderSize;
        double shortest = Math.Min(size.Width, size.Height);
        double radius = Math.Min(Radius, shortest * 0.5);
        backdrop.UpdateAppearance(radius, SamplePadding, Clarity);
        double blur = IsDroplet ? .85 : Math.Round(4.5 + 10.5 * (1 - Clarity), 1);
        if (frosting.Radius != blur) frosting.Radius = blur;
        var lensBounds = new Rect(new Point(SamplePadding, SamplePadding), size);
        double opticalRadius = lens?.UsesHardware == true && radius < shortest * 0.46 ? radius * 0.66 : radius;
        if (lensClip.Clip is not RectangleGeometry current || current.Rect != lensBounds || current.RadiusX != opticalRadius)
            lensClip.Clip = new RectangleGeometry(lensBounds, opticalRadius, opticalRadius);
        shadow.RadiusX = shadow.RadiusY = opticalRadius;

        if (lens is null) return;

        lens.Frame = new Point4D(size.Width + SamplePadding * 2, size.Height + SamplePadding * 2,
            radius, SamplePadding);
        lens.Clarity = Clarity;
    }

    internal void UpdateScene()
    {
        var source = Source;
        if (!IsLoaded || !IsVisible || source is null || source.RenderSize.Width <= 0 || source.RenderSize.Height <= 0
            || ReferenceEquals(source, this) || IsAncestorOf(source) || source.IsAncestorOf(this))
        {
            backdrop.UpdateSource(null, Rect.Empty, Matrix.Identity);
            return;
        }

        var presentation = PresentationSource.FromVisual(this);
        if (presentation is null || !ReferenceEquals(presentation, PresentationSource.FromVisual(source)))
        {
            backdrop.UpdateSource(null, Rect.Empty, Matrix.Identity);
            return;
        }

        var transform = source.TransformToVisual(this);
        if (transform.AffineMatrix() is not Matrix matrix)
        {
            backdrop.UpdateSource(null, Rect.Empty, Matrix.Identity);
            return;
        }

        if (IsDroplet) matrix.ScaleAt(1.16, 1.52, ActualWidth / 2, ActualHeight / 2 + 2.5);
        matrix.Translate(SamplePadding, SamplePadding);
        backdrop.UpdateSource(source, new Rect(source.RenderSize), matrix);
    }

    private static void OnSourceChanged(DependencyObject target, DependencyPropertyChangedEventArgs eventArgs)
    {
        var panel = (GlassPanel)target;
        if (panel.IsLoaded) panel.WatchSource((FrameworkElement?)eventArgs.NewValue);
    }

    private static void OnMaterialChanged(DependencyObject target, DependencyPropertyChangedEventArgs eventArgs)
        => ((GlassPanel)target).UpdateMaterial();

    private static object CoerceClarity(DependencyObject target, object value)
        => value is double d && double.IsFinite(d) ? Math.Clamp(d, 0, 1) : 0.74;

    private static object CoerceRadius(DependencyObject target, object value)
        => value is double d && double.IsFinite(d) ? Math.Max(0, d) : 24d;
}

internal static class GlassTransform
{
    internal static Matrix? AffineMatrix(this GeneralTransform transform)
    {
        if (transform is Transform affine) return affine.Value;

        if (!transform.TryTransform(new Point(0, 0), out Point origin)
            || !transform.TryTransform(new Point(1, 0), out Point horizontal)
            || !transform.TryTransform(new Point(0, 1), out Point vertical)) return null;

        return new Matrix(horizontal.X - origin.X, horizontal.Y - origin.Y,
            vertical.X - origin.X, vertical.Y - origin.Y, origin.X, origin.Y);
    }
}

internal sealed class BackdropLayer : FrameworkElement
{
    private readonly VisualBrush sample = new()
    {
        AutoLayoutContent = false,
        Stretch = Stretch.Fill,
        TileMode = TileMode.None,
        ViewboxUnits = BrushMappingMode.Absolute,
        ViewportUnits = BrushMappingMode.Absolute
    };

    internal bool IsDroplet { get; set; }
    private Rect sampleRect;
    private MatrixTransform sourceTransform = new();
    private double radius;
    private double padding;
    private double clarity;

    internal BackdropLayer()
    {
        IsHitTestVisible = false;
        Focusable = false;
    }

    internal void UpdateSource(FrameworkElement? source, Rect bounds, Matrix matrix)
    {
        bool sourceChanged = !ReferenceEquals(sample.Visual, source);
        bool boundsChanged = sampleRect != bounds;
        bool transformChanged = sourceTransform.Value != matrix;
        if (!sourceChanged && !boundsChanged && !transformChanged) return;

        if (sourceChanged) sample.Visual = source;
        if (boundsChanged)
        {
            sampleRect = bounds;
            if (!bounds.IsEmpty)
            {
                sample.Viewport = bounds;
                sample.Viewbox = bounds;
            }
        }
        if (transformChanged) sourceTransform = new MatrixTransform(matrix);
        InvalidateVisual();
    }

    internal void UpdateAppearance(double newRadius, double newPadding, double newClarity)
    {
        bool changed = radius != newRadius || padding != newPadding || clarity != newClarity;
        radius = newRadius;
        padding = newPadding;
        clarity = newClarity;
        if (changed && Effect is null) InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        var bounds = new Rect(RenderSize);
        if (bounds.Width <= 2 * padding || bounds.Height <= 2 * padding) return;

        if (Effect is null)
        {
            bounds.Inflate(-padding, -padding);
            var thinRim = new Pen(new SolidColorBrush(Color.FromArgb(180, 255, 255, 255)), 1.0);
            byte tint = (byte)Math.Round(236 - 80 * clarity);
            var fill = new SolidColorBrush(Color.FromArgb(tint, 239, 247, 255));
            drawing.DrawRoundedRectangle(fill, thinRim, bounds, radius, radius);
            return;
        }

        drawing.DrawRectangle(IsDroplet ? Brushes.AliceBlue : Brushes.Transparent, null, bounds);
        if (sample.Visual is null || sampleRect.IsEmpty) return;

        drawing.PushClip(new RectangleGeometry(bounds));
        drawing.PushTransform(sourceTransform);
        drawing.DrawRectangle(sample, null, sampleRect);
        drawing.Pop();
        drawing.Pop();
    }
}

internal sealed class GlassEffect : ShaderEffect
{
    // A shared PixelShader keeps every ShaderEffect alive through its change handler.
    // Share immutable bytecode only, so each window owns its event graph.
    private static readonly Lazy<byte[]> HardwareShader = new(() => LoadShader("LiquidGlass.ps"));
    private static readonly Lazy<byte[]> FallbackShader = new(() => LoadShader("LiquidGlassFallback.ps"));
    internal static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty(
        "Input", typeof(GlassEffect), 0, SamplingMode.Bilinear);
    internal static readonly DependencyProperty FrameProperty = DependencyProperty.Register(
        "Frame", typeof(Point4D), typeof(GlassEffect), new UIPropertyMetadata(default(Point4D), PixelShaderConstantCallback(0)));
    internal static readonly DependencyProperty ClarityProperty = DependencyProperty.Register(
        "Clarity", typeof(double), typeof(GlassEffect), new UIPropertyMetadata(0.74, PixelShaderConstantCallback(1)));
    internal static readonly DependencyProperty PointerProperty = DependencyProperty.Register(
        "Pointer", typeof(Point3D), typeof(GlassEffect), new UIPropertyMetadata(default(Point3D), PixelShaderConstantCallback(2)));

    internal Point4D Frame { get => (Point4D)GetValue(FrameProperty); set => SetValue(FrameProperty, value); }
    internal double Clarity { get => (double)GetValue(ClarityProperty); set => SetValue(ClarityProperty, value); }
    internal Point3D Pointer { get => (Point3D)GetValue(PointerProperty); set => SetValue(PointerProperty, value); }
    internal bool UsesHardware { get; }

    private GlassEffect(bool hardware)
    {
        UsesHardware = hardware;
        using var bytes = new System.IO.MemoryStream(hardware ? HardwareShader.Value : FallbackShader.Value, false);
        var shader = new PixelShader();
        shader.SetStreamSource(bytes);
        shader.Freeze();
        PixelShader = shader;
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(FrameProperty);
        UpdateShaderValue(ClarityProperty);
        if (hardware) UpdateShaderValue(PointerProperty);
    }

    protected override Freezable CreateInstanceCore() => new GlassEffect(UsesHardware);

    internal static GlassEffect? TryCreate(bool hardware)
    {
        try
        {
            return new GlassEffect(hardware);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or System.IO.IOException)
        {
            Trace.TraceWarning("Liquid Glass shader unavailable: {0}", error.Message);
            return hardware ? TryCreate(false) : null;
        }
    }

    private static byte[] LoadShader(string name)
    {
        using var resource = typeof(GlassEffect).Assembly.GetManifestResourceStream("ViewEverything.Native.Glass." + name)
            ?? throw new InvalidOperationException($"Embedded shader {name} was not found.");
        var bytes = new byte[resource.Length];
        resource.ReadExactly(bytes);
        return bytes;
    }
}
