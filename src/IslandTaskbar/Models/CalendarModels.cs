using System;

namespace IslandTaskbar.Models
{
    /// <summary>Immutable single day cell in a 6x7 (42-cell) monthly calendar grid.</summary>
    internal sealed record CalendarDayCell(
        int Day,
        DateTime Date,
        bool IsCurrentMonth,
        bool IsToday,
        bool IsSelected);
}
