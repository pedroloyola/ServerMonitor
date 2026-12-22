using System.Globalization;
using ServerMonitor.App.ViewModels;
using ServerMonitor.Core.History;

namespace ServerMonitor.App.Tests.ViewModels;

/// <summary>
/// SVA-70: the X marks across a clock change. When the clocks go back, a local hour repeats and the local end of the
/// range can be earlier than its local start; the marks must still be round local times at their real position, in
/// order, with the repeated hour marked twice. Spring-forward skips local times that do not exist. Normal days keep
/// exactly the marks they had before.
/// </summary>
public sealed class HistoryRoundTicksClockChangeTests
{
    private static readonly CultureInfo Pt = HistoryPresentation.FormatCulture("pt-PT");

    // Lisbon's rule, built in so the test does not depend on the machine's tz data: WET (+0) / WEST (+1). In 2026 the
    // clocks go forward at 01:00 UTC on 29 March (01:00 -> 02:00) and back at 01:00 UTC on 25 October (02:00 -> 01:00).
    private static readonly TimeZoneInfo Lisbon = TimeZoneInfo.CreateCustomTimeZone(
        "QA-Lisbon",
        TimeSpan.Zero,
        "QA-Lisbon",
        "WET",
        "WEST",
        [
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
                DateTime.MinValue.Date,
                DateTime.MaxValue.Date,
                TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 1, 0, 0), 3, 5, DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 10, 5, DayOfWeek.Sunday))
        ]);

    // Lord Howe's rule: +10:30, and the clocks move by only 30 minutes. In 2026 they go back at 15:00 UTC on 4 April
    // (02:00 +11 -> 01:30 +10:30) and forward at 15:30 UTC on 3 October (02:00 +10:30 -> 02:30 +11).
    private static readonly TimeZoneInfo LordHowe = TimeZoneInfo.CreateCustomTimeZone(
        "QA-LordHowe",
        new TimeSpan(10, 30, 0),
        "QA-LordHowe",
        "LHST",
        "LHDT",
        [
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
                DateTime.MinValue.Date,
                DateTime.MaxValue.Date,
                TimeSpan.FromMinutes(30),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 10, 1, DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 4, 1, DayOfWeek.Sunday))
        ]);

    private static readonly TimeZoneInfo Kathmandu =
        TimeZoneInfo.CreateCustomTimeZone("QA+5:45", new TimeSpan(5, 45, 0), "QA+5:45", "QA+5:45");

    // The Azores' rule: -1 / +0, and the clocks go back across midnight. In 2026 they go forward at 01:00 UTC on
    // 29 March (00:00 -> 01:00, so that midnight does not exist) and back at 01:00 UTC on 25 October (01:00 -> 00:00,
    // so that midnight happens twice).
    private static readonly TimeZoneInfo Azores = AzoresLike("QA-Azores", DayOfWeek.Sunday);

    // The same rule, but going back on the last MONDAY of October (26 Oct 2026), so the repeated midnight is a week mark.
    private static readonly TimeZoneInfo AzoresMonday = AzoresLike("QA-Azores-Monday", DayOfWeek.Monday);

    private static readonly TimeZoneInfo AzoresNoDst =
        TimeZoneInfo.CreateCustomTimeZone("QA-1", TimeSpan.FromHours(-1), "QA-1", "QA-1");

    private static TimeZoneInfo AzoresLike(string id, DayOfWeek fallBackDay) => TimeZoneInfo.CreateCustomTimeZone(
        id,
        TimeSpan.FromHours(-1),
        id,
        "AZOT",
        "AZOST",
        [
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
                DateTime.MinValue.Date,
                DateTime.MaxValue.Date,
                TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 0, 0, 0), 3, 5, DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 1, 0, 0), 10, 5, fallBackDay))
        ]);

    /// <summary>Day marks as "day of month@minutes after the start", independent of the month names' spelling.</summary>
    private static string[] DescribeDays(IReadOnlyList<HistoryAxisTick> ticks, HistoryTimeRange range) =>
        ticks.Select(t => $"{t.Label.Split(' ')[0]}@{Math.Round(t.Fraction * range.ToDuration().TotalMinutes, 6)}").ToArray();

    private static DateTimeOffset Utc(int month, int day, int hour, int minute, int year = 2026) =>
        new(year, month, day, hour, minute, 0, TimeSpan.Zero);

    private static IReadOnlyList<HistoryAxisTick> Ticks(DateTimeOffset end, HistoryTimeRange range, TimeZoneInfo tz, int max = 5) =>
        HistoryPresentation.RoundTicks(end - range.ToDuration(), end, range, max, tz, Pt, "HH:mm", "d MMM");

    /// <summary>Marks as "label@minutes after the start", so a wrong position fails as clearly as a wrong text.</summary>
    private static string[] Describe(IReadOnlyList<HistoryAxisTick> ticks, HistoryTimeRange range) =>
        ticks.Select(t => $"{t.Label}@{Math.Round(t.Fraction * range.ToDuration().TotalMinutes, 6)}").ToArray();

    [Fact]
    public void TheCustomZones_HaveTheTransitionsTheTestsAssume()
    {
        Assert.Equal(TimeSpan.FromHours(1), Lisbon.GetUtcOffset(Utc(10, 25, 0, 59)));
        Assert.Equal(TimeSpan.Zero, Lisbon.GetUtcOffset(Utc(10, 25, 1, 0)));
        Assert.Equal(TimeSpan.Zero, Lisbon.GetUtcOffset(Utc(3, 29, 0, 59)));
        Assert.Equal(TimeSpan.FromHours(1), Lisbon.GetUtcOffset(Utc(3, 29, 1, 0)));
        Assert.Equal(new TimeSpan(11, 0, 0), LordHowe.GetUtcOffset(Utc(4, 4, 14, 59)));
        Assert.Equal(new TimeSpan(10, 30, 0), LordHowe.GetUtcOffset(Utc(4, 4, 15, 0)));
        Assert.Equal(new TimeSpan(10, 30, 0), LordHowe.GetUtcOffset(Utc(10, 3, 15, 29)));
        Assert.Equal(new TimeSpan(11, 0, 0), LordHowe.GetUtcOffset(Utc(10, 3, 15, 30)));
    }

    // ---- Clocks go back (Lisbon, 25 Oct 2026: local 01:00-02:00 happens twice) ----

    [Fact]
    public void FallBack_LastHour_InsideTheRepeatedHour_MarksBothPasses()
    {
        // 00:20Z..01:20Z = local 01:20 WEST .. 01:20 WET: the local end equals the local start.
        var ticks = Ticks(Utc(10, 25, 1, 20), HistoryTimeRange.LastHour, Lisbon);

        Assert.Equal(new[] { "01:30@10", "01:45@25", "01:00@40", "01:15@55" }, Describe(ticks, HistoryTimeRange.LastHour));
    }

    [Fact]
    public void FallBack_LastHour_EndingAfterTheLocalStart_MarksTheSecondPass()
    {
        // 00:50Z..01:50Z = local 01:50 WEST .. 01:50 WET.
        var ticks = Ticks(Utc(10, 25, 1, 50), HistoryTimeRange.LastHour, Lisbon);

        Assert.Equal(new[] { "01:00@10", "01:15@25", "01:30@40", "01:45@55" }, Describe(ticks, HistoryTimeRange.LastHour));
    }

    [Fact]
    public void FallBack_LastHour_LocalEndBeforeLocalStart_StillHasMarks()
    {
        // 00:40Z..01:40Z = local 01:40 WEST .. 01:40 WET; and 00:10Z..01:10Z = 01:10 WEST .. 01:10 WET.
        Assert.Equal(
            new[] { "01:45@5", "01:00@20", "01:15@35", "01:30@50" },
            Describe(Ticks(Utc(10, 25, 1, 40), HistoryTimeRange.LastHour, Lisbon), HistoryTimeRange.LastHour));
        Assert.Equal(
            new[] { "01:15@5", "01:30@20", "01:45@35", "01:00@50" },
            Describe(Ticks(Utc(10, 25, 1, 10), HistoryTimeRange.LastHour, Lisbon), HistoryTimeRange.LastHour));
    }

    [Fact]
    public void FallBack_Last6Hours_KeepsTheMarkInTheFirstPass()
    {
        // 19:20Z..01:20Z = local 20:20 WEST .. 01:20 WET. 01:30 WEST (00:30Z) is inside; 01:30 WET (01:30Z) is not.
        var ticks = Ticks(Utc(10, 25, 1, 20), HistoryTimeRange.Last6Hours, Lisbon);

        Assert.Equal(new[] { "21:00@40", "22:30@130", "00:00@220", "01:30@310" }, Describe(ticks, HistoryTimeRange.Last6Hours));
    }

    [Fact]
    public void FallBack_Last24Hours_HasItsSixHourMarks()
    {
        // 07:20Z (24 Oct, 08:20 WEST) .. 07:20Z (25 Oct, 07:20 WET): the day is 25 hours long locally.
        var ticks = Ticks(Utc(10, 25, 7, 20), HistoryTimeRange.Last24Hours, Lisbon);

        Assert.Equal(new[] { "12:00@220", "18:00@580", "00:00@940", "06:00@1360" }, Describe(ticks, HistoryTimeRange.Last24Hours));
    }

    // ---- Clocks go forward (Lisbon, 29 Mar 2026: local 01:00-02:00 does not exist) ----

    [Fact]
    public void SpringForward_LastHour_SkipsTheMissingHour()
    {
        // 00:20Z..01:20Z = local 00:20 WET .. 02:20 WEST.
        var ticks = Ticks(Utc(3, 29, 1, 20), HistoryTimeRange.LastHour, Lisbon);

        Assert.Equal(new[] { "00:30@10", "00:45@25", "02:00@40", "02:15@55" }, Describe(ticks, HistoryTimeRange.LastHour));
    }

    [Fact]
    public void SpringForward_Last6Hours_SkipsTheMissingMark()
    {
        // 19:20Z..01:20Z = local 19:20 WET .. 02:20 WEST: 01:30 does not exist.
        var ticks = Ticks(Utc(3, 29, 1, 20), HistoryTimeRange.Last6Hours, Lisbon);

        Assert.Equal(new[] { "19:30@10", "21:00@100", "22:30@190", "00:00@280" }, Describe(ticks, HistoryTimeRange.Last6Hours));
    }

    [Fact]
    public void SpringForward_Last24Hours_HasItsSixHourMarks()
    {
        // 07:20Z (28 Mar, 07:20 WET) .. 07:20Z (29 Mar, 08:20 WEST): the day is 23 hours long locally.
        var ticks = Ticks(Utc(3, 29, 7, 20), HistoryTimeRange.Last24Hours, Lisbon);

        Assert.Equal(new[] { "12:00@280", "18:00@640", "00:00@1000", "06:00@1300" }, Describe(ticks, HistoryTimeRange.Last24Hours));
    }

    // ---- Offsets that are not whole hours ----

    [Fact]
    public void HalfHourShift_FallBack_LastHour_MarksBothPasses()
    {
        // Lord Howe, 4 Apr 2026: 14:20Z..15:20Z = local 01:20 (+11) .. 01:50 (+10:30); 01:30-02:00 happens twice.
        var ticks = Ticks(Utc(4, 4, 15, 20), HistoryTimeRange.LastHour, LordHowe);

        Assert.Equal(new[] { "01:30@10", "01:45@25", "01:30@40", "01:45@55" }, Describe(ticks, HistoryTimeRange.LastHour));
    }

    [Fact]
    public void HalfHourShift_FallBack_Last6Hours_AndLast24Hours()
    {
        // 09:20Z..15:20Z = local 20:20 (+11) .. 01:50 (+10:30); the 90-minute marks fall at 21:00, 22:30, 00:00, 01:30 x2.
        Assert.Equal(
            new[] { "21:00@40", "22:30@130", "00:00@220", "01:30@310", "01:30@340" },
            Describe(Ticks(Utc(4, 4, 15, 20), HistoryTimeRange.Last6Hours, LordHowe), HistoryTimeRange.Last6Hours));

        // 20:20Z (3 Apr) .. 20:20Z (4 Apr) = local 07:20 (+11) .. 06:50 (+10:30).
        Assert.Equal(
            new[] { "12:00@280", "18:00@640", "00:00@1000", "06:00@1390" },
            Describe(Ticks(Utc(4, 4, 20, 20), HistoryTimeRange.Last24Hours, LordHowe), HistoryTimeRange.Last24Hours));
    }

    [Fact]
    public void HalfHourShift_SpringForward_SkipsTheMissingHalfHour()
    {
        // Lord Howe, 3 Oct 2026: 15:00Z..16:00Z = local 01:30 (+10:30) .. 03:00 (+11); 02:00-02:30 does not exist.
        Assert.Equal(
            new[] { "01:30@0", "01:45@15", "02:30@30", "02:45@45", "03:00@60" },
            Describe(Ticks(Utc(10, 3, 16, 0), HistoryTimeRange.LastHour, LordHowe), HistoryTimeRange.LastHour));

        // 10:20Z..16:20Z = local 20:50 (+10:30) .. 03:20 (+11): 01:30 is before the jump, 03:00 after it.
        Assert.Equal(
            new[] { "21:00@10", "22:30@100", "00:00@190", "01:30@280", "03:00@340" },
            Describe(Ticks(Utc(10, 3, 16, 20), HistoryTimeRange.Last6Hours, LordHowe), HistoryTimeRange.Last6Hours));

        // 16:20Z (2 Oct) .. 16:20Z (3 Oct) = local 02:50 (+10:30) .. 03:20 (+11).
        Assert.Equal(
            new[] { "06:00@190", "12:00@550", "18:00@910", "00:00@1270" },
            Describe(Ticks(Utc(10, 3, 16, 20), HistoryTimeRange.Last24Hours, LordHowe), HistoryTimeRange.Last24Hours));
    }

    [Fact]
    public void QuarterHourOffset_MarksRoundLocalTimes()
    {
        // +5:45 all year: 14:59Z = local 20:44.
        var end = Utc(9, 29, 14, 59);

        Assert.Equal(
            new[] { "19:45@1", "20:00@16", "20:15@31", "20:30@46" },
            Describe(Ticks(end, HistoryTimeRange.LastHour, Kathmandu), HistoryTimeRange.LastHour));
        Assert.Equal(
            new[] { "15:00@16", "16:30@106", "18:00@196", "19:30@286" },
            Describe(Ticks(end, HistoryTimeRange.Last6Hours, Kathmandu), HistoryTimeRange.Last6Hours));
        Assert.Equal(
            new[] { "00:00@196", "06:00@556", "12:00@916", "18:00@1276" },
            Describe(Ticks(end, HistoryTimeRange.Last24Hours, Kathmandu), HistoryTimeRange.Last24Hours));
    }

    // ---- Clocks go back across midnight (Azores-like: local 00:00-01:00 happens twice) ----

    [Fact]
    public void TheMidnightZones_HaveTheTransitionsTheTestsAssume()
    {
        // Azores: forward on 29 Mar 2026 at 01:00 UTC (00:00 -1 -> 01:00 +0), back on 25 Oct at 01:00 UTC (01:00 +0 -> 00:00 -1).
        Assert.Equal(TimeSpan.FromHours(-1), Azores.GetUtcOffset(Utc(3, 29, 0, 59)));
        Assert.Equal(TimeSpan.Zero, Azores.GetUtcOffset(Utc(3, 29, 1, 0)));
        Assert.True(Azores.IsInvalidTime(new DateTime(2026, 3, 29, 0, 0, 0)));
        Assert.Equal(TimeSpan.Zero, Azores.GetUtcOffset(Utc(10, 25, 0, 59)));
        Assert.Equal(TimeSpan.FromHours(-1), Azores.GetUtcOffset(Utc(10, 25, 1, 0)));
        Assert.True(Azores.IsAmbiguousTime(new DateTime(2026, 10, 25, 0, 0, 0)));

        // The Monday variant goes back one day later, so the repeated midnight is Monday 26 Oct 2026.
        Assert.Equal(DayOfWeek.Monday, new DateTime(2026, 10, 26).DayOfWeek);
        Assert.Equal(TimeSpan.Zero, AzoresMonday.GetUtcOffset(Utc(10, 26, 0, 59)));
        Assert.Equal(TimeSpan.FromHours(-1), AzoresMonday.GetUtcOffset(Utc(10, 26, 1, 0)));
        Assert.True(AzoresMonday.IsAmbiguousTime(new DateTime(2026, 10, 26, 0, 0, 0)));
    }

    [Fact]
    public void MidnightFallBack_Last7Days_OneMarkPerDate_AtItsFirstInstant()
    {
        // 21 Oct 12:00Z .. 28 Oct 12:00Z. 25 Oct starts at 00:00 +0 (00:00Z); its second 00:00 (01:00Z) gets no mark.
        Assert.Equal(
            new[] { "22@720", "23@2160", "24@3600", "25@5040", "26@6540", "27@7980", "28@9420" },
            DescribeDays(Ticks(Utc(10, 28, 12, 0), HistoryTimeRange.Last7Days, Azores, max: 8), HistoryTimeRange.Last7Days));

        // With the default 5 marks the step doubles, and the extra mark must not change which step fits.
        Assert.Equal(
            Ticks(Utc(10, 28, 12, 0), HistoryTimeRange.Last7Days, AzoresNoDst).Select(t => t.Label),
            Ticks(Utc(10, 28, 12, 0), HistoryTimeRange.Last7Days, Azores).Select(t => t.Label));
    }

    [Fact]
    public void MidnightFallBack_Last7Days_RangeStartingInTheFirstPass_HasNoMarkForThatDate()
    {
        // 25 Oct 00:30Z (00:30 +0, after the first midnight) .. 1 Nov 00:30Z: 25 Oct started before the range.
        var ticks = DescribeDays(Ticks(Utc(11, 1, 0, 30), HistoryTimeRange.Last7Days, Azores, max: 8), HistoryTimeRange.Last7Days);

        Assert.Equal(new[] { "26@1470", "27@2910", "28@4350", "29@5790", "30@7230", "31@8670" }, ticks);
    }

    [Fact]
    public void MidnightFallBack_Last30Days_OneMarkForTheRepeatedMonday()
    {
        // 11 Oct 12:00Z .. 10 Nov 12:00Z: Mondays 12, 19, 26 Oct, 2, 9 Nov. 26 Oct is marked once, at 00:00 +0 (00:00Z).
        var ticks = Ticks(Utc(11, 10, 12, 0), HistoryTimeRange.Last30Days, AzoresMonday);

        Assert.Equal(
            new[] { "12@720", "19@10800", "26@20880", "2@31020", "9@41100" },
            DescribeDays(ticks, HistoryTimeRange.Last30Days));
    }

    [Fact]
    public void MidnightSpringForward_Last7Days_HasNoMarkForTheSkippedMidnight_AsBefore()
    {
        // 29 Mar 2026 has no 00:00 in the Azores (00:00 -1 -> 01:00 +0). The previous algorithm gave no mark for that
        // date either; this is kept as it was.
        var end = Utc(4, 1, 12, 0);
        var start = end - HistoryTimeRange.Last7Days.ToDuration();
        var ticks = HistoryPresentation.RoundTicks(start, end, HistoryTimeRange.Last7Days, 8, Azores, Pt, "HH:mm", "d MMM");

        Assert.Equal(
            new[] { "26@780", "27@2220", "28@3660", "30@6480", "31@7920", "1@9360" },
            DescribeDays(ticks, HistoryTimeRange.Last7Days));
        Assert.Equal(PreviousRoundTicks(start, end, HistoryTimeRange.Last7Days, 8, Azores, Pt, "HH:mm", "d MMM"), ticks);
    }

    // ---- Normal days: exactly the marks the previous algorithm gave ----

    [Fact]
    public void NormalDays_GiveTheSameMarksAsBefore()
    {
        var zones = new[] { TimeZoneInfo.Utc, Lisbon, LordHowe, Kathmandu };
        var compared = 0;
        foreach (var zone in zones)
        {
            foreach (var range in Enum.GetValues<HistoryTimeRange>())
            {
                // An end every 7 h 13 min through 2026 covers every time of day and both sides of each transition.
                for (var end = Utc(1, 1, 0, 0); end < Utc(1, 1, 0, 0, 2027); end += new TimeSpan(7, 13, 0))
                {
                    var start = end - range.ToDuration();
                    if (zone.GetUtcOffset(start) != zone.GetUtcOffset(end))
                    {
                        continue;   // the range holds a clock change: not a normal day
                    }

                    foreach (var max in new[] { 3, 5 })
                    {
                        var expected = PreviousRoundTicks(start, end, range, max, zone, Pt, "HH:mm", "d MMM");
                        var actual = HistoryPresentation.RoundTicks(start, end, range, max, zone, Pt, "HH:mm", "d MMM");
                        Assert.Equal(expected, actual);
                        compared++;
                    }
                }
            }
        }

        Assert.True(compared > 10000, $"only {compared} ranges compared");
    }

    /// <summary>The algorithm before SVA-70, verbatim, as the oracle for days without a clock change.</summary>
    private static IReadOnlyList<HistoryAxisTick> PreviousRoundTicks(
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
        var format = HistoryPresentation.UsesTimeOfDayAxis(range) ? timeFormat : dayFormat;
        var span = (endUtc - startUtc).Ticks;

        for (var multiplier = 1; multiplier <= 64; multiplier++)
        {
            var step = TimeSpan.FromTicks(baseStep.Ticks * multiplier);
            var ticks = new List<HistoryAxisTick>();
            var localStart = TimeZoneInfo.ConvertTime(startUtc, timeZone).DateTime;
            var localEnd = TimeZoneInfo.ConvertTime(endUtc, timeZone).DateTime;
            for (var local = PreviousFirstBoundary(localStart, step, range); local <= localEnd && ticks.Count <= maxTicks; local += step)
            {
                if (timeZone.IsInvalidTime(local))
                {
                    continue;
                }

                var utc = new DateTimeOffset(local, timeZone.GetUtcOffset(local));
                if (utc < startUtc || utc > endUtc)
                {
                    continue;
                }

                ticks.Add(new HistoryAxisTick((double)(utc - startUtc).Ticks / span, local.ToString(format, culture)));
            }

            if (ticks.Count <= maxTicks)
            {
                return ticks;
            }
        }

        return [];
    }

    private static DateTime PreviousFirstBoundary(DateTime localStart, TimeSpan step, HistoryTimeRange range)
    {
        var midnight = localStart.Date;
        if (range == HistoryTimeRange.Last30Days)
        {
            var daysToMonday = ((int)DayOfWeek.Monday - (int)midnight.DayOfWeek + 7) % 7;
            var monday = midnight.AddDays(daysToMonday);
            return monday < localStart ? monday.AddDays(7) : monday;
        }

        if (step >= TimeSpan.FromDays(1))
        {
            return midnight < localStart ? midnight.AddDays(1) : midnight;
        }

        var sinceMidnight = (localStart - midnight).Ticks;
        var steps = (sinceMidnight + step.Ticks - 1) / step.Ticks;
        return midnight.AddTicks(steps * step.Ticks);
    }
}
