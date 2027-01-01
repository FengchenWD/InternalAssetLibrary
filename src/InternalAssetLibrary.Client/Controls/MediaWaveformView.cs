using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace InternalAssetLibrary.Client.Controls;

// Displays an existing FFmpeg-generated waveform; never invents waveform samples.
public sealed class MediaWaveformView : Control
{
    public static readonly StyledProperty<IImage?> SourceProperty = AvaloniaProperty.Register<MediaWaveformView, IImage?>(nameof(Source));
    public static readonly StyledProperty<double> PositionProperty = AvaloniaProperty.Register<MediaWaveformView, double>(nameof(Position));
    public static readonly StyledProperty<string> MessageProperty = AvaloniaProperty.Register<MediaWaveformView, string>(nameof(Message), "正在生成音频波形…");
    static MediaWaveformView() => AffectsRender<MediaWaveformView>(SourceProperty, PositionProperty, MessageProperty, DurationSecondsProperty);
    public IImage? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public double Position { get => GetValue(PositionProperty); set => SetValue(PositionProperty, value); }
    public string Message { get => GetValue(MessageProperty); set => SetValue(MessageProperty, value); }
    public static readonly StyledProperty<double> DurationSecondsProperty =
        AvaloniaProperty.Register<MediaWaveformView, double>(nameof(DurationSeconds));
    public double DurationSeconds { get => GetValue(DurationSecondsProperty); set => SetValue(DurationSecondsProperty, value); }

    public event EventHandler<double>? SeekRequested;
    internal Func<bool>? SelectionActive { get; set; }
    public bool IsSeeking { get; private set; }
    private bool Inline => Classes.Contains("sample");
    private double Inset => Inline ? 2 : 12;
    private double? _pointer;
    private static readonly IBrush Track = new SolidColorBrush(Color.Parse("#151E27"));
    private static readonly IBrush Played = new SolidColorBrush(Color.Parse("#2753CCEC"));
    private static readonly Pen Head = new(Brushes.White, 2);
    private static readonly Pen Guide = new(Brushes.LightSkyBlue, 1);

    public MediaWaveformView()
    {
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Hand);
    }

    public override void Render(DrawingContext context)
    {
        var inset = Inset;
        var width = Bounds.Width - 2 * inset;
        if (width <= 0 || Bounds.Height <= inset * 2) return;
        context.FillRectangle(Track, new Rect(Bounds.Size), Inline ? 4 : 0);
        if (Source is { } image)
        {
            var rect = new Rect(inset, inset, width, Bounds.Height - 2 * inset);
            context.DrawImage(image, new Rect(image.Size), rect);
            var progress = Math.Clamp(Position, 0, 1) * width;
            if (progress > 0)
            {
                context.FillRectangle(Played, new Rect(inset, inset, progress, rect.Height));
                context.DrawLine(Head, new Point(inset + progress, 2), new Point(inset + progress, Bounds.Height - 2));
            }
        }
        else if (!string.IsNullOrEmpty(Message))
        {
            var text = new FormattedText(Message, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, Typeface.Default, 13, Brushes.LightGray);
            context.DrawText(text, new Point(Math.Max(8, (Bounds.Width - text.Width) / 2), Math.Max(8, (Bounds.Height - text.Height) / 2)));
        }
        else
            context.DrawLine(Guide, new Point(inset, Bounds.Height / 2), new Point(width + inset, Bounds.Height / 2));

        if (!Inline || _pointer is not { } fraction || SelectionActive?.Invoke() == true) return;
        var x = inset + fraction * width;
        context.DrawLine(Guide, new Point(x, 0), new Point(x, Bounds.Height));
        if (DurationSeconds <= 0 || width < 85) return;
        var time = TimeSpan.FromSeconds(fraction * DurationSeconds);
        var label = new FormattedText($"{(int)time.TotalMinutes:00}:{time.Seconds:00}.{time.Milliseconds:000}",
            CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, Brushes.White);
        var left = x + label.Width + 16 <= Bounds.Width ? x + 5 : x - label.Width - 13;
        context.FillRectangle(Track, new Rect(left, 1, label.Width + 8, label.Height + 4), 3);
        context.DrawText(label, new Point(left + 4, 3));
    }

    private double Fraction(PointerEventArgs e) =>
        Math.Clamp((e.GetPosition(this).X - Inset) / Math.Max(1, Bounds.Width - 2 * Inset), 0, 1);

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (Inline && (SelectionActive?.Invoke() == true || (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0)) return;
        Focus();
        e.Pointer.Capture(this);
        IsSeeking = true;
        if (Inline) Position = Fraction(e);
        else SeekRequested?.Invoke(this, Fraction(e));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (Inline)
        {
            _pointer = Fraction(e);
            InvalidateVisual();
        }
        if (!ReferenceEquals(e.Pointer.Captured, this)) return;
        if (Inline) Position = Fraction(e);
        else SeekRequested?.Invoke(this, Fraction(e));
        e.Handled = true;
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _pointer = null;
        InvalidateVisual();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        IsSeeking = false;
        base.OnPointerCaptureLost(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!ReferenceEquals(e.Pointer.Captured, this)) return;
        var fraction = Fraction(e);
        e.Pointer.Capture(null);
        e.Handled = true;
        SeekRequested?.Invoke(this, fraction);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (SelectionActive?.Invoke() == true) return;
        var forward = Services.ShortcutRuntime.Matches("wave.forward", e);
        if (!forward && !Services.ShortcutRuntime.Matches("wave.backward", e)) return;
        SeekRequested?.Invoke(this, Math.Clamp(Position + (forward ? .01 : -.01), 0, 1));
        e.Handled = true;
    }
}
