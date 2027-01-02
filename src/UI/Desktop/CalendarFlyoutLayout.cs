#nullable enable
using System;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.UI.Core;

namespace yggdrasilKernel.UI.Desktop;

public sealed class CalendarFlyoutLayout {
    private CalendarFlyoutLayout(
        int scalePercent,
        UiRect flyoutRect,
        UiRect headerRect,
        UiRect clockRect,
        UiRect todayDateLinkRect,
        UiRect timeZoneRect,
        UiRect navBarRect,
        UiRect viewModeButtonRect,
        UiRect prevButtonRect,
        UiRect nextButtonRect,
        UiRect gridAreaRect,
        UiRect weekdayRowRect,
        UiRect dayGridRect,
        UiRect footerRect,
        UiRect footerTextRect,
        UiRect todayButtonRect,
        int clockFontSize,
        int dateLinkFontSize,
        int bodyFontSize,
        int smallFontSize
    ) {
        ScalePercent = scalePercent;
        FlyoutRect = flyoutRect;
        HeaderRect = headerRect;
        ClockRect = clockRect;
        TodayDateLinkRect = todayDateLinkRect;
        TimeZoneRect = timeZoneRect;
        NavBarRect = navBarRect;
        ViewModeButtonRect = viewModeButtonRect;
        PrevButtonRect = prevButtonRect;
        NextButtonRect = nextButtonRect;
        GridAreaRect = gridAreaRect;
        WeekdayRowRect = weekdayRowRect;
        DayGridRect = dayGridRect;
        FooterRect = footerRect;
        FooterTextRect = footerTextRect;
        TodayButtonRect = todayButtonRect;
        ClockFontSize = clockFontSize;
        DateLinkFontSize = dateLinkFontSize;
        BodyFontSize = bodyFontSize;
        SmallFontSize = smallFontSize;
    }

    public int ScalePercent { get; }
    public UiRect FlyoutRect { get; }
    public UiRect HeaderRect { get; }
    public UiRect ClockRect { get; }
    public UiRect TodayDateLinkRect { get; }
    public UiRect TimeZoneRect { get; }
    public UiRect NavBarRect { get; }
    public UiRect ViewModeButtonRect { get; }
    public UiRect PrevButtonRect { get; }
    public UiRect NextButtonRect { get; }
    public UiRect GridAreaRect { get; }
    public UiRect WeekdayRowRect { get; }
    public UiRect DayGridRect { get; }
    public UiRect FooterRect { get; }
    public UiRect FooterTextRect { get; }
    public UiRect TodayButtonRect { get; }
    public int ClockFontSize { get; }
    public int DateLinkFontSize { get; }
    public int BodyFontSize { get; }
    public int SmallFontSize { get; }

    public static CalendarFlyoutLayout Create(DesktopLayout desktopLayout) {
        int scale = desktopLayout.ScalePercent;
        int maxW = Math.Max(220, desktopLayout.ScreenBounds.Width);
        int maxH = Math.Max(240, desktopLayout.TaskbarRect.Y);
        int width = Math.Min(UiScaling.Scale(344, scale), maxW);
        int height = Math.Min(UiScaling.Scale(436, scale), maxH);
        int x = Math.Max(0, desktopLayout.ScreenBounds.Width - width);
        int y = Math.Max(0, desktopLayout.TaskbarRect.Y - height);
        UiRect flyoutRect = new(x, y, width, height);

        int padX = UiScaling.Scale(18, scale);
        int innerW = Math.Max(120, width - padX * 2);

        int headerH = Math.Min(UiScaling.Scale(100, scale), Math.Max(68, height / 4));
        int navH = UiScaling.Scale(38, scale);
        int footerH = Math.Min(UiScaling.Scale(58, scale), Math.Max(46, height / 7));
        int gridH = Math.Max(112, height - headerH - navH - footerH);

        UiRect headerRect = new(x, y, width, headerH);
        int clockFont = UiScaling.ScaleFont(30, scale);
        int dateLinkFont = UiScaling.ScaleFont(13, scale);
        int bodyFont = UiScaling.ScaleFont(13, scale);
        int smallFont = UiScaling.ScaleFont(11, scale);

        int clockH = Math.Max(26, headerH * 42 / 100);
        int dateH = Math.Max(16, headerH * 24 / 100);
        int tzH = Math.Max(14, headerH - clockH - dateH - UiScaling.Scale(12, scale));
        UiRect clockRect = new(x + padX, y + UiScaling.Scale(8, scale), innerW, clockH);
        UiRect todayDateLinkRect = new(x + padX, clockRect.Bottom + UiScaling.Scale(2, scale), innerW, dateH);
        UiRect timeZoneRect = new(x + padX, todayDateLinkRect.Bottom + 1, innerW, tzH);

        UiRect navBarRect = new(x, headerRect.Bottom, width, navH);
        int navBtnSize = Math.Min(UiScaling.Scale(32, scale), Math.Max(22, navH - 4));
        int navBtnY = navBarRect.Y + (navH - navBtnSize) / 2;
        int navGap = UiScaling.Scale(4, scale);
        UiRect nextButtonRect = new(x + width - padX - navBtnSize, navBtnY, navBtnSize, navBtnSize);
        UiRect prevButtonRect = new(nextButtonRect.X - navGap - navBtnSize, navBtnY, navBtnSize, navBtnSize);
        UiRect viewModeButtonRect = new(
            x + padX,
            navBtnY,
            Math.Max(80, prevButtonRect.X - (x + padX) - navGap),
            navBtnSize
        );

        UiRect gridAreaRect = new(x + padX, navBarRect.Bottom, innerW, gridH);
        int weekdayH = UiScaling.Scale(24, scale);
        UiRect weekdayRowRect = new(gridAreaRect.X, gridAreaRect.Y, innerW, weekdayH);
        UiRect dayGridRect = new(gridAreaRect.X, weekdayRowRect.Bottom, innerW, Math.Max(84, gridH - weekdayH - UiScaling.Scale(6, scale)));

        UiRect footerRect = new(x, headerRect.Bottom + navH + gridH, width, Math.Max(0, flyoutRect.Bottom - (headerRect.Bottom + navH + gridH)));
        int todayBtnW = UiScaling.Scale(68, scale);
        int todayBtnH = Math.Min(UiScaling.Scale(28, scale), Math.Max(22, footerRect.Height - 10));
        UiRect todayButtonRect = new(
            x + width - padX - todayBtnW,
            footerRect.Y + Math.Max(0, (footerRect.Height - todayBtnH) / 2),
            todayBtnW,
            todayBtnH
        );
        UiRect footerTextRect = new(
            x + padX,
            footerRect.Y + UiScaling.Scale(6, scale),
            Math.Max(60, todayButtonRect.X - (x + padX) - UiScaling.Scale(8, scale)),
            Math.Max(16, footerRect.Height - UiScaling.Scale(12, scale))
        );

        return new CalendarFlyoutLayout(
            scale,
            flyoutRect,
            headerRect,
            clockRect,
            todayDateLinkRect,
            timeZoneRect,
            navBarRect,
            viewModeButtonRect,
            prevButtonRect,
            nextButtonRect,
            gridAreaRect,
            weekdayRowRect,
            dayGridRect,
            footerRect,
            footerTextRect,
            todayButtonRect,
            clockFont,
            dateLinkFont,
            bodyFont,
            smallFont
        );
    }

    public UiRect GetMonthCellRect(int index) {
        if (index < 0 || index >= GregorianCalendarModel.MonthGridCellCount) {
            return new UiRect(0, 0, 0, 0);
        }
        return ComputeGridSlot(DayGridRect, 7, 6, index % 7, index / 7);
    }

    public UiRect GetWeekdayHeaderRect(int col) {
        if (col < 0 || col >= 7) {
            return new UiRect(0, 0, 0, 0);
        }
        return ComputeGridSlot(WeekdayRowRect, 7, 1, col, 0);
    }

    public UiRect GetZoomCellRect(int index) {
        if (index < 0 || index >= GregorianCalendarModel.ZoomGridCellCount) {
            return new UiRect(0, 0, 0, 0);
        }
        return ComputeGridSlot(GridAreaRect, 4, 4, index % 4, index / 4);
    }

    private static UiRect ComputeGridSlot(UiRect area, int cols, int rows, int col, int row) {
        int x0 = area.X + (area.Width * col) / cols;
        int x1 = area.X + (area.Width * (col + 1)) / cols;
        int y0 = area.Y + (area.Height * row) / rows;
        int y1 = area.Y + (area.Height * (row + 1)) / rows;
        return new UiRect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }
}
