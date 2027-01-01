using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ViewEverything.Native;

internal sealed partial class MediaView : ToolbarDocument
{
    private readonly record struct Edits(string Start, string End, int Rotation);

    private readonly MediaElement player = new()
    {
        ScrubbingEnabled = true, LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, Stretch = Stretch.Uniform, Volume = 0.78
    };
    private readonly Grid screen = new() { ClipToBounds = true };
    private readonly Grid stage = new() { ClipToBounds = true };
    private readonly TextBlock currentLabel = Ui.Label("0:00", 12);
    private readonly TextBlock durationLabel = Ui.Label("—", 12);
    private readonly Slider timeline = new() { IsMoveToPointEnabled = true, VerticalAlignment = VerticalAlignment.Center };
    private readonly Canvas trimTrack = new() { IsHitTestVisible = true, Height = 22, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border trimSelection = new() { Height = 4, Background = new SolidColorBrush(Color.FromArgb(220, 255, 191, 0)), VerticalAlignment = VerticalAlignment.Center };
    private readonly Thumb trimStartThumb = CreateTrimThumb("裁剪起点");
    private readonly Thumb trimEndThumb = CreateTrimThumb("裁剪终点");
    private readonly Slider volume = new() { Minimum = 0, Maximum = 1, Width = 90, Value = 0.78, VerticalAlignment = VerticalAlignment.Center };
    private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private readonly Border caption;
    private readonly TextBlock captionText;
    private readonly StackPanel audioCover;
    private readonly Button play;
    private readonly Button back;
    private readonly Button forward;
    private readonly Button mute;
    private readonly Button compatible;
    private readonly Button fullscreen;
    private readonly Button? clip;
    private readonly Button? export;
    private readonly Button? frame;
    private readonly Button? rotate;
    private readonly Button? subtitlesMenu;
    private readonly Button? cancel;
    private readonly WrapPanel range = new() { Margin = new Thickness(12, 0, 12, 6), Visibility = Visibility.Collapsed };
    private readonly TextBox start;
    private readonly TextBox end;
    private readonly Button sample;
    private readonly RotateTransform rotation = new();
    private readonly string source;
    private bool video;
    private bool opened;
    private bool ready;
    private bool playing;
    private bool resumeOnLoad;
    private bool disposed;
    private bool syncing;
    private bool failed;
    private double duration;
    private double position;
    private double? stopAt;
    private CancellationTokenSource? job;
    private MediaSubtitles? subtitles;
    private string? subtitlePath;
    private bool captionsEnabled = true;
    private string? playbackCopy;
    private Edits saved = new("", "", 0);

    readonly string extension;
    readonly Image decoded=new(){Stretch=Stretch.Uniform,IsHitTestVisible=false,Visibility=Visibility.Collapsed};
    VideoStream? stream;
    MediaTools.Metadata metadata;
    double playbackRate=1;
    public MediaView(string path, bool preview,string format) : base(path, preview)
    {
        source = Path.GetFullPath(path);
        extension = format;
        video = IsVideoExtension(extension);

        play = Tool("播放", TogglePlayback, "空格");
        back = Tool("−5 秒", () => MoveTo(position - 5));
        forward = Tool("+5 秒", () => MoveTo(position + 5));
        Tools.Children.Add(Commands.Split());
        mute = Tool("静音", ToggleMute);
        volume.ValueChanged += (_, _) =>
        {
            player.Volume = volume.Value;
            if (volume.Value > 0) player.IsMuted = false;
            UpdateMute();
        };
        AutomationProperties.SetName(volume, "音量");
        Tools.Children.Add(volume);

        var speed = new ComboBox { MinWidth = 75, Margin = new Thickness(9, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (double rate in new[] { 0.5, 0.75, 1, 1.25, 1.5, 1.75, 2 })
            speed.Items.Add(new ComboBoxItem { Content = rate.ToString("0.##", CultureInfo.CurrentCulture) + "×", Tag = rate });
        speed.SelectedIndex = 2;
        speed.SelectionChanged += (_, _) =>
        {
            if (speed.SelectedItem is ComboBoxItem { Tag: double value }){
                playbackRate=value;
                if(stream==null)player.SpeedRatio=value;
                else if(playing)stream.Seek(position,true,value);
            }
        };
        AutomationProperties.SetName(speed, "播放速度");
        Tools.Children.Add(speed);
        fullscreen = Tool("全屏", ToggleFullscreen, "双击视频");
        compatible = Tool("兼容播放", () => _ = CreateCompatibleCopy(), "将该文件转换为临时播放副本");
        compatible.Visibility = Visibility.Collapsed;
        SetIcon(play, "\uE768", "播放");
        SetIcon(back, "\uE100", "后退 5 秒");
        SetIcon(forward, "\uE101", "前进 5 秒");
        SetIcon(mute, "\uE767", "静音");
        SetIcon(fullscreen, "\uE740", "全屏");

        if (!Preview)
        {
            Tools.Children.Add(Commands.Split());
            clip = Tool("裁剪区间", ToggleRange);
            SetIcon(clip, "\uE8A7", "裁剪区间");
            rotate = Tool("顺时针旋转", () => Rotate());
            SetIcon(rotate, "\uE7AD", "顺时针旋转");
            subtitlesMenu = Tool("字幕", OpenSubtitlesMenu);
            SetIcon(subtitlesMenu, "\uE90A", "字幕");
            Tools.Children.Add(Commands.Split());
            export = Tool("导出副本", () => _ = SaveAsAsync());
            SetIcon(export, "\uE74E", "导出副本");
            frame = Tool("保存当前帧", () => _ = SaveFrame());
            SetIcon(frame, "\uE91B", "保存当前帧");
            cancel = Tool("取消处理", () => job?.Cancel());
        }

        start = TimeInput("开始时间");
        end = TimeInput("结束时间");
        range.Children.Add(TimeLabel("起点"));
        range.Children.Add(start);
        range.Children.Add(Ui.Action("用当前位置", () => start.Text = MarkTime(position)));
        range.Children.Add(TimeLabel("终点"));
        range.Children.Add(end);
        range.Children.Add(Ui.Action("用当前位置", () => end.Text = MarkTime(position)));
        sample = Ui.Action("播放选段", PlayRange);
        SetIcon(sample, "\uE768", "播放选段");
        range.Children.Add(sample);
        range.Children.Add(Ui.Action("重置区间", () => { start.Clear(); end.Clear(); }));
        start.TextChanged += (_, _) => { UpdateEdits(); PositionTrimThumbs(); };
        end.TextChanged += (_, _) => { UpdateEdits(); PositionTrimThumbs(); };

        var lower = new StackPanel();
        DockPanel.SetDock(lower, Dock.Bottom);
        lower.Children.Add(BuildTimeline());
        lower.Children.Add(range);
        Layout.Children.Add(lower);

        captionText = new TextBlock
        {
            Foreground = Brushes.White, FontSize = 19, FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap
        };
        caption = new Border
        {
            Child = captionText, Background = new SolidColorBrush(Color.FromArgb(185, 8, 12, 20)),
            CornerRadius = new CornerRadius(5), Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(24, 0, 24, 20),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false, Visibility = Visibility.Collapsed
        };
        audioCover = BuildAudioCover();
        player.LayoutTransform = rotation;
        screen.Children.Add(player);
        decoded.LayoutTransform=rotation;
        screen.Children.Add(decoded);
        screen.Children.Add(audioCover);
        screen.Children.Add(caption);
        screen.Focusable = true;
        screen.MouseLeftButtonDown += OnStageClick;
        screen.PreviewKeyDown += OnStageKey;
        stage.Children.Add(screen);
        Layout.Children.Add(stage);

        player.MediaOpened += OnOpened;
        player.MediaEnded += (_, _) =>
        {
            playing = false;
            clock.Stop();
            SetPosition(duration);
            UpdateControls();
        };
        player.MediaFailed += (_, _) =>
        {
            if(disposed || stream!=null)return;
            failed = true;
            ready = false;
            playing = false;
            clock.Stop();
            Notice(playbackCopy is null && MediaTools.Available ? "系统解码器无法播放该文件。可尝试兼容播放。" : "无法播放该文件。");
            UpdateControls();
        };
        clock.Tick += (_, _) => SyncPosition();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        UpdateStage();
        UpdateControls();

        trimTrack.Children.Add(trimSelection);
        trimTrack.Children.Add(trimStartThumb);
        trimTrack.Children.Add(trimEndThumb);
        trimStartThumb.DragDelta += (_, e) => MoveTrimThumb(trimStartThumb, e.HorizontalChange);
        trimEndThumb.DragDelta += (_, e) => MoveTrimThumb(trimEndThumb, e.HorizontalChange);
        trimTrack.SizeChanged += (_, _) => PositionTrimThumbs();
        trimTrack.MouseLeftButtonDown += (_, e) =>
        {
            if (duration <= 0 || trimTrack.ActualWidth <= 0 || e.OriginalSource is Thumb) return;
            MoveTo(Math.Clamp(e.GetPosition(trimTrack).X / trimTrack.ActualWidth * duration, 0, duration));
            e.Handled = true;
        };
    }

    private Grid BuildTimeline()
    {
        var seekBar = new Grid { Margin = new Thickness(14, 5, 14, 6) };
        seekBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 42 });
        seekBar.ColumnDefinitions.Add(new ColumnDefinition());
        seekBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 42 });
        durationLabel.HorizontalAlignment = HorizontalAlignment.Right;
        currentLabel.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        durationLabel.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Grid.SetColumn(timeline, 1);
        Grid.SetColumn(trimTrack, 1);
        Grid.SetColumn(durationLabel, 2);
        AutomationProperties.SetName(timeline, "播放进度");
        timeline.ValueChanged += (_, _) => { if (!syncing) MoveTo(timeline.Value); };
        seekBar.Children.Add(currentLabel);
        seekBar.Children.Add(timeline);
        seekBar.Children.Add(trimTrack);
        seekBar.Children.Add(durationLabel);
        return seekBar;
    }

    private StackPanel BuildAudioCover()
    {
        var icon = Ui.Glyph("\uE8D6", 48);
        icon.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        var title = Ui.Label(Path.GetFileName(source), 19, FontWeights.SemiBold);
        title.TextAlignment = TextAlignment.Center;
        title.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        title.Margin = new Thickness(0, 16, 0, 4);
        var format = Ui.Label(extension.TrimStart('.').ToUpperInvariant(), 12);
        format.TextAlignment = TextAlignment.Center;
        format.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        var cover = new StackPanel
        {
            MaxWidth = 480, Margin = new Thickness(18), VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center, IsHitTestVisible = false
        };
        cover.Children.Add(icon);
        cover.Children.Add(title);
        cover.Children.Add(format);
        return cover;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (disposed) return;
        if (opened)
        {
            if (ready)
            {
                MoveTo(position, resetRange: false);
                if (resumeOnLoad) Play();
            }
            return;
        }

        opened = true;
        if (MediaTools.CanProbe) await Run(ProbeSource);
        if(disposed)return;
        if(stream==null)Open(source);
        if (!Preview && video) await Run(LoadAssociatedSubtitles);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        resumeOnLoad = playing;
        Pause();
    }

    private async Task ProbeSource()
    {
        try
        {
            var details = await MediaTools.ReadMetadata(source, Lifetime.Token);
            if (disposed) return;
            metadata=details;
            if (details.HasVideo || details.HasAudio) video = details.HasVideo;
            if(video && MediaTools.Available && details.Width>0 && details.Height>0){
                stream=new VideoStream(source,details,decoded,()=>{
                    playing=false;clock.Stop();
                    SetPosition(duration>0?duration:stream?.Position??position);
                    UpdateControls();
                },message=>{
                    if(disposed)return;
                    System.Diagnostics.Debug.WriteLine(message);
                    playing=false;clock.Stop();
                    stream?.Dispose();stream=null;
                    decoded.Visibility=Visibility.Collapsed;
                    player.Visibility=Visibility.Visible;
                    Open(source);
                });
                stream.Volume(player.IsMuted?0:volume.Value);
                decoded.Visibility=Visibility.Visible;player.Visibility=Visibility.Collapsed;
                durationLabel.ToolTip=details.Description;
                var info=Ui.Icon("\uE946","视频信息",()=>Notice(Status.Text==details.Description?"":details.Description));
                Tools.Children.Add(info);
                ready=true;
                ReportSize(new Size(details.Width,details.Height));
                if(IsLoaded)stream.Seek(0,false,playbackRate);
            }
            if (duration <= 0) SetDuration(details.Seconds);
            UpdateStage();
            UpdateControls();
        }
        catch (IOException) { }
    }

    private void Open(string path)
    {
        ready = false;
        failed = false;
        player.Source = new Uri(path, UriKind.Absolute);
        player.Pause();
        UpdateControls();
    }

    private void OnOpened(object? sender, RoutedEventArgs e)
    {
        if (disposed) return;
        ready = true;
        if (player.NaturalVideoWidth > 0 && player.NaturalVideoHeight > 0)
        {
            video = true;
            ReportSize(new Size(player.NaturalVideoWidth,player.NaturalVideoHeight));
        }
        if (player.NaturalDuration.HasTimeSpan) SetDuration(player.NaturalDuration.TimeSpan.TotalSeconds);
        MoveTo(position, resetRange: false);
        player.Pause();
        Notice("");
        UpdateStage();
        UpdateControls();
    }

    private void SetDuration(double seconds)
    {
        duration = Math.Max(0, seconds);
        syncing = true;
        timeline.Maximum = Math.Max(duration, 0.001);
        syncing = false;
        durationLabel.Text = duration > 0 ? ClockTime(duration) : "—";
        if (trimRequested && duration > 0) BeginTrimming();
    }

    private void UpdateStage()
    {
        audioCover.Visibility = video ? Visibility.Collapsed : Visibility.Visible;
        if (video) screen.Background = new SolidColorBrush(Color.FromRgb(17, 23, 32));
        else screen.SetResourceReference(BackgroundProperty, "Canvas");
    }

    private void UpdateControls()
    {
        bool editable = !Preview && job is null;
        bool canExport = editable && MediaTools.Available;
        SetIcon(play, playing ? "\uE769" : "\uE768", playing ? "暂停" : "播放");
        play.IsEnabled = ready;
        back.IsEnabled = forward.IsEnabled = timeline.IsEnabled = ready && duration > 0;
        fullscreen.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        fullscreen.IsEnabled = ready;
        compatible.Visibility = failed && playbackCopy is null && MediaTools.Available ? Visibility.Visible : Visibility.Collapsed;
        compatible.IsEnabled = job is null;
        if (clip is null) return;
        clip.IsEnabled = editable && duration > 0;
        sample.IsEnabled = ready && duration > 0 && job is null;
        rotate!.Visibility = subtitlesMenu!.Visibility = frame!.Visibility = video ? Visibility.Visible : Visibility.Collapsed;
        rotate.IsEnabled = editable;
        subtitlesMenu.IsEnabled = job is null;
        frame.IsEnabled = canExport && video && duration > 0;
        export!.IsEnabled = canExport && duration > 0;
        string? tip = MediaTools.Available ? null : "导出需要本机 FFmpeg";
        export.ToolTip = tip ?? "导出选段";
        frame.ToolTip = tip ?? "保存当前帧";
        ToolTipService.SetShowOnDisabled(export, true);
        ToolTipService.SetShowOnDisabled(frame, true);
        cancel!.Visibility = job is null ? Visibility.Collapsed : Visibility.Visible;
        range.IsEnabled = job is null;
        trimTrack.Visibility = range.Visibility;
        PositionTrimThumbs();
    }

    private void TogglePlayback()
    {
        if (playing) Pause();
        else
        {
            if (duration > 0 && position >= duration - 0.02) MoveTo(0);
            Play();
        }
    }

    private void Play()
    {
        if (!ready || disposed || !IsLoaded) return;
        if(stream!=null)stream.Seek(position,true,playbackRate);
        else player.Play();
        playing = true;
        clock.Start();
        UpdateControls();
    }

    private void Pause()
    {
        if (ready)
        {
            if(stream!=null)stream.Stop();else player.Pause();
            if (playing) SyncPosition();
        }
        playing = false;
        clock.Stop();
        UpdateControls();
    }

    private void SyncPosition()
    {
        if (!ready) return;
        double value = stream?.Position??player.Position.TotalSeconds;
        if (stopAt is double endTime && value >= endTime)
        {
            stopAt = null;
            if(stream!=null)stream.Stop();else player.Pause();
            playing = false;
            clock.Stop();
            MoveTo(endTime, resetRange: false);
            UpdateControls();
            return;
        }
        SetPosition(value);
    }

    private void MoveTo(double seconds, bool resetRange = true)
    {
        double target = Math.Clamp(seconds, 0, Math.Max(duration, 0));
        if (resetRange) stopAt = null;
        if(ready && stream!=null)stream.Seek(target,playing,playbackRate,debounce:true);
        else if (ready) player.Position = TimeSpan.FromSeconds(target);
        SetPosition(target);
    }

    private void SetPosition(double seconds)
    {
        position = Math.Max(0, seconds);
        syncing = true;
        timeline.Value = Math.Min(position, timeline.Maximum);
        syncing = false;
        currentLabel.Text = ClockTime(position);
        UpdateCaption();
    }

    private void ToggleMute()
    {
        bool nowMuted = player.IsMuted || player.Volume <= 0;
        player.IsMuted = !nowMuted;
        if (nowMuted && player.Volume <= 0) volume.Value = 0.78;
        UpdateMute();
    }

    private void UpdateMute()
    {
        stream?.Volume(player.IsMuted?0:volume.Value);
        SetIcon(mute, player.IsMuted || player.Volume <= 0 ? "\uE74F" : "\uE767", player.IsMuted || player.Volume <= 0 ? "取消静音" : "静音");
    }

    private bool trimRequested;
    internal bool IsTrimming => range.IsVisible && trimTrack.IsVisible;
    private void ToggleRange()
    {
        if (range.Visibility == Visibility.Visible)
        {
            range.Visibility = trimTrack.Visibility = Visibility.Collapsed;
            return;
        }
        BeginTrimming();
    }

    internal void BeginTrimming()
    {
        if (Preview) return;
        trimRequested = duration <= 0;
        if (trimRequested) return;
        if (string.IsNullOrWhiteSpace(start.Text)) start.Text = MarkTime(position);
        if (string.IsNullOrWhiteSpace(end.Text)) end.Text = MarkTime(duration);
        range.Visibility = Visibility.Visible;
        trimTrack.Visibility = Visibility.Visible;
        PositionTrimThumbs();
        start.Focus();
        start.SelectAll();
        UpdateControls();
    }

    private static Thumb CreateTrimThumb(string name)
    {
        var thumb = new Thumb { Width = 12, Height = 22, Background = new SolidColorBrush(Color.FromRgb(255, 191, 0)), Cursor = Cursors.SizeWE, ToolTip = name };
        AutomationProperties.SetName(thumb, name);
        return thumb;
    }

    private void MoveTrimThumb(Thumb thumb, double delta)
    {
        if (duration <= 0 || trimTrack.ActualWidth <= 0) return;
        double value = thumb == trimStartThumb ? ParseTrim(start.Text, 0) : ParseTrim(end.Text, duration);
        value = Math.Clamp(value + delta / trimTrack.ActualWidth * duration, 0, duration);
        if (thumb == trimStartThumb)
        {
            double endValue = ParseTrim(end.Text, duration);
            start.Text = MarkTime(Math.Min(value, Math.Max(0, endValue - 0.01)));
        }
        else
        {
            double startValue = ParseTrim(start.Text, 0);
            end.Text = MarkTime(Math.Max(value, Math.Min(duration, startValue + 0.01)));
        }
        PositionTrimThumbs();
    }

    private void PositionTrimThumbs()
    {
        if (duration <= 0 || trimTrack.ActualWidth <= 0) return;
        double first = ParseTrim(start.Text, 0);
        double last = ParseTrim(end.Text, duration);
        double width = trimTrack.ActualWidth;
        double x1 = Math.Clamp(first / duration * width, 0, width);
        double x2 = Math.Clamp(last / duration * width, x1, width);
        Canvas.SetLeft(trimStartThumb, x1 - trimStartThumb.Width / 2);
        Canvas.SetLeft(trimEndThumb, x2 - trimEndThumb.Width / 2);
        Canvas.SetTop(trimStartThumb, 0);
        Canvas.SetTop(trimEndThumb, 0);
        Canvas.SetLeft(trimSelection, x1);
        Canvas.SetTop(trimSelection, (trimTrack.ActualHeight - trimSelection.Height) / 2);
        trimSelection.Width = Math.Max(0, x2 - x1);
    }

    private static double ParseTrim(string text, double fallback)
        => MediaSubtitles.TrySeconds(text, out double value) && double.IsFinite(value) ? value : fallback;

    private void PlayRange()
    {
        if (!TryRange(out double first, out double last)) return;
        MoveTo(first, resetRange: false);
        stopAt = last;
        Play();
    }

    private bool TryRange(out double first, out double last)
    {
        first = 0;
        last = duration;
        if ((!string.IsNullOrWhiteSpace(start.Text) && !MediaSubtitles.TrySeconds(start.Text, out first))
            || (!string.IsNullOrWhiteSpace(end.Text) && !MediaSubtitles.TrySeconds(end.Text, out last))
            || last - first < 0.001 || last > duration + 0.001)
        {
            Notice("请输入有效的裁剪起止时间。支持秒数和时:分:秒。");
            return false;
        }
        last = Math.Min(last, duration);
        return true;
    }

    private void Rotate()
    {
        rotation.Angle = ((int)rotation.Angle + 90) % 360;
        UpdateEdits();
    }

    private Edits CurrentEdits() => new(
        ParseTrim(start.Text, -1) == 0 ? "" : start.Text.Trim(),
        Math.Abs(ParseTrim(end.Text, -1) - duration) < .001 ? "" : end.Text.Trim(),
        (int)rotation.Angle);
    private void UpdateEdits() { if (!Preview) Changed(CurrentEdits() != saved); }

    public override async Task<bool> SaveAsAsync()
    {
        if (Preview || disposed || job is not null || !MediaTools.Available || duration <= 0 || !TryRange(out double first, out double last))
            return false;
        var edits = CurrentEdits();
        string extension = video ? ".mp4" : ".wav";
        string? destination = SavePath("导出选段", video ? "MP4 视频|*.mp4" : "WAV 音频|*.wav", "-选段", extension);
        if (destination is null) return false;
        bool result = await Process("正在导出选段…",
            token => MediaTools.ExportClip(source, destination, video, first, last, edits.Rotation, token,video?metadata.Filter:""));
        if (result)
        {
            saved = edits;
            UpdateEdits();
            Notice("已保存 " + Path.GetFileName(destination));
        }
        return result;
    }

    private async Task SaveFrame()
    {
        if (job is not null || !MediaTools.Available || !video || duration <= 0) return;
        double frameTime = Math.Clamp(position, 0, Math.Max(0, duration - 0.05));
        string? destination = SavePath("保存当前帧", "PNG 图像|*.png", "-" + MarkTime(frameTime).Replace(':', '-'), ".png");
        if (destination is null) return;
        if (await Process("正在保存当前帧…", token => MediaTools.ExportFrame(source, destination, frameTime, (int)rotation.Angle, token,metadata.Filter)))
            Notice("已保存 " + Path.GetFileName(destination));
    }

    private string? SavePath(string title, string filter, string suffix, string extension)
    {
        var dialog = new SaveFileDialog
        {
            Title = title, FileName = Path.GetFileNameWithoutExtension(source) + suffix + extension,
            Filter = filter, DefaultExt = extension, AddExtension = true, OverwritePrompt = true
        };
        return dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
    }

    private async Task CreateCompatibleCopy()
    {
        if (job is not null || playbackCopy is not null || !MediaTools.Available) return;
        string path = Path.Combine(Path.GetTempPath(), $"ve-playback-{Guid.NewGuid():N}{(video ? ".mp4" : ".wav")}");
        if (await Process("正在生成临时播放副本…", token => MediaTools.CreatePlaybackCopy(source, path, video, token)))
        {
            playbackCopy = path;
            Open(path);
        }
        else TryDelete(path);
    }

    private async Task<bool> Process(string message, Func<CancellationToken, Task> action)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Lifetime.Token);
        job = cancellation;
        Notice(message);
        UpdateControls();
        try
        {
            await action(cancellation.Token);
            return !disposed;
        }
        catch (OperationCanceledException)
        {
            if (!disposed) Notice("已取消");
            return false;
        }
        catch (Exception error)
        {
            if (!disposed) Notice(error.Message);
            return false;
        }
        finally
        {
            job = null;
            if (!disposed) UpdateControls();
        }
    }

    private async Task LoadAssociatedSubtitles()
    {
        string srt = Path.ChangeExtension(source, ".srt");
        string vtt = Path.ChangeExtension(source, ".vtt");
        string? path = File.Exists(srt) ? srt : File.Exists(vtt) ? vtt : null;
        if (path is not null) await LoadSubtitles(path);
    }

    private async Task LoadSubtitles(string path)
    {
        var parsed = await MediaSubtitles.Read(path, Lifetime.Token);
        if (disposed) return;
        subtitles = parsed;
        subtitlePath = path;
        captionsEnabled = true;
        UpdateCaption();
    }

    private void OpenSubtitlesMenu()
    {
        var menu = new ContextMenu { PlacementTarget = subtitlesMenu };
        var import = new MenuItem { Header = "载入 SRT / WebVTT…" };
        import.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Title = "打开字幕", Filter = "字幕|*.srt;*.vtt" };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true) _ = Run(() => LoadSubtitles(dialog.FileName));
        };
        menu.Items.Add(import);
        if (subtitles is not null)
        {
            var enabled = new MenuItem { Header = Path.GetFileName(subtitlePath), IsCheckable = true, IsChecked = captionsEnabled };
            enabled.Click += (_, _) => { captionsEnabled = enabled.IsChecked; UpdateCaption(); };
            menu.Items.Add(enabled);
        }
        menu.IsOpen = true;
    }

    private void UpdateCaption()
    {
        string text = captionsEnabled ? subtitles?.At(position) ?? "" : "";
        if (captionText.Text != text) captionText.Text = text;
        caption.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnStageClick(object sender, MouseButtonEventArgs e)
    {
        screen.Focus();
        if (e.ClickCount == 2 && video && ready) ToggleFullscreen();
    }

    private void OnStageKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space) { TogglePlayback(); e.Handled = true; }

        else if (!Preview && e.Key is Key.Left or Key.Right)
        {
            MoveTo(position + (e.Key == Key.Left ? -5 : 5));
            e.Handled = true;
        }
    }

    private void ToggleFullscreen()
    {
        if (!video || !ready) return;
        if (Window.GetWindow(this) is Workspace workspace) workspace.ToggleMediaFullscreen();
    }

    public override void Dispose()
    {
        if (disposed) return;
        disposed = true;
        clock.Stop();
        stream?.Dispose();stream=null;
        player.Close();
        player.Source = null;
        base.Dispose();
        if (playbackCopy is not null) TryDelete(playbackCopy);
    }

    private static TextBox TimeInput(string label)
    {
        var input = new TextBox { Width = 95, Margin = new Thickness(3, 0, 4, 0), VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "可输入秒数或时:分:秒。留空使用文件边界。" };
        AutomationProperties.SetName(input, label);
        return input;
    }

    private static TextBlock TimeLabel(string label)
    {
        var text = Ui.Label(label, 12);
        text.Margin = new Thickness(7, 0, 0, 0);
        return text;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string ClockTime(double seconds) => TimeSpan.FromSeconds(seconds).ToString(seconds < 3600 ? @"m\:ss" : @"h\:mm\:ss");
    private static string MarkTime(double seconds) => TimeSpan.FromSeconds(seconds).ToString(seconds < 3600 ? @"m\:ss\.fff" : @"h\:mm\:ss\.fff");
    private static bool IsVideoExtension(string extension) => extension is
        ".mp4" or ".m4v" or ".mov" or ".wmv" or ".webm" or ".mkv" or ".avi" or ".mpeg" or ".mpg" or ".ogv" or ".ts" or ".m2ts" or ".h264" or ".hevc";

    private static void SetIcon(Button button, string glyph, string label)
    {
        button.Content = EditorSymbols.Icon(label,glyph);
        button.ToolTip = label;
        AutomationProperties.SetName(button, label);
        button.Padding = new Thickness(8, 5, 8, 5);
    }
}
