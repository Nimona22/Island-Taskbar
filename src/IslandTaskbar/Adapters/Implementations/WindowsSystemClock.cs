using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using IslandTaskbar.Adapters.Interfaces;
using IslandTaskbar.Models;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Time;

namespace IslandTaskbar.Adapters.Implementations
{
    internal sealed class WindowsSystemClock : ISystemClock
    {
        private const int FormatBufferLength = 4096;

        public unsafe ClockSnapshot Read(DateTimeOffset utcNow)
        {
            // US-012: query the live Windows timezone and user overrides on every refresh.
            // No preferred-UI-language formatter or process-cached CultureInfo participates.
            DYNAMIC_TIME_ZONE_INFORMATION zone;
            if (PInvoke.GetDynamicTimeZoneInformation(&zone) == uint.MaxValue)
                throw NativeFailure("Read current Windows timezone");
            DateTime instant = utcNow.UtcDateTime;
            SYSTEMTIME utc = new()
            {
                wYear = (ushort)instant.Year, wMonth = (ushort)instant.Month, wDay = (ushort)instant.Day,
                wHour = (ushort)instant.Hour, wMinute = (ushort)instant.Minute, wSecond = (ushort)instant.Second,
                wMilliseconds = (ushort)instant.Millisecond,
            };
            SYSTEMTIME local;
            if (!PInvoke.SystemTimeToTzSpecificLocalTimeEx(&zone, &utc, &local))
                throw NativeFailure("Convert clock instant to the current Windows timezone");

            // A null NLS locale means LOCALE_NAME_USER_DEFAULT, including regional/custom overrides.
            // GetTimeFormatEx's null pattern is the long time, so explicitly read LOCALE_SSHORTTIME.
            return FormatLocal(local, null, ReadShortTimePattern(), null);
        }

        internal static ClockSnapshot FormatLocal(SYSTEMTIME local, string? localeName,
            string shortTimePattern, string? shortDatePattern)
        {
            ArgumentException.ThrowIfNullOrEmpty(shortTimePattern);
            string time = FormatTime(local, localeName, shortTimePattern);
            string date = FormatDate(local, localeName, shortDatePattern);
            // Ask NLS whether seconds affect the rendered value. Quoted 'ss' and doubled quotes
            // follow the actual formatter rules rather than a second pattern parser.
            SYSTEMTIME nextSecond = local;
            nextSecond.wSecond = (ushort)((local.wSecond + 1) % 60);
            bool showsSeconds = !string.Equals(time, FormatTime(nextSecond, localeName, shortTimePattern), StringComparison.Ordinal);
            return new ClockSnapshot(time, date, $"{date}, {time}", ShowsSeconds: showsSeconds);
        }

        private static unsafe string ReadShortTimePattern()
        {
            var buffer = new char[FormatBufferLength];
            fixed (char* text = buffer)
            {
                int length = PInvoke.GetLocaleInfoEx(null, PInvoke.LOCALE_SSHORTTIME, text, buffer.Length);
                if (length <= 1) throw NativeFailure("Read current Windows short-time pattern");
                return new string(text, 0, length - 1);
            }
        }

        private static unsafe string FormatTime(SYSTEMTIME local, string? localeName, string pattern)
        {
            var buffer = new char[FormatBufferLength];
            fixed (char* locale = localeName)
            fixed (char* format = pattern)
            fixed (char* text = buffer)
            {
                int length = PInvoke.GetTimeFormatEx(locale, 0, &local, format, text, buffer.Length);
                if (length <= 1) throw NativeFailure("Format Windows regional time");
                return new string(text, 0, length - 1);
            }
        }

        private static unsafe string FormatDate(SYSTEMTIME local, string? localeName, string? pattern)
        {
            var buffer = new char[FormatBufferLength];
            fixed (char* locale = localeName)
            fixed (char* format = pattern)
            fixed (char* text = buffer)
            {
                // Default short-date flags, default calendar and user overrides remain enabled.
                int length = PInvoke.GetDateFormatEx(locale, 0, &local, format, text, buffer.Length, null);
                if (length <= 1) throw NativeFailure("Format Windows regional date");
                return new string(text, 0, length - 1);
            }
        }

        private static Win32Exception NativeFailure(string operation) =>
            new(Marshal.GetLastWin32Error(), operation + " failed.");
    }
}
