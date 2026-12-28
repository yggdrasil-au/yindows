#nullable enable
using System;

namespace yggdrasilKernel.UI.Core;

public static class FallbackAssets {
    /* :: :: Palette Constants :: START :: */

    public const uint DesktopBackgroundArgb = 0xFF005A9Eu;
    public const uint LockBackgroundArgb = 0xFF004275u;
    public const uint TaskbarBackgroundArgb = 0xFF171717u;
    public const uint StartMenuBackgroundArgb = 0xFF202020u;
    public const uint StartMenuAppsPanelArgb = 0xFF282828u;
    public const uint StartButtonHoverArgb = 0xFF2C2C2Cu;
    public const uint AccentBlueArgb = 0xFF0078D7u;
    public const uint ControlSurfaceArgb = 0xCC1E1E1Eu;
    public const uint ControlBorderArgb = 0xFF666666u;
    public const uint TextPrimaryArgb = 0xFFFFFFFFu;
    public const uint TextSecondaryArgb = 0xFFD0D0D0u;
    public const uint TextMutedArgb = 0xFF9A9A9Au;
    public const uint ErrorTextArgb = 0xFFFF6B6Bu;
    public const uint WarningTextArgb = 0xFFFFD466u;
    public const uint ScrimDarkArgb = 0x66000000u;
    public const uint TextShadowArgb = 0x80000000u;

    /* :: :: Palette Constants :: END :: */
    // //
    /* :: :: Invariant Calendar Strings :: START :: */

    public static readonly string[] WeekdayNames = {
        "Sunday",
        "Monday",
        "Tuesday",
        "Wednesday",
        "Thursday",
        "Friday",
        "Saturday",
    };

    public static readonly string[] MonthNames = {
        "January",
        "February",
        "March",
        "April",
        "May",
        "June",
        "July",
        "August",
        "September",
        "October",
        "November",
        "December",
    };

    public static string FormatTimeHm(DateTime localTime, bool use24Hour = false) {
        if (use24Hour) {
            return $"{localTime.Hour:D2}:{localTime.Minute:D2}";
        }

        int hour12 = localTime.Hour % 12;
        if (hour12 == 0) {
            hour12 = 12;
        }
        string meridiem = localTime.Hour >= 12 ? "PM" : "AM";
        return $"{hour12}:{localTime.Minute:D2} {meridiem}";
    }

    public static string FormatTimeHms(DateTime localTime, bool use24Hour = false) {
        if (use24Hour) {
            return $"{localTime.Hour:D2}:{localTime.Minute:D2}:{localTime.Second:D2}";
        }

        int hour12 = localTime.Hour % 12;
        if (hour12 == 0) {
            hour12 = 12;
        }
        string meridiem = localTime.Hour >= 12 ? "PM" : "AM";
        return $"{hour12:D2}:{localTime.Minute:D2}:{localTime.Second:D2} {meridiem}";
    }

    public static string FormatLockDate(DateTime localTime) {
        int dayOfWeek = (int)localTime.DayOfWeek;
        string weekday = dayOfWeek >= 0 && dayOfWeek < WeekdayNames.Length
            ? WeekdayNames[dayOfWeek]
            : WeekdayNames[0];

        int monthIndex = localTime.Month - 1;
        string month = monthIndex >= 0 && monthIndex < MonthNames.Length
            ? MonthNames[monthIndex]
            : MonthNames[0];

        return $"{weekday}, {month} {localTime.Day}";
    }

    public static string FormatTrayDate(DateTime localTime) {
        return $"{localTime.Day:D2}/{localTime.Month:D2}/{localTime.Year:D4}";
    }

    /* :: :: Invariant Calendar Strings :: END :: */
    // //
    /* :: :: Fallback Icons :: START :: */

    public const int CursorWidth = 32;
    public const int CursorHeight = 32;
    public const int StartLogoWidth = 32;
    public const int StartLogoHeight = 32;

    public static readonly int[] CursorPixels = BuildArrowCursorPixels();
    public static readonly int[] StartLogoPixels = BuildStartLogoPixels();

    private static int[] BuildArrowCursorPixels() {
        int[] pixels = new int[CursorWidth * CursorHeight];
        const int black = unchecked((int)0xFF000000u);
        const int white = unchecked((int)0xFFFFFFFFu);

        // 19px tall geometric pointer with 1px black outline and hotspot at (0, 0).
        string[] rows = {
            "X...............",
            "XX..............",
            "XOX.............",
            "XOOX............",
            "XOOOX...........",
            "XOOOOX..........",
            "XOOOOOX.........",
            "XOOOOOOX........",
            "XOOOOOOOX.......",
            "XOOOOOOOOX......",
            "XOOOOOOOOOX.....",
            "XOOOOOOXXXXX....",
            "XOOOXOOX........",
            "XOOX.XOOX.......",
            "XOX..XOOX.......",
            "XX....XOOX......",
            "X.....XOOX......",
            ".......XX.......",
        };

        for (int y = 0; y < rows.Length && y < CursorHeight; y++) {
            string row = rows[y];
            for (int x = 0; x < row.Length && x < CursorWidth; x++) {
                char c = row[x];
                if (c == 'X') {
                    pixels[y * CursorWidth + x] = black;
                } else if (c == 'O') {
                    pixels[y * CursorWidth + x] = white;
                }
            }
        }

        return pixels;
    }

    private static int[] BuildStartLogoPixels() {
        int[] pixels = new int[StartLogoWidth * StartLogoHeight];
        const int paneColor = unchecked((int)0xFFFFFFFFu);

        // 4-pane 20x20 geometric Windows 10 logo centered inside 32x32.
        const int offset = 6;
        const int paneSize = 9;
        const int gap = 2;

        FillIconPane(pixels, StartLogoWidth, offset, offset, paneSize, paneSize, paneColor);
        FillIconPane(pixels, StartLogoWidth, offset + paneSize + gap, offset, paneSize, paneSize, paneColor);
        FillIconPane(pixels, StartLogoWidth, offset, offset + paneSize + gap, paneSize, paneSize, paneColor);
        FillIconPane(pixels, StartLogoWidth, offset + paneSize + gap, offset + paneSize + gap, paneSize, paneSize, paneColor);

        return pixels;
    }

    private static void FillIconPane(
        int[] buffer,
        int stride,
        int startX,
        int startY,
        int width,
        int height,
        int argb
    ) {
        for (int y = startY; y < startY + height; y++) {
            int rowOffset = y * stride;
            for (int x = startX; x < startX + width; x++) {
                buffer[rowOffset + x] = argb;
            }
        }
    }

    /* :: :: Fallback Icons :: END :: */
    // //
    /* :: :: Bilinear Sampling :: START :: */

    public static int SampleBilinearPremultiplied(int p00, int p10, int p01, int p11, int fx, int fy) {
        long fxInv = 256 - fx;
        long fyInv = 256 - fy;
        long w00 = fxInv * fyInv;
        long w10 = fx * fyInv;
        long w01 = fxInv * fy;
        long w11 = (long)fx * fy;

        long a00 = (uint)p00 >> 24;
        long a10 = (uint)p10 >> 24;
        long a01 = (uint)p01 >> 24;
        long a11 = (uint)p11 >> 24;

        long aw00 = a00 * w00;
        long aw10 = a10 * w10;
        long aw01 = a01 * w01;
        long aw11 = a11 * w11;

        long aSum = aw00 + aw10 + aw01 + aw11;
        int outA = (int)((aSum + 32768L) >> 16);
        if (outA <= 0 || aSum <= 0) {
            return 0;
        }

        long rPre = ((p00 >> 16) & 0xFF) * aw00
            + ((p10 >> 16) & 0xFF) * aw10
            + ((p01 >> 16) & 0xFF) * aw01
            + ((p11 >> 16) & 0xFF) * aw11;
        long gPre = ((p00 >> 8) & 0xFF) * aw00
            + ((p10 >> 8) & 0xFF) * aw10
            + ((p01 >> 8) & 0xFF) * aw01
            + ((p11 >> 8) & 0xFF) * aw11;
        long bPre = (p00 & 0xFF) * aw00
            + (p10 & 0xFF) * aw10
            + (p01 & 0xFF) * aw01
            + (p11 & 0xFF) * aw11;

        long half = aSum / 2;
        int outR = (int)Math.Clamp((rPre + half) / aSum, 0, 255);
        int outG = (int)Math.Clamp((gPre + half) / aSum, 0, 255);
        int outB = (int)Math.Clamp((bPre + half) / aSum, 0, 255);

        return (outA << 24) | (outR << 16) | (outG << 8) | outB;
    }

    /* :: :: Bilinear Sampling :: END :: */
}
