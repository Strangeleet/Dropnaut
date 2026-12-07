using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace DropPilot.App.Controls;

/// <summary>
/// Lightweight progress bar with rounded ends. <see cref="Value"/> ranges from 0 to 100, and the
/// fill keeps the bar's full gradient even when only partly filled.
/// </summary>
public sealed class MeterBar : Control
{
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<MeterBar, double>(nameof(Value));

    public static readonly StyledProperty<IBrush?> FillProperty =
        AvaloniaProperty.Register<MeterBar, IBrush?>(nameof(Fill));

    public static readonly StyledProperty<IBrush?> TrackProperty =
        AvaloniaProperty.Register<MeterBar, IBrush?>(nameof(Track));

    static MeterBar()
    {
        AffectsRender<MeterBar>(ValueProperty, FillProperty, TrackProperty);
        HeightProperty.OverrideDefaultValue<MeterBar>(8);
    }

    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public IBrush? Fill
    {
        get => GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    public IBrush? Track
    {
        get => GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        var radius = bounds.Height / 2;
        if (Track is { } track)
        {
            context.DrawRectangle(track, null, new RoundedRect(bounds, radius));
        }

        var fraction = double.IsFinite(Value) ? Math.Clamp(Value / 100.0, 0, 1) : 0;
        if (fraction <= 0 || Fill is not { } fill)
        {
            return;
        }

        var width = Math.Min(bounds.Width, Math.Max(bounds.Height, bounds.Width * fraction));
        using (context.PushClip(new RoundedRect(new Rect(0, 0, width, bounds.Height), radius)))
        {
            context.DrawRectangle(fill, null, bounds);
        }
    }
}
