using System;
using System.IO;
using IslandTaskbar.Models;

namespace IslandTaskbar.Adapters.Implementations
{
    /// <summary>Pure managed pixel normalization and icon-source precedence helpers for Open Windows.</summary>
    internal static class WindowIconPixels
    {
        internal const int IconSize = 32;
        internal const int HighResIconSize = 64;
        internal const string ApplicationFrameWindowClass = "ApplicationFrameWindow";

        internal static bool IsApplicationFrameWindow(string? className) =>
            string.Equals(className, ApplicationFrameWindowClass, StringComparison.Ordinal);

        internal static bool IsApplicationFrameHostExecutable(string? executablePath) =>
            !string.IsNullOrWhiteSpace(executablePath)
            && string.Equals(Path.GetFileName(executablePath), "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);

        internal static bool IsSharedHostExecutable(string? executablePath)
        {
            if (string.IsNullOrWhiteSpace(executablePath)) return false;
            string name = Path.GetFileName(executablePath).ToUpperInvariant();
            return name is "CHROME_PROXY.EXE" or "MSEDGE_PROXY.EXE" or "APPLICATIONFRAMEHOST.EXE"
                or "RUNTIMEBROKER.EXE" or "DLLHOST.EXE" or "RUNDLL32.EXE" or "SVCHOST.EXE"
                or "DOTNET.EXE" or "JAVA.EXE" or "JAVAW.EXE" or "PYTHON.EXE" or "PYTHONW.EXE"
                or "PY.EXE" or "NODE.EXE" or "DENO.EXE" or "BUN.EXE" or "POWERSHELL.EXE"
                or "PWSH.EXE" or "WSCRIPT.EXE" or "CSCRIPT.EXE" or "MSHTA.EXE" or "CMD.EXE"
                or "CONHOST.EXE" or "OPENCONSOLE.EXE" or "WSLG.EXE";
        }

        internal static WindowIcon? NormalizeToIcon32(int sourceWidth, int sourceHeight, byte[] sourceBgra) =>
            NormalizeToIcon(IconSize, sourceWidth, sourceHeight, sourceBgra);

        internal static WindowIcon? NormalizeToIcon(int targetSize, int sourceWidth, int sourceHeight, byte[] sourceBgra)
        {
            if (targetSize <= 0 || sourceWidth <= 0 || sourceHeight <= 0 || sourceBgra is null)
                return null;
            int requiredBytes;
            try { requiredBytes = checked(sourceWidth * sourceHeight * 4); }
            catch (OverflowException) { return null; }
            if (sourceBgra.Length < requiredBytes)
                return null;

            byte[] output;
            if (sourceWidth == targetSize && sourceHeight == targetSize)
            {
                output = new byte[checked(targetSize * targetSize * 4)];
                Buffer.BlockCopy(sourceBgra, 0, output, 0, output.Length);
            }
            else
            {
                output = ResampleBilinear(sourceWidth, sourceHeight, sourceBgra, targetSize, targetSize);
            }

            // Legacy 32-bpp RGB bitmaps can leave every alpha byte at zero while RGB carries visible pixels.
            bool hasColor = false;
            bool hasAlpha = false;
            for (int index = 0; index < output.Length; index += 4)
            {
                if (output[index] != 0 || output[index + 1] != 0 || output[index + 2] != 0) hasColor = true;
                if (output[index + 3] != 0) { hasAlpha = true; break; }
            }
            if (hasColor && !hasAlpha)
            {
                for (int index = 3; index < output.Length; index += 4)
                    output[index] = 255;
            }
            return new WindowIcon(targetSize, targetSize, output);
        }

        internal static WindowIcon? SelectWindowIcon(
            bool isFrameWindow,
            bool hasChildProcess,
            string? aumid,
            string? executablePath,
            Func<string, WindowIcon?> getPackagedIcon,
            Func<WindowIcon?> getWindowIcon,
            Func<string, WindowIcon?> getExecutableIcon)
        {
            if (isFrameWindow)
            {
                if (!string.IsNullOrWhiteSpace(aumid))
                {
                    WindowIcon? packaged = getPackagedIcon(aumid);
                    if (packaged is not null) return packaged;
                }
                WindowIcon? frameIcon = getWindowIcon();
                if (frameIcon is not null) return frameIcon;
                if (hasChildProcess && !string.IsNullOrWhiteSpace(executablePath)
                    && !IsApplicationFrameHostExecutable(executablePath))
                {
                    return getExecutableIcon(executablePath);
                }
                return null;
            }

            WindowIcon? windowIcon = getWindowIcon();
            if (windowIcon is not null) return windowIcon;
            if (!string.IsNullOrWhiteSpace(aumid))
            {
                WindowIcon? packaged = getPackagedIcon(aumid);
                if (packaged is not null) return packaged;
            }
            if (!string.IsNullOrWhiteSpace(executablePath))
                return getExecutableIcon(executablePath);
            return null;
        }

        private static byte[] ResampleBilinear(int srcW, int srcH, byte[] src, int dstW, int dstH)
        {
            byte[] dst = new byte[dstW * dstH * 4];
            double scaleX = (double)srcW / dstW;
            double scaleY = (double)srcH / dstH;
            for (int y = 0; y < dstH; y++)
            {
                double sy = Math.Clamp((y + 0.5) * scaleY - 0.5, 0, srcH - 1);
                int y0 = (int)Math.Floor(sy);
                int y1 = Math.Min(y0 + 1, srcH - 1);
                double fy = sy - y0;
                for (int x = 0; x < dstW; x++)
                {
                    double sx = Math.Clamp((x + 0.5) * scaleX - 0.5, 0, srcW - 1);
                    int x0 = (int)Math.Floor(sx);
                    int x1 = Math.Min(x0 + 1, srcW - 1);
                    double fx = sx - x0;

                    int i00 = (y0 * srcW + x0) * 4;
                    int i10 = (y0 * srcW + x1) * 4;
                    int i01 = (y1 * srcW + x0) * 4;
                    int i11 = (y1 * srcW + x1) * 4;
                    int outIdx = (y * dstW + x) * 4;
                    for (int c = 0; c < 4; c++)
                    {
                        double top = src[i00 + c] + (src[i10 + c] - src[i00 + c]) * fx;
                        double bot = src[i01 + c] + (src[i11 + c] - src[i01 + c]) * fx;
                        dst[outIdx + c] = (byte)Math.Clamp(Math.Round(top + (bot - top) * fy), 0, 255);
                    }
                }
            }
            return dst;
        }
    }
}
