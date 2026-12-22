using System.Globalization;
using ServerMonitor.Core.History;

namespace ServerMonitor.App.ViewModels;

/// <summary>One X-axis mark: where it sits along the range (0 = start, 1 = end) and its text.</summary>
public sealed record HistoryAxisTick(double Fraction, string Label);

/// <summary>
/// Pure, deterministic text helpers for the History screen (UI.3): axis labels (D-UI3-4), the period
/// footer and the culture used to format them. Every format string comes from the caller (resw), so the
/// helper owns only the arithmetic and the time-zone conversion and is unit-testable without any UI.
/// </summary>
public static class HistoryPresentation
{
    /// <summary>TimeZoneInfo limits every UTC offset to +-14 h.</summary>
    private static readonly TimeSpan MaxUtcOffset = TimeSpan.FromHours(14);

    /// <summary>The fixed 0–100 % Y axis, top to bottom (the chart scale never auto-zooms, spec §45).</summary>
    public static IReadOnlyList<string> YAxisLabels(CultureInfo culture) =>
    [
        100.ToString(culture),
        50.ToString(culture),
        0.ToString(culture)
    ];

    /// <summary>
    /// The culture dates are formatted in: the explicit UI language when one is set (so the month names
    /// match the resw copy), otherwise the current UI culture. ICU abbreviates pt months with a trailing
    /// dot ("set."); the Figma copy is "28 set 2026", so the clone drops that dot. en-US is unaffected.
    /// </summary>
    public static CultureInfo FormatCulture(string? languageOverride)
    {
        CultureInfo culture;
        try
        {
            culture = string.IsNullOrWhiteSpace(languageOverride)
                ? CultureInfo.CurrentUICulture
                : CultureInfo.GetCultureInfo(languageOverride);
        }
        catch (CultureNotFoundException)
        {
            culture = CultureInfo.CurrentUICulture;
        }

        var clone = (CultureInfo)culture.Clone();
        var format = clone.DateTimeFormat;
        format.AbbreviatedMonthNames = TrimDots(format.AbbreviatedMonthNames);
        format.AbbreviatedMonthGenitiveNames = TrimDots(format.AbbreviatedMonthGenitiveNames);
        return clone;
    }

    /// <summary>
    /// <paramref name="count"/> evenly spaced instants from <paramref name="startUtc"/> to
    /// <paramref name="endUtc"/> inclusive: 5 → the quartiles of the range, 3 → start/middle/end.
    /// </summary>
    public static IReadOnlyList<DateTimeOffset> AxisTicks(DateTimeOffset startUtc, DateTimeOffset endUtc, int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 2);
        var span = endUtc - startUtc;
        var ticks = new DateTimeOffset[count];
        for (var i = 0; i < count; i++)
        {
            ticks[i] = startUtc + TimeSpan.FromTicks(span.Ticks / (count - 1) * i);
        }

        ticks[count - 1] = endUtc;
        return ticks;
    }

    /// <summary>True when the range is labelled by time of day (1 h/6 h/24 h), false for day labels (7/30 days).</summary>
    public static bool UsesTimeOfDayAxis(HistoryTimeRange range) =>
        range is HistoryTimeRange.LastHour or HistoryTimeRange.Last6Hours or HistoryTimeRange.Last24Hours;

    /// <summary>X-axis labels in local time (D-UI3-4): <paramref name="timeFormat"/> up to 24 h, else <paramref name="dayFormat"/>.</summary>
    public static IReadOnlyList<string> XAxisLabels(
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        HistoryTimeRange range,
        int count,
        TimeZoneInfo timeZone,
        CultureInfo culture,
        string timeFormat,
        string dayFormat)
    {
        if (endUtc <= startUtc)
        {
            return [];
        }

        var format = UsesTimeOfDayAxis(range) ? timeFormat : dayFormat;
        return AxisTicks(startUtc, endUtc, count)
            .Select(tick => TimeZoneInfo.ConvertTime(tick, timeZone).ToString(format, culture))
            .ToArray();
    }

    /// <summary>
    /// The footer's date span in local time, e.g. "28–29 set 2026". The four composite formats (args
    /// {0} = start, {1} = end) cover same day, same month, same year and a span across years.
    /// </summary>
    public static string FormatPeriod(
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        TimeZoneInfo timeZone,
        CultureInfo culture,
        string sameDayFormat,
        string sameMonthFormat,
        string sameYearFormat,
        string crossYearFormat)
    {
        var start = TimeZoneInfo.ConvertTime(startUtc, timeZone).DateTime;
        var end = TimeZoneInfo.ConvertTime(endUtc, timeZone).DateTime;

        var format = start.Date == end.Date ? sameDayFormat
            : start.Year == end.Year && start.Month == end.Month ? sameMonthFormat
            : start.Year == end.Year ? sameYearFormat
            : crossYearFormat;

        return string.Format(culture, format, start, end);
    }

    /// <summary>
    /// D-UI3-4 (revised, Prism R1 F6): X marks on ROUND local-time boundaries drawn at their REAL position - never the
    /// text of a rounded time on an exact quartile. Base step per range: 1 h -> 15 min, 6 h -> 90 min, 24 h -> 6 h,
    /// 7 days -> 1 day, 30 days -> 7 days (weeks start on Monday); the step is multiplied (x2, x3, ...) until at most
    /// <paramref name="maxTicks"/> marks fit (5, or 3 on narrow layouts). Sub-day steps align to local midnight.
    /// </summary>
    public static IReadOnlyList<HistoryAxisTick> RoundTicks(
        DateTimeOffset startUtc,
        DateTimeOffset endUtc,
        HistoryTimeRange range,
        int maxTicks,
        TimeZoneInfo timeZone,
        CultureInfo culture,
        string timeFormat,
        string dayFormat)
    {
        if (endUtc <= startUtc || maxTicks < 1)
        {
            return [];
        }

        var baseStep = range switch
        {
            HistoryTimeRange.LastHour => TimeSpan.FromMinutes(15),
            HistoryTimeRange.Last6Hours => TimeSpan.FromMinutes(90),
            HistoryTimeRange.Last24Hours => TimeSpan.FromHours(6),
            HistoryTimeRange.Last7Days => TimeSpan.FromDays(1),
            _ => TimeSpan.FromDays(7)
        };
        var format = UsesTimeOfDayAxis(range) ? timeFormat : dayFormat;
        var span = (endUtc - startUtc).Ticks;
        var localStart = TimeZoneInfo.ConvertTime(startUtc, timeZone).DateTime;

        // SVA-70: local wall-clock time is not monotonic. When the clocks go back, the local end of the range can be
        // earlier than its local start, and a repeated local hour maps to two instants. So the candidates span every
        // local time the range can show (any UTC offset is within +-14 h), each candidate is mapped to ALL of its
        // instants, and only instants inside the range are kept, in instant order.
        var lowestLocal = startUtc.UtcDateTime - MaxUtcOffset;
        var highestLocal = endUtc.UtcDateTime + MaxUtcOffset;

        // Ranges that show dates mark each local date once, at its first instant: a midnight repeated by clocks going
        // back across midnight (the Azores, Havana) would otherwise give two marks with the same date an hour apart.
        var firstPassOnly = !UsesTimeOfDayAxis(range);

        for (var multiplier = 1; multiplier <= 64; multiplier++)
        {
            var step = TimeSpan.FromTicks(baseStep.Ticks * multiplier);
            var anchor = FirstBoundary(localStart, step, range);
            var stepsBack = (anchor - lowestLocal).Ticks / step.Ticks;   // >= 0: the anchor is at or after the start
            var instants = new List<(DateTimeOffset Utc, DateTime Local)>();
            for (var local = anchor - TimeSpan.FromTicks(stepsBack * step.Ticks); local <= highestLocal; local += step)
            {
                foreach (var offset in OffsetsOf(local, timeZone).Take(firstPassOnly ? 1 : 2))
                {
                    var utc = new DateTimeOffset(local, offset);
                    if (utc >= startUtc && utc <= endUtc)
                    {
                        instants.Add((utc, local));
                    }
                }
            }

            if (instants.Count <= maxTicks)
            {
                return instants
                    .OrderBy(instant => instant.Utc)
                    .Select(instant => new HistoryAxisTick(
                        (double)(instant.Utc - startUtc).Ticks / span,
                        instant.Local.ToString(format, culture)))
                    .ToArray();
            }
        }

        return [];
    }

    /// <summary>
    /// The UTC offsets at which <paramref name="local"/> occurs: none when a forward jump skips it, two when the clocks
    /// go back and it repeats (earlier instant first), otherwise one.
    /// </summary>
    private static TimeSpan[] OffsetsOf(DateTime local, TimeZoneInfo timeZone)
    {
        if (timeZone.IsInvalidTime(local))
        {
            return [];
        }

        if (timeZone.IsAmbiguousTime(local))
        {
            return timeZone.GetAmbiguousTimeOffsets(local).OrderDescending().ToArray();
        }

        return [timeZone.GetUtcOffset(local)];
    }

    private static DateTime FirstBoundary(DateTime localStart, TimeSpan step, HistoryTimeRange range)
    {
        var midnight = localStart.Date;
        if (range == HistoryTimeRange.Last30Days)
        {
            // Weeks: the first Monday 00:00 at or after the start.
            var daysToMonday = ((int)DayOfWeek.Monday - (int)midnight.DayOfWeek + 7) % 7;
            var monday = midnight.AddDays(daysToMonday);
            return monday < localStart ? monday.AddDays(7) : monday;
        }

        if (step >= TimeSpan.FromDays(1))
        {
            return midnight < localStart ? midnight.AddDays(1) : midnight;
        }

        var sinceMidnight = (localStart - midnight).Ticks;
        var steps = (sinceMidnight + step.Ticks - 1) / step.Ticks;   // ceiling: the first boundary at or after the start
        return midnight.AddTicks(steps * step.Ticks);
    }

    private static string[] TrimDots(string[] names) =>
        names.Select(name => name.TrimEnd('.')).ToArray();
}
