using System;

namespace IslandTaskbar.Models;

internal enum GridKey { Left, Right, Up, Down, Home, End }

internal static class GridNavigation
{
    internal static int Target(int index, int count, int columns, GridKey key, bool rtl,
        Func<int, bool>? available = null)
    {
        if (index < 0 || index >= count || columns < 1) return -1;
        int step = key switch
        {
            GridKey.Left => rtl ? 1 : -1,
            GridKey.Right => rtl ? -1 : 1,
            GridKey.Up => -columns,
            GridKey.Down => columns,
            GridKey.Home => 1,
            _ => -1
        };
        int next = key switch { GridKey.Home => 0, GridKey.End => count - 1, _ => index + step };
        while (next >= 0)
        {
            // A short last row offers its closest column. Never slide sideways on the last row.
            if (key == GridKey.Down && next >= count && next / columns == (count - 1) / columns)
                next = count - 1;
            if (next >= count || (key is GridKey.Left or GridKey.Right && next / columns != index / columns)) break;
            if (available is null || available(next)) return next;
            next += step;
        }
        return index;
    }
}
