using System.Globalization;
using DropPilot.App.Localization;

namespace DropPilot.App.ViewModels;

/// <summary>Times and quantities as text, in the interface language.</summary>
internal static class Format
{
    /// <summary>"45 min", "1 h 23 min", "2 h".</summary>
    public static string Minutes(int minutes)
    {
        if (minutes < 60)
        {
            return Loc.T("Time.Min", Math.Max(0, minutes));
        }

        var hours = minutes / 60;
        var rest = minutes % 60;
        return rest == 0 ? Loc.T("Time.Hour", hours) : Loc.T("Time.HourMin", hours, rest);
    }

    /// <summary>Rough duration: "3 d 4 h", "5 h 20 min", "12 min", "less than 1 min".</summary>
    public static string Span(TimeSpan span)
    {
        if (span < TimeSpan.FromMinutes(1))
        {
            return Loc.T("Time.LessThanMinute");
        }

        if (span.TotalDays >= 1)
        {
            var days = (int)span.TotalDays;
            return span.Hours == 0 ? Loc.T("Time.Day", days) : Loc.T("Time.DayHour", days, span.Hours);
        }

        if (span.TotalHours >= 1)
        {
            var hours = (int)span.TotalHours;
            return span.Minutes == 0 ? Loc.T("Time.Hour", hours) : Loc.T("Time.HourMin", hours, span.Minutes);
        }

        return Loc.T("Time.Min", span.Minutes);
    }

    /// <summary>"ends in 3 d 4 h" or "ended".</summary>
    public static string EndsIn(DateTimeOffset end, DateTimeOffset now) =>
        end <= now ? Loc.T("Time.Ended") : Loc.T("Time.EndsIn", Span(end - now));

    /// <summary>"starts in 2 h" or "already started".</summary>
    public static string StartsIn(DateTimeOffset start, DateTimeOffset now) =>
        start <= now ? Loc.T("Time.Started") : Loc.T("Time.StartsIn", Span(start - now));

    /// <summary>"just now", "40 s ago", "3 min ago", "2 h ago".</summary>
    public static string Ago(DateTimeOffset moment, DateTimeOffset now)
    {
        var elapsed = now - moment;
        if (elapsed < TimeSpan.FromSeconds(5))
        {
            return Loc.T("Time.JustNow");
        }

        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return Loc.T("Time.SecondsAgo", (int)elapsed.TotalSeconds);
        }

        if (elapsed < TimeSpan.FromHours(1))
        {
            return Loc.T("Time.MinutesAgo", (int)elapsed.TotalMinutes);
        }

        return elapsed < TimeSpan.FromDays(1)
            ? Loc.T("Time.HoursAgo", (int)elapsed.TotalHours)
            : Loc.T("Time.DaysAgo", (int)elapsed.TotalDays);
    }

    /// <summary>Time left on a countdown: "0:35", "12:05".</summary>
    public static string Countdown(TimeSpan left)
    {
        var seconds = Math.Max(0, (int)Math.Ceiling(left.TotalSeconds));
        return string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
    }

    /// <summary>Local time: "23:45".</summary>
    public static string Clock(DateTimeOffset moment) => moment.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Local date and time: "Dec 7, 13:59". The pattern comes from the language file.</summary>
    public static string Date(DateTimeOffset moment)
    {
        try
        {
            return moment.ToLocalTime().ToString(Loc.T("Format.Date"), Loc.Culture);
        }
        catch (FormatException)
        {
            return moment.ToLocalTime().ToString("g", Loc.Culture);
        }
    }

    /// <summary>A moment still to come: just the time if it is today, date and time otherwise.</summary>
    public static string When(DateTimeOffset moment, DateTimeOffset now) =>
        moment.ToLocalTime().Date == now.ToLocalTime().Date ? Clock(moment) : Date(moment);

    /// <summary>"12,345".</summary>
    public static string Number(int value) => value.ToString("N0", Loc.Culture);

    public static string Percent(double fraction) =>
        Loc.T("Format.Percent", (Math.Clamp(fraction, 0, 1) * 100).ToString("0", CultureInfo.InvariantCulture));

    public static string Bytes(long bytes) => bytes switch
    {
        < 1024 => string.Create(Loc.Culture, $"{bytes} B"),
        < 1024 * 1024 => string.Create(Loc.Culture, $"{bytes / 1024.0:0.#} KB"),
        _ => string.Create(Loc.Culture, $"{bytes / (1024.0 * 1024.0):0.#} MB"),
    };

    /// <summary>Whole number that never depends on the language (positions, counters).</summary>
    public static string Plain(int value) => value.ToString(CultureInfo.InvariantCulture);
}
