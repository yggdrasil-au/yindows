#nullable enable
using System;
using System.Collections.Generic;
using Xunit;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.UI.Core;
using yggdrasilKernel.UI.Desktop;

namespace Yggdrasil.Core.Tests;

public sealed class CalendarFlyoutTests {
    private sealed class FakeCompositor : ICompositor {
        public FakeCompositor(int width, int height, int scalePercent = 100) {
            Width = width;
            Height = height;
            ScalePercent = scalePercent;
        }
        public int Width { get; }
        public int Height { get; }
        public bool IsDirty => InvalidatedRects.Count > 0;
        public UiRect DirtyBounds => default;
        public bool HasTrueTypeFont => false;
        public int ScalePercent { get; }
        public int? CustomScalePercent => ScalePercent;
        public List<UiRect> InvalidatedRects { get; } = new();
        public int FillRectCalls { get; private set; }
        public int DrawTextCalls { get; private set; }

        public void SetScaleOverride(int? scalePercent) { }
        public void SetDisplayPhysicalSize(int? widthCm, int? heightCm) { }
        public int Scale(int logicalPx) => UiScaling.Scale(logicalPx, ScalePercent);
        public int ScaleFont(int logicalPx) => UiScaling.ScaleFont(logicalPx, ScalePercent);
        public void SetClipRect(UiRect? clipRect) { }
        public void BindDisplay() { }
        public void UnbindDisplay() { }
        public void SetFontBytes(byte[]? ttfBytes) { }
        public void SetCursorImage(int[] argbPixels, int width, int height) { }
        public void SetSolidBackground(uint argb) { }
        public void SetWallpaper(int[] argbPixels, int width, int height, uint tintOverlayArgb = 0) { }
        public void Invalidate(UiRect rect) => InvalidatedRects.Add(rect);
        public void InvalidateAll() => InvalidatedRects.Add(new UiRect(0, 0, Width, Height));
        public void DrawBackground(UiRect rect) { }
        public void FillRect(UiRect rect, uint argb) => FillRectCalls++;
        public void DrawRectOutline(UiRect rect, uint argb, int thickness = 1) { }
        public void FillCircle(int centerX, int centerY, int radius, uint argb) { }
        public void DrawArgbImage(int x, int y, int width, int height, int[] argbPixels) { }
        public void DrawScaledArgbImage(int x, int y, int dstWidth, int dstHeight, int srcWidth, int srcHeight, int[] argbPixels) { }
        public void DrawText(string text, int x, int y, int fontSize, uint argb) => DrawTextCalls++;
        public int MeasureTextWidth(string text, int fontSize) => (text?.Length ?? 0) * Math.Max(6, fontSize / 2);
        public int MeasureTextHeight(int fontSize) => fontSize + 2;
        public void Present(int cursorX, int cursorY) { }
        public void PaceIdleFrame() { }
    }

    private sealed class FakeTimeService : ITimeService {
        public string CurrentTimeZoneId => "Australia/Sydney";
        public string CurrentTimeZoneDisplayName => "Sydney";
        public bool Use24HourClock => false;
        public IReadOnlyList<TimeZoneSummary> GetAvailableTimeZones() => Array.Empty<TimeZoneSummary>();
        public DateTime GetUtcNow() => new(2027, 1, 2, 12, 36, 21, DateTimeKind.Utc);
        public DateTime GetLocalNow() => new(2027, 1, 2, 23, 36, 21);
        public DateTime ConvertUtcToLocal(DateTime utcTime) => utcTime;
        public string FormatTime(DateTime localTime, bool includeSeconds = false) =>
            FallbackAssets.FormatTimeHms(localTime, Use24HourClock);
        public bool TrySetTimeZone(string timeZoneId, out string error) { error = string.Empty; return true; }
        public bool TrySetTimeZoneByIndex(int oneBasedIndex, out string error) { error = string.Empty; return true; }
        public bool TrySetUse24HourClock(bool use24Hour, out string error) { error = string.Empty; return true; }
        public void InitializeFromRegistry() { }
    }

    [Theory]
    [InlineData(1900, false)]
    [InlineData(2000, true)]
    [InlineData(2024, true)]
    [InlineData(2027, false)]
    [InlineData(2100, false)]
    [InlineData(2400, true)]
    public void IsLeapYear_MatchesProlepticGregorianRules(int year, bool expected) {
        Assert.Equal(expected, GregorianCalendarModel.IsLeapYear(year));
        Assert.Equal(expected ? 29 : 28, GregorianCalendarModel.DaysInMonth(year, 2));
    }

    [Theory]
    [InlineData(1970, 1, 1)]
    [InlineData(2000, 2, 29)]
    [InlineData(2024, 2, 29)]
    [InlineData(2026, 12, 31)]
    [InlineData(2027, 1, 2)]
    [InlineData(2099, 12, 31)]
    public void GetDayOfWeek_MatchesSystemDateTime(int year, int month, int day) {
        int expected = (int)new DateTime(year, month, day).DayOfWeek;
        Assert.Equal(expected, GregorianCalendarModel.GetDayOfWeek(year, month, day));
    }

    [Fact]
    public void BuildMonthGrid_AlwaysReturns42Cells_WithExactJan2027Boundaries() {
        DateTime today = new(2027, 1, 2, 23, 36, 21);
        GregorianCalendarModel model = new();
        model.ResetToDate(today);

        CalendarDayCell[] grid = model.BuildMonthGrid(today);
        Assert.Equal(42, grid.Length);

        // Jan 1, 2027 is Friday (5) -> 5 leading Dec 2026 days (27..31).
        Assert.Equal(new CalendarDayCell(2026, 12, 27, false, false, false), grid[0]);
        Assert.Equal(new CalendarDayCell(2026, 12, 31, false, false, false), grid[4]);
        Assert.Equal(new CalendarDayCell(2027, 1, 1, true, false, false), grid[5]);
        Assert.Equal(new CalendarDayCell(2027, 1, 2, true, true, true), grid[6]);
        Assert.Equal(new CalendarDayCell(2027, 1, 31, true, false, false), grid[35]);
        // 6 trailing Feb 2027 days (1..6).
        Assert.Equal(new CalendarDayCell(2027, 2, 1, false, false, false), grid[36]);
        Assert.Equal(new CalendarDayCell(2027, 2, 6, false, false, false), grid[41]);
    }

    [Fact]
    public void Navigation_SupportsYearBoundaries_Clamping_DrillDown_AndOutOfMonthClick() {
        DateTime today = new(2027, 1, 2);
        GregorianCalendarModel model = new();
        model.ResetToDate(today);

        model.StepPrevious();
        Assert.Equal(2026, model.DisplayYear);
        Assert.Equal(12, model.DisplayMonth);
        model.StepNext();
        Assert.Equal(2027, model.DisplayYear);
        Assert.Equal(1, model.DisplayMonth);

        // Year 1 / Year 9999 clamping.
        model.ResetToDate(new DateTime(1, 1, 1));
        model.StepPrevious();
        Assert.Equal(1, model.DisplayYear);
        Assert.Equal(1, model.DisplayMonth);

        model.ResetToDate(new DateTime(9999, 12, 31));
        model.StepNext();
        Assert.Equal(9999, model.DisplayYear);
        Assert.Equal(12, model.DisplayMonth);

        // Drill-down: Month -> Year -> Decade -> select year -> select month.
        model.ResetToDate(today);
        model.ZoomOut();
        Assert.Equal(CalendarViewMode.Year, model.ViewMode);
        Assert.Equal("2027", model.GetNavigationHeaderLabel());
        model.ZoomOut();
        Assert.Equal(CalendarViewMode.Decade, model.ViewMode);
        Assert.Equal("2020 - 2029", model.GetNavigationHeaderLabel());
        model.SelectDecadeCell(3, today); // 2020 (since 2020-3=2017 -> index 3 is 2020)
        Assert.Equal(CalendarViewMode.Year, model.ViewMode);
        Assert.Equal(2020, model.DisplayYear);
        model.SelectYearCell(1, today); // Feb
        Assert.Equal(CalendarViewMode.Month, model.ViewMode);
        Assert.Equal(2020, model.DisplayYear);
        Assert.Equal(2, model.DisplayMonth);

        // Selecting leading out-of-month day switches display month.
        model.ResetToDate(today);
        model.SelectMonthDayCell(0, today); // Dec 27, 2026
        Assert.Equal(2026, model.DisplayYear);
        Assert.Equal(12, model.DisplayMonth);
        Assert.Equal(27, model.SelectedDay);
        Assert.False(model.IsViewingToday(today));
    }

    [Theory]
    [InlineData(800, 600, 100)]
    [InlineData(1024, 768, 100)]
    [InlineData(1920, 1080, 125)]
    [InlineData(1920, 1080, 150)]
    public void CalendarFlyoutLayout_FitsAboveTaskbar_WithoutOverlap(int width, int height, int scale) {
        DesktopLayout desktop = DesktopLayout.Create(width, height, scale);
        CalendarFlyoutLayout layout = CalendarFlyoutLayout.Create(desktop);

        Assert.True(layout.FlyoutRect.X >= 0);
        Assert.True(layout.FlyoutRect.Y >= 0);
        Assert.Equal(width, layout.FlyoutRect.Right);
        Assert.Equal(desktop.TaskbarRect.Y, layout.FlyoutRect.Bottom);

        Assert.True(layout.HeaderRect.Bottom <= layout.NavBarRect.Y);
        Assert.True(layout.NavBarRect.Bottom <= layout.GridAreaRect.Y);
        Assert.True(layout.GridAreaRect.Bottom <= layout.FooterRect.Y);
        Assert.True(layout.FooterRect.Bottom <= layout.FlyoutRect.Bottom);
        Assert.False(layout.PrevButtonRect.Intersects(layout.NextButtonRect));
        Assert.False(layout.ViewModeButtonRect.Intersects(layout.PrevButtonRect));
        Assert.False(layout.FooterTextRect.Intersects(layout.TodayButtonRect));

        for (int i = 0; i < 42; i++) {
            UiRect cell = layout.GetMonthCellRect(i);
            Assert.True(cell.Width > 0 && cell.Height > 0);
            Assert.True(layout.DayGridRect.Contains(cell.X, cell.Y));
            Assert.True(layout.DayGridRect.Contains(cell.Right - 1, cell.Bottom - 1));
        }
    }

    [Fact]
    public void CalendarFlyoutController_HandlesTogglePagingTodayDismissAndRender() {
        DateTime now = new(2027, 1, 2, 23, 36, 21);
        DesktopLayout desktop = DesktopLayout.Create(1024, 768, 100);
        CalendarFlyoutLayout layout = CalendarFlyoutLayout.Create(desktop);
        FakeCompositor compositor = new(1024, 768, 100);
        FakeTimeService time = new();
        CalendarFlyoutController flyout = new();

        Assert.False(flyout.IsOpen);
        flyout.Toggle(desktop, now, compositor);
        Assert.True(flyout.IsOpen);

        // Render produces draw calls without throwing.
        flyout.Render(compositor, desktop, now, time);
        Assert.True(compositor.FillRectCalls > 0);
        Assert.True(compositor.DrawTextCalls > 10);

        // Next button click moves to Feb 2027.
        UiInputSnapshot clickNext = new(layout.NextButtonRect.X + 4, layout.NextButtonRect.Y + 4, true, true, false, false, 0, false, Array.Empty<UiKeyPress>());
        Assert.True(flyout.Update(clickNext, now, desktop, time, compositor));
        Assert.Equal(2, flyout.Model.DisplayMonth);

        // Scroll up moves back to Jan 2027.
        UiInputSnapshot scrollUp = new(layout.GridAreaRect.X + 10, layout.GridAreaRect.Y + 10, false, false, false, false, -1, false, Array.Empty<UiKeyPress>());
        Assert.True(flyout.Update(scrollUp, now, desktop, time, compositor));
        Assert.Equal(1, flyout.Model.DisplayMonth);

        // Click Next then TodayDateLink jumps back to today.
        flyout.Update(clickNext, now, desktop, time, compositor);
        UiInputSnapshot clickToday = new(layout.TodayDateLinkRect.X + 8, layout.TodayDateLinkRect.Y + 4, true, true, false, false, 0, false, Array.Empty<UiKeyPress>());
        flyout.Update(clickToday, now, desktop, time, compositor);
        Assert.True(flyout.Model.IsViewingToday(now));

        // Escape dismisses flyout.
        UiInputSnapshot pressEsc = new(layout.FlyoutRect.X + 10, layout.FlyoutRect.Y + 10, false, false, false, false, 0, false, new[] { new UiKeyPress(ConsoleKey.Escape, '\0', false, false, false, false) });
        flyout.Update(pressEsc, now, desktop, time, compositor);
        Assert.False(flyout.IsOpen);

        // Reopen and click outside to dismiss.
        flyout.Open(desktop, now, compositor);
        UiInputSnapshot clickOutside = new(50, 50, true, true, false, false, 0, false, Array.Empty<UiKeyPress>());
        flyout.Update(clickOutside, now, desktop, time, compositor);
        Assert.False(flyout.IsOpen);

        // DesktopLayout HitTest returns TrayClock when Start menu is closed, OutsideStartMenu when open.
        Assert.Equal(DesktopHitTarget.TrayClock, desktop.HitTest(desktop.TrayClockRect.X + 4, desktop.TrayClockRect.Y + 4, isStartMenuOpen: false));
        Assert.Equal(DesktopHitTarget.OutsideStartMenu, desktop.HitTest(desktop.TrayClockRect.X + 4, desktop.TrayClockRect.Y + 4, isStartMenuOpen: true));
    }
}
