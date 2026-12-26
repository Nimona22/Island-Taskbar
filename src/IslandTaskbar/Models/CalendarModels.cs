using System;

namespace IslandTaskbar.Models
{
    /// <summary>Immutable single day cell in a 6x7 (42-cell) monthly calendar grid.</summary>
    internal sealed record CalendarDayCell(
        int Day,
        DateTime Date,
        bool IsCurrentMonth,
        bool IsToday,
        bool IsSelected)
    {
        internal string ItemStatus => IsSelected ? "Selected" : string.Empty;

        internal string AccessibleName(System.Globalization.CultureInfo culture)
        {
            string date = Date.ToString("D", culture);
            return IsToday ? $"{date}, Today" : date;
        }
    }
}
