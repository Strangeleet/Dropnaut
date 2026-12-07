using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Dropnaut.App.Controls;

/// <summary>
/// Gives a control a short wiggle every so often, to draw the eye to it. It is not an animation
/// that runs all the time: between wiggles nothing is drawn again, and none starts while the
/// window is hidden or minimized, or when Windows is set to show no animations.
/// </summary>
public static class Nudge
{
    /// <summary>How long to wait between wiggles. Zero, the default, means none.</summary>
    public static readonly AttachedProperty<TimeSpan> EveryProperty =
        AvaloniaProperty.RegisterAttached<Control, TimeSpan>("Every", typeof(Nudge));

    private static readonly AttachedProperty<DispatcherTimer?> TimerProperty =
        AvaloniaProperty.RegisterAttached<Control, DispatcherTimer?>("Timer", typeof(Nudge));

    /// <summary>The first wiggle comes this soon after the control appears, so it is seen once.</summary>
    private static readonly TimeSpan FirstAfter = TimeSpan.FromSeconds(3);

    private static readonly Animation Wiggle = new()
    {
        Duration = TimeSpan.FromSeconds(0.9),
        Easing = new SineEaseInOut(),
        Children =
        {
            Frame(0, 0, 1),
            Frame(0.16, -14, 1.18),
            Frame(0.36, 12, 1.18),
            Frame(0.56, -9, 1.14),
            Frame(0.76, 6, 1.07),
            Frame(1, 0, 1),
        },
    };

    static Nudge()
    {
        EveryProperty.Changed.AddClassHandler<Control>((control, _) => Apply(control));
    }

    public static TimeSpan GetEvery(Control control) => control.GetValue(EveryProperty);

    public static void SetEvery(Control control, TimeSpan value) => control.SetValue(EveryProperty, value);

    private static void Apply(Control control)
    {
        control.AttachedToVisualTree -= OnAttached;
        control.DetachedFromVisualTree -= OnDetached;
        Stop(control);
        if (GetEvery(control) <= TimeSpan.Zero)
        {
            return;
        }

        control.AttachedToVisualTree += OnAttached;
        control.DetachedFromVisualTree += OnDetached;
        if (control.IsAttachedToVisualTree())
        {
            Start(control);
        }
    }

    private static void OnAttached(object? sender, VisualTreeAttachmentEventArgs e) => Start((Control)sender!);

    private static void OnDetached(object? sender, VisualTreeAttachmentEventArgs e) => Stop((Control)sender!);

    private static void Start(Control control)
    {
        Stop(control);
        var every = GetEvery(control);
        var timer = new DispatcherTimer { Interval = every < FirstAfter ? every : FirstAfter };
        timer.Tick += (_, _) =>
        {
            timer.Interval = every;
            if (CanBeSeen(control) && AnimationsAreOn())
            {
                _ = Wiggle.RunAsync(control);
            }
        };
        control.SetValue(TimerProperty, timer);
        timer.Start();
    }

    private static void Stop(Control control)
    {
        control.GetValue(TimerProperty)?.Stop();
        control.ClearValue(TimerProperty);
    }

    private static bool CanBeSeen(Control control) =>
        control.IsEffectivelyVisible
        && TopLevel.GetTopLevel(control) is Window { IsVisible: true, WindowState: not WindowState.Minimized };

    private static KeyFrame Frame(double cue, double angle, double scale) => new()
    {
        Cue = new Cue(cue),
        Setters =
        {
            new Setter(RotateTransform.AngleProperty, angle),
            new Setter(ScaleTransform.ScaleXProperty, scale),
            new Setter(ScaleTransform.ScaleYProperty, scale),
        },
    };

    /// <summary>Whether the person has left "Animation effects" on in Windows.</summary>
    private static bool AnimationsAreOn()
    {
        const uint GetClientAreaAnimation = 0x1042;
        var on = 1;
        return SystemParametersInfoW(GetClientAreaAnimation, 0, ref on, 0) == 0 || on != 0;
    }

    // A signature that needs no marshalling: no unsafe code and no runtime code generation required.
    [DllImport("user32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int SystemParametersInfoW(uint action, uint parameter, ref int value, uint change);
}
