using System;
using IslandTaskbar.Models;

namespace IslandTaskbar.ViewModels
{
    /// <summary>Lazy single-shot icon bitmap cache helper used by AppPickerItemViewModel.</summary>
    internal static class AppIconCache
    {
        internal static T? GetOrCreate<T>(ApplicationIcon? icon, Func<ApplicationIcon, T> factory, ref bool loaded, ref T? cached) where T : class
        {
            if (loaded) return cached;
            loaded = true;
            if (icon is not { Width: > 0, Height: > 0 }) return null;
            cached = factory(icon);
            return cached;
        }
    }
}
