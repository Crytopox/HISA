using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Hisa.App;

public partial class SplashWindow : Window
{
    private const double TrackWidth = 300;
    private const double ShimmerWidth = 75;
    private static readonly TimeSpan ShimmerPeriod = TimeSpan.FromSeconds(1.6);

    // The bar eases toward the reported stage, but never faster than a full sweep in ~0.6 s,
    // so stages that finish back to back still read as a glide rather than a jump.
    private const double EaseFactorPerFrame = 0.16;
    private const double MaxFractionPerSecond = 2.0;
    // Startup work can hold the UI thread for a few hundred ms; let the next frame catch up part of that time.
    private const double MaxFrameSeconds = 0.25;

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly TranslateTransform _shimmerOffset;
    private readonly TaskCompletionSource _filled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TimeSpan _lastFrame;
    private double _target;
    private double _shown;
    private bool _animating;
    // Stage labels in the order reported; the visible label follows the bar, not the (possibly far ahead) target.
    private readonly List<(double Fraction, string Status)> _stages = [];
    private int _shownStage = -1;

    public SplashWindow()
    {
        InitializeComponent();
        SplashImage.Source = LoadArt();
        _shimmerOffset = (TranslateTransform)ProgressShimmer.RenderTransform!;
        Opened += (_, _) =>
        {
            // Driven by the render loop: one step per presented frame, and nothing at all once closed.
            _animating = true;
            _lastFrame = _clock.Elapsed;
            RequestAnimationFrame(_ => OnFrame());
        };
        Closed += (_, _) =>
        {
            _animating = false;
            _filled.TrySetResult();
            // Release the decoded art as soon as the splash is gone.
            var art = SplashImage.Source as Bitmap;
            SplashImage.Source = null;
            art?.Dispose();
        };
    }

    /// <summary>Moves the loading bar toward <paramref name="fraction"/> (never backwards) and shows the stage label. Safe from any thread.</summary>
    public void SetProgress(double fraction, string? status = null)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => SetProgress(fraction, status));
            return;
        }

        fraction = Math.Clamp(fraction, 0, 1);
        if (fraction < _target)
        {
            return;
        }

        _target = fraction;
        if (!string.IsNullOrWhiteSpace(status))
        {
            _stages.Add((fraction, status));
            if (_stages.Count == 1)
            {
                ShowStage(0);
            }
        }
    }

    /// <summary>The stage fraction the bar is heading to (0..1).</summary>
    public double Progress => _target;

    /// <summary>Completes once the bar has visibly reached 100% (or the splash closed).</summary>
    public Task WhenFilledAsync() => _filled.Task;

    private void OnFrame()
    {
        if (!_animating)
        {
            return;
        }

        var now = _clock.Elapsed;
        var dt = Math.Clamp((now - _lastFrame).TotalSeconds, 0, MaxFrameSeconds);
        _lastFrame = now;

        if (_shown < _target)
        {
            var step = Math.Min((_target - _shown) * EaseFactorPerFrame + 0.002, MaxFractionPerSecond * dt);
            _shown = Math.Min(_target, _shown + step);
            ProgressFill.Width = Math.Round(TrackWidth * _shown, 1);
            var stage = _shownStage;
            while (stage + 1 < _stages.Count && _stages[stage + 1].Fraction <= _shown + 0.0001)
            {
                stage++;
            }

            ShowStage(stage);
            if (_shown >= 1)
            {
                _filled.TrySetResult();
            }
        }

        // Highlight sweeping across the filled part of the bar (clipped by the fill), eased in and out.
        var phase = now.TotalSeconds % ShimmerPeriod.TotalSeconds / ShimmerPeriod.TotalSeconds;
        var eased = (1 - Math.Cos(Math.PI * phase)) / 2;
        _shimmerOffset.X = -ShimmerWidth + eased * (TrackWidth + ShimmerWidth);
        RequestAnimationFrame(_ => OnFrame());
    }

    private void ShowStage(int index)
    {
        if (index == _shownStage || index < 0)
        {
            return;
        }

        _shownStage = index;
        StatusText.Text = _stages[index].Status;
    }

    private static Bitmap? LoadArt()
    {
        try
        {
            // Decode the 2560x1440 art at 2x the window width: sharp on high-DPI screens, a quarter of the memory.
            using var stream = AssetLoader.Open(new Uri("avares://HISA/Assets/Brand/HISA-splash-2560x1440.webp"));
            return Bitmap.DecodeToWidth(stream, 1600, BitmapInterpolationMode.HighQuality);
        }
        catch
        {
            return null;
        }
    }
}
