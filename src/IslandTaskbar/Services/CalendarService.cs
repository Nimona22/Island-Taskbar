using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using IslandTaskbar.Models;

namespace IslandTaskbar.Services
{
    /// <summary>Pure deterministic month-grid generator (42 cells: 6 rows x 7 columns) honoring culture first-day-of-week.</summary>
    internal sealed class CalendarService
    {
        public const int GridCellCount = 42;
        private readonly TimeProvider _clock;
        private readonly CultureInfo? _culture;

        public CalendarService(TimeProvider? clock = null, CultureInfo? culture = null)
        {
            _clock = clock ?? TimeProvider.System;
            _culture = culture;
        }

        public DateTime Today => _clock.GetLocalNow().Date;

        public CultureInfo EffectiveCulture => _culture ?? CultureInfo.CurrentCulture;

        public IReadOnlyList<string> GetWeekdayHeaders(CultureInfo? culture = null)
        {
            CultureInfo target = culture ?? EffectiveCulture;
            string[] shortest = target.DateTimeFormat.ShortestDayNames;
            int firstDay = (int)target.DateTimeFormat.FirstDayOfWeek;
            var headers = new string[7];
            for (int index = 0; index < 7; index++)
            {
                headers[index] = shortest[(firstDay + index) % 7];
            }
            return headers;
        }

        public ImmutableArray<CalendarDayCell> GetMonthGrid(
            int year,
            int month,
            DateTime today,
            DateTime? selectedDate = null,
            CultureInfo? culture = null)
        {
            if (year is < 1 or > 9999)
                throw new ArgumentOutOfRangeException(nameof(year), year, "Year must be between 1 and 9999.");
            if (month is < 1 or > 12)
                throw new ArgumentOutOfRangeException(nameof(month), month, "Month must be between 1 and 12.");

            CultureInfo target = culture ?? EffectiveCulture;
            var firstOfMonth = new DateTime(year, month, 1);
            int offset = ((int)firstOfMonth.DayOfWeek - (int)target.DateTimeFormat.FirstDayOfWeek + 7) % 7;
            DateTime startDate = firstOfMonth.AddDays(-offset);
            DateTime todayDate = today.Date;
            DateTime? selected = selectedDate?.Date;

            var cells = ImmutableArray.CreateBuilder<CalendarDayCell>(GridCellCount);
            for (int index = 0; index < GridCellCount; index++)
            {
                DateTime date = startDate.AddDays(index);
                cells.Add(new CalendarDayCell(
                    date.Day,
                    date,
                    date.Year == year && date.Month == month,
                    date == todayDate,
                    selected.HasValue && date == selected.Value));
            }
            return cells.MoveToImmutable();
        }

        public string GetMonthYearTitle(int year, int month, CultureInfo? culture = null)
        {
            if (year is < 1 or > 9999)
                throw new ArgumentOutOfRangeException(nameof(year), year, "Year must be between 1 and 9999.");
            if (month is < 1 or > 12)
                throw new ArgumentOutOfRangeException(nameof(month), month, "Month must be between 1 and 12.");

            CultureInfo target = culture ?? EffectiveCulture;
            return new DateTime(year, month, 1).ToString("MMMM yyyy", target);
        }

        public string FormatSelectedDateTitle(DateTime date, CultureInfo? culture = null)
        {
            CultureInfo target = culture ?? EffectiveCulture;
            return date.Date.ToString("dddd, MMM d", target);
        }
    }
}
