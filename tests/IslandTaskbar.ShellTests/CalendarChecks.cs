using System;
using System.Globalization;
using System.Linq;
using IslandTaskbar.Services;
using IslandTaskbar.ViewModels;

internal static class CalendarChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var us = CultureInfo.GetCultureInfo("en-US");
        var de = CultureInfo.GetCultureInfo("de-DE");
        var fixedClock = new FixedTimeProvider(new DateTimeOffset(2026, 12, 22, 9, 30, 0, TimeSpan.Zero));
        var service = new CalendarService(fixedClock, us);

        // 1. Weekday headers honor culture FirstDayOfWeek.
        var usHeaders = service.GetWeekdayHeaders(us);
        var deHeaders = service.GetWeekdayHeaders(de);
        check(usHeaders.Count == 7 && usHeaders[0] == us.DateTimeFormat.ShortestDayNames[(int)DayOfWeek.Sunday],
            "en-US calendar weekday headers start on Sunday");
        check(deHeaders.Count == 7 && deHeaders[0] == de.DateTimeFormat.ShortestDayNames[(int)DayOfWeek.Monday],
            "de-DE calendar weekday headers start on Monday");

        // 2. Grid always produces 42 cells (6 rows x 7 columns), with accurate Today & overflow flags.
        var dec2026 = service.GetMonthGrid(2026, 12, new DateTime(2026, 12, 22), new DateTime(2026, 12, 22), us);
        check(dec2026.Length == 42, "December 2026 grid has exactly 42 cells");
        // Dec 1, 2026 is Tuesday -> with Sunday start, index 0 is Nov 29, index 1 is Nov 30, index 2 is Dec 1.
        check(dec2026[0].Date == new DateTime(2026, 11, 29) && !dec2026[0].IsCurrentMonth,
            "December 2026 grid starts on Sunday Nov 29 as overflow");
        check(dec2026[2].Date == new DateTime(2026, 12, 1) && dec2026[2].IsCurrentMonth,
            "December 1, 2026 aligns to Tuesday column");
        check(dec2026.Count(c => c.IsToday) == 1 && dec2026.Single(c => c.IsToday).Date == new DateTime(2026, 12, 22),
            "December 2026 grid highlights exactly Dec 22 as today");
        check(dec2026.Count(c => c.IsSelected) == 1 && dec2026.Single(c => c.IsSelected).Date == new DateTime(2026, 12, 22),
            "December 2026 grid highlights exactly Dec 22 as selected");
        check(dec2026.Count(c => c.IsCurrentMonth) == 31,
            "December 2026 grid contains all 31 current-month days");

        // 3. Leap-year February 2024 has 29 days; non-leap February 2026 has 28 days.
        var feb2024 = service.GetMonthGrid(2024, 2, new DateTime(2024, 2, 29), null, us);
        check(feb2024.Length == 42 && feb2024.Count(c => c.IsCurrentMonth) == 29 &&
            feb2024.Any(c => c.Date == new DateTime(2024, 2, 29) && c.IsToday),
            "leap-year February 2024 includes day 29 and highlights Today");

        var feb2026 = service.GetMonthGrid(2026, 2, new DateTime(2026, 2, 1), null, us);
        check(feb2026.Length == 42 && feb2026.Count(c => c.IsCurrentMonth) == 28,
            "non-leap February 2026 contains exactly 28 current-month days");

        // 4. CalendarViewModel navigation: Dec -> Jan year rollover, Jan -> Dec, SelectDate, GoToToday, Dispose.
        using (var vm = new CalendarViewModel(service, us))
        {
            check(vm.VisibleYear == 2026 && vm.VisibleMonth == 12 && vm.Days.Count == 42 &&
                vm.MonthYearTitle == "December 2026" && vm.DayHeaders.Count == 7,
                "CalendarViewModel initializes on Today (December 2026) with 42 cells");

            vm.NextMonth();
            check(vm.VisibleYear == 2027 && vm.VisibleMonth == 1 && vm.MonthYearTitle == "January 2027" &&
                vm.Days.Count == 42 && vm.Days.All(c => !c.IsToday),
                "NextMonth rolls over Dec 2026 -> Jan 2027 and clears Today highlight");

            vm.PreviousMonth();
            check(vm.VisibleYear == 2026 && vm.VisibleMonth == 12 && vm.Days.Count(c => c.IsToday) == 1,
                "PreviousMonth rolls back Jan 2027 -> Dec 2026 and restores Today highlight");

            vm.SelectDate(new DateTime(2024, 2, 29));
            check(vm.VisibleYear == 2024 && vm.VisibleMonth == 2 && vm.SelectedDate == new DateTime(2024, 2, 29) &&
                vm.Days.Count(c => c.IsCurrentMonth) == 29 && vm.Days.Single(c => c.IsSelected).Date == new DateTime(2024, 2, 29),
                "SelectDate jumps to leap-year Feb 29, 2024 cleanly");

            vm.GoToToday();
            check(vm.VisibleYear == 2026 && vm.VisibleMonth == 12 && vm.SelectedDate == new DateTime(2026, 12, 22) &&
                vm.Days.Single(c => c.IsToday).IsSelected,
                "GoToToday returns to December 22, 2026");

            vm.Dispose();
            vm.NextMonth();
            check(vm.Days.Count == 0 && vm.VisibleMonth == 12,
                "disposed CalendarViewModel clears cells and ignores navigation");
        }
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;
        public FixedTimeProvider(DateTimeOffset now) => _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
