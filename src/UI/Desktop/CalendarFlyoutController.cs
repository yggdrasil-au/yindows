#nullable enable
using System;
using yggdrasilKernel.Contracts.OS;
using yggdrasilKernel.Contracts.UI;
using yggdrasilKernel.UI.Core;

namespace yggdrasilKernel.UI.Desktop;

public enum CalendarFlyoutHitTarget {
    None,
    TodayDateLink,
    ViewModeButton,
    PrevButton,
    NextButton,
    GridCell,
    TodayButton,
}

/// <summary>
/// Interactive Windows 10-style dark-mode Gregorian calendar flyout anchored above
/// the taskbar clock. Supports live ticking clock, today link, Month/Year/Decade
/// drill-down, mouse wheel paging, and keyboard navigation.
/// </summary>
public sealed class CalendarFlyoutController {
    private const uint FlyoutBackgroundArgb = 0xFF202020u;
    private const uint FlyoutBorderArgb = 0xFF3A3A3Au;
    private const uint SectionDividerArgb = 0xFF333333u;
    private const uint HoverFillArgb = 0xFF35353Bu;
    private const uint ButtonSurfaceArgb = 0xFF2D2D33u;
    private const uint TodayAccentArgb = 0xFF0078D7u;
    private const uint DateLinkArgb = 0xFF4CC2FFu;
    private const uint DateLinkHoverArgb = 0xFF7FD5FFu;
    private const uint TextPrimaryArgb = 0xFFFFFFFFu;
    private const uint TextSecondaryArgb = 0xFFC8C8CEu;
    private const uint TextDimmedArgb = 0xFF7A7A82u;

    private readonly GregorianCalendarModel _model = new();
    private CalendarFlyoutHitTarget _hoveredTarget = CalendarFlyoutHitTarget.None;
    private int _hoveredCellIndex = -1;
    private int _lastHeaderYear = -1;
    private int _lastHeaderMonth = -1;
    private int _lastHeaderDay = -1;
    private int _lastHeaderHour = -1;
    private int _lastHeaderMinute = -1;
    private int _lastHeaderSecond = -1;
    private bool _lastHeader24Hour;

    public bool IsOpen { get; private set; }
    public GregorianCalendarModel Model => _model;

    public UiRect GetBounds(DesktopLayout desktopLayout) {
        return CalendarFlyoutLayout.Create(desktopLayout).FlyoutRect;
    }

    public void Open(DesktopLayout desktopLayout, DateTime localNow, ICompositor? compositor) {
        _model.ResetToDate(localNow);
        IsOpen = true;
        _hoveredTarget = CalendarFlyoutHitTarget.None;
        _hoveredCellIndex = -1;
        ResetHeaderCache();
        InvalidateFlyoutAndClock(desktopLayout, compositor);
    }

    public void Close(DesktopLayout desktopLayout, ICompositor? compositor) {
        if (!IsOpen) {
            return;
        }
        IsOpen = false;
        _hoveredTarget = CalendarFlyoutHitTarget.None;
        _hoveredCellIndex = -1;
        InvalidateFlyoutAndClock(desktopLayout, compositor);
    }

    public void Toggle(DesktopLayout desktopLayout, DateTime localNow, ICompositor? compositor) {
        if (IsOpen) {
            Close(desktopLayout, compositor);
        } else {
            Open(desktopLayout, localNow, compositor);
        }
    }

    public bool Update(
        UiInputSnapshot input,
        DateTime localNow,
        DesktopLayout desktopLayout,
        ITimeService? timeService,
        ICompositor? compositor
    ) {
        if (!IsOpen) {
            return false;
        }

        CalendarFlyoutLayout layout = CalendarFlyoutLayout.Create(desktopLayout);
        UpdateLiveHeaderCache(localNow, timeService, layout, compositor);
        UpdateHoverState(input.MouseX, input.MouseY, layout, localNow, compositor);

        if (HandleKeyboard(input, localNow, desktopLayout, layout, compositor)) {
            return true;
        }

        if (input.ScrollDelta != 0 && layout.FlyoutRect.Contains(input.MouseX, input.MouseY)) {
            if (input.ScrollDelta < 0) {
                _model.StepPrevious();
            } else {
                _model.StepNext();
            }
            compositor?.Invalidate(layout.FlyoutRect);
            return true;
        }

        if (input.LeftJustPressed) {
            HandleLeftClick(input.MouseX, input.MouseY, localNow, desktopLayout, layout, compositor);
        }

        return true;
    }

    public void Render(
        ICompositor compositor,
        DesktopLayout desktopLayout,
        DateTime localNow,
        ITimeService? timeService
    ) {
        if (!IsOpen) {
            return;
        }

        CalendarFlyoutLayout layout = CalendarFlyoutLayout.Create(desktopLayout);
        compositor.FillRect(layout.FlyoutRect, FlyoutBackgroundArgb);
        compositor.DrawRectOutline(layout.FlyoutRect, FlyoutBorderArgb, 1);

        RenderHeader(compositor, layout, localNow, timeService);
        DrawDivider(compositor, layout.FlyoutRect, layout.NavBarRect.Y);
        RenderNavBar(compositor, layout);

        if (_model.ViewMode == CalendarViewMode.Month) {
            RenderMonthGrid(compositor, layout, localNow);
        } else {
            RenderZoomGrid(compositor, layout, localNow);
        }

        DrawDivider(compositor, layout.FlyoutRect, layout.FooterRect.Y);
        RenderFooter(compositor, layout, localNow);
    }

    private void UpdateLiveHeaderCache(
        DateTime localNow,
        ITimeService? timeService,
        CalendarFlyoutLayout layout,
        ICompositor? compositor
    ) {
        bool use24h = timeService?.Use24HourClock ?? false;
        bool dayChanged = localNow.Year != _lastHeaderYear
            || localNow.Month != _lastHeaderMonth
            || localNow.Day != _lastHeaderDay;
        bool timeChanged = use24h != _lastHeader24Hour
            || localNow.Hour != _lastHeaderHour
            || localNow.Minute != _lastHeaderMinute
            || localNow.Second != _lastHeaderSecond;

        if (!dayChanged && !timeChanged) {
            return;
        }

        _lastHeaderYear = localNow.Year;
        _lastHeaderMonth = localNow.Month;
        _lastHeaderDay = localNow.Day;
        _lastHeaderHour = localNow.Hour;
        _lastHeaderMinute = localNow.Minute;
        _lastHeaderSecond = localNow.Second;
        _lastHeader24Hour = use24h;

        compositor?.Invalidate(dayChanged ? layout.FlyoutRect : layout.HeaderRect);
    }

    private void UpdateHoverState(
        int mouseX,
        int mouseY,
        CalendarFlyoutLayout layout,
        DateTime localNow,
        ICompositor? compositor
    ) {
        CalendarFlyoutHitTarget target = HitTest(mouseX, mouseY, layout, localNow, out int cellIndex);
        if (target == _hoveredTarget && cellIndex == _hoveredCellIndex) {
            return;
        }
        _hoveredTarget = target;
        _hoveredCellIndex = cellIndex;
        compositor?.Invalidate(layout.FlyoutRect);
    }

    private bool HandleKeyboard(
        UiInputSnapshot input,
        DateTime localNow,
        DesktopLayout desktopLayout,
        CalendarFlyoutLayout layout,
        ICompositor? compositor
    ) {
        for (int i = 0; i < input.Keys.Count; i++) {
            ConsoleKey key = input.Keys[i].Key;
            if (key == ConsoleKey.Escape) {
                Close(desktopLayout, compositor);
                return true;
            }
            if (key == ConsoleKey.PageUp) {
                _model.StepPrevious();
                compositor?.Invalidate(layout.FlyoutRect);
            } else if (key == ConsoleKey.PageDown) {
                _model.StepNext();
                compositor?.Invalidate(layout.FlyoutRect);
            } else if (key == ConsoleKey.Home) {
                _model.ResetToDate(localNow);
                compositor?.Invalidate(layout.FlyoutRect);
            }
        }
        return false;
    }

    private void HandleLeftClick(
        int mouseX,
        int mouseY,
        DateTime localNow,
        DesktopLayout desktopLayout,
        CalendarFlyoutLayout layout,
        ICompositor? compositor
    ) {
        if (!layout.FlyoutRect.Contains(mouseX, mouseY)) {
            if (!desktopLayout.TrayClockRect.Contains(mouseX, mouseY)
                && !desktopLayout.StartButtonRect.Contains(mouseX, mouseY)) {
                Close(desktopLayout, compositor);
            }
            return;
        }

        CalendarFlyoutHitTarget target = HitTest(mouseX, mouseY, layout, localNow, out int cellIndex);
        switch (target) {
            case CalendarFlyoutHitTarget.TodayDateLink:
            case CalendarFlyoutHitTarget.TodayButton:
                _model.ResetToDate(localNow);
                break;
            case CalendarFlyoutHitTarget.ViewModeButton:
                _model.ZoomOut();
                break;
            case CalendarFlyoutHitTarget.PrevButton:
                _model.StepPrevious();
                break;
            case CalendarFlyoutHitTarget.NextButton:
                _model.StepNext();
                break;
            case CalendarFlyoutHitTarget.GridCell:
                ApplyGridSelection(cellIndex, localNow);
                break;
            default:
                return;
        }

        _hoveredCellIndex = -1;
        compositor?.Invalidate(layout.FlyoutRect);
    }

    private void ApplyGridSelection(int cellIndex, DateTime localNow) {
        if (_model.ViewMode == CalendarViewMode.Month) {
            _model.SelectMonthDayCell(cellIndex, localNow);
        } else if (_model.ViewMode == CalendarViewMode.Year) {
            _model.SelectYearCell(cellIndex, localNow);
        } else {
            _model.SelectDecadeCell(cellIndex, localNow);
        }
    }

    private CalendarFlyoutHitTarget HitTest(
        int mouseX,
        int mouseY,
        CalendarFlyoutLayout layout,
        DateTime localNow,
        out int cellIndex
    ) {
        cellIndex = -1;
        if (!layout.FlyoutRect.Contains(mouseX, mouseY)) {
            return CalendarFlyoutHitTarget.None;
        }
        if (layout.TodayDateLinkRect.Contains(mouseX, mouseY)) {
            return CalendarFlyoutHitTarget.TodayDateLink;
        }
        if (layout.ViewModeButtonRect.Contains(mouseX, mouseY)) {
            return CalendarFlyoutHitTarget.ViewModeButton;
        }
        if (layout.PrevButtonRect.Contains(mouseX, mouseY)) {
            return CalendarFlyoutHitTarget.PrevButton;
        }
        if (layout.NextButtonRect.Contains(mouseX, mouseY)) {
            return CalendarFlyoutHitTarget.NextButton;
        }
        if (!_model.IsViewingToday(localNow) && layout.TodayButtonRect.Contains(mouseX, mouseY)) {
            return CalendarFlyoutHitTarget.TodayButton;
        }

        cellIndex = HitTestGridCell(mouseX, mouseY, layout);
        return cellIndex >= 0 ? CalendarFlyoutHitTarget.GridCell : CalendarFlyoutHitTarget.None;
    }

    private int HitTestGridCell(int mouseX, int mouseY, CalendarFlyoutLayout layout) {
        if (_model.ViewMode == CalendarViewMode.Month) {
            if (!layout.DayGridRect.Contains(mouseX, mouseY)) {
                return -1;
            }
            for (int i = 0; i < GregorianCalendarModel.MonthGridCellCount; i++) {
                if (layout.GetMonthCellRect(i).Contains(mouseX, mouseY)) {
                    return i;
                }
            }
            return -1;
        }
        if (!layout.GridAreaRect.Contains(mouseX, mouseY)) {
            return -1;
        }
        for (int i = 0; i < GregorianCalendarModel.ZoomGridCellCount; i++) {
            if (layout.GetZoomCellRect(i).Contains(mouseX, mouseY)) {
                return i;
            }
        }
        return -1;
    }

    private void RenderHeader(
        ICompositor compositor,
        CalendarFlyoutLayout layout,
        DateTime localNow,
        ITimeService? timeService
    ) {
        bool use24h = timeService?.Use24HourClock ?? false;
        string clockText = timeService is not null
            ? timeService.FormatTime(localNow, includeSeconds: true)
            : FallbackAssets.FormatTimeHms(localNow, use24h);
        compositor.DrawText(clockText, layout.ClockRect.X, layout.ClockRect.Y, layout.ClockFontSize, TextPrimaryArgb);

        string dateText = GregorianCalendarModel.FormatFullGregorianDate(localNow.Year, localNow.Month, localNow.Day);
        uint linkColor = _hoveredTarget == CalendarFlyoutHitTarget.TodayDateLink ? DateLinkHoverArgb : DateLinkArgb;
        compositor.DrawText(ClipText(compositor, dateText, layout.DateLinkFontSize, layout.TodayDateLinkRect.Width), layout.TodayDateLinkRect.X, layout.TodayDateLinkRect.Y, layout.DateLinkFontSize, linkColor);

        if (timeService is not null && !string.IsNullOrWhiteSpace(timeService.CurrentTimeZoneId)) {
            string tzText = timeService.CurrentTimeZoneId;
            compositor.DrawText(ClipText(compositor, tzText, layout.SmallFontSize, layout.TimeZoneRect.Width), layout.TimeZoneRect.X, layout.TimeZoneRect.Y, layout.SmallFontSize, TextDimmedArgb);
        }
    }

    private void RenderNavBar(ICompositor compositor, CalendarFlyoutLayout layout) {
        if (_hoveredTarget == CalendarFlyoutHitTarget.ViewModeButton) {
            compositor.FillRect(layout.ViewModeButtonRect, HoverFillArgb);
        }
        string label = _model.GetNavigationHeaderLabel();
        int textH = compositor.MeasureTextHeight(layout.BodyFontSize);
        int textY = layout.ViewModeButtonRect.Y + Math.Max(0, (layout.ViewModeButtonRect.Height - textH) / 2);
        compositor.DrawText(label, layout.ViewModeButtonRect.X + 4, textY, layout.BodyFontSize, TextPrimaryArgb);

        if (_hoveredTarget == CalendarFlyoutHitTarget.PrevButton) {
            compositor.FillRect(layout.PrevButtonRect, HoverFillArgb);
        }
        DrawChevron(compositor, layout.PrevButtonRect, pointUp: true, TextSecondaryArgb);

        if (_hoveredTarget == CalendarFlyoutHitTarget.NextButton) {
            compositor.FillRect(layout.NextButtonRect, HoverFillArgb);
        }
        DrawChevron(compositor, layout.NextButtonRect, pointUp: false, TextSecondaryArgb);
    }

    private void RenderMonthGrid(ICompositor compositor, CalendarFlyoutLayout layout, DateTime localNow) {
        for (int col = 0; col < 7; col++) {
            UiRect hdrRect = layout.GetWeekdayHeaderRect(col);
            DrawCenteredText(compositor, hdrRect, GregorianCalendarModel.ShortWeekdayNames[col], layout.SmallFontSize, TextSecondaryArgb);
        }

        CalendarDayCell[] cells = _model.BuildMonthGrid(localNow);
        for (int i = 0; i < cells.Length; i++) {
            CalendarDayCell cell = cells[i];
            if (cell.Day <= 0) {
                continue;
            }
            UiRect slot = layout.GetMonthCellRect(i);
            UiRect cellRect = InsetRect(slot, 1);
            bool hovered = _hoveredTarget == CalendarFlyoutHitTarget.GridCell && _hoveredCellIndex == i;
            RenderCellChrome(compositor, cellRect, cell.IsToday, cell.IsSelected, hovered);
            uint fg = cell.IsToday
                ? TextPrimaryArgb
                : cell.IsCurrentMonth
                    ? TextPrimaryArgb
                    : TextDimmedArgb;
            DrawCenteredText(compositor, cellRect, cell.Day.ToString(), layout.BodyFontSize, fg);
        }
    }

    private void RenderZoomGrid(ICompositor compositor, CalendarFlyoutLayout layout, DateTime localNow) {
        CalendarGridCell[] cells = _model.ViewMode == CalendarViewMode.Year
            ? _model.BuildYearGrid(localNow)
            : _model.BuildDecadeGrid(localNow);

        for (int i = 0; i < cells.Length; i++) {
            CalendarGridCell cell = cells[i];
            if (cell.Label.Length == 0) {
                continue;
            }
            UiRect cellRect = InsetRect(layout.GetZoomCellRect(i), 3);
            bool hovered = _hoveredTarget == CalendarFlyoutHitTarget.GridCell && _hoveredCellIndex == i;
            RenderCellChrome(compositor, cellRect, cell.IsCurrent, cell.IsSelected, hovered);
            uint fg = cell.IsCurrent || cell.IsInPrimaryRange ? TextPrimaryArgb : TextDimmedArgb;
            DrawCenteredText(compositor, cellRect, cell.Label, layout.BodyFontSize, fg);
        }
    }

    private static void RenderCellChrome(ICompositor compositor, UiRect rect, bool isCurrent, bool isSelected, bool isHovered) {
        if (isCurrent) {
            compositor.FillRect(rect, TodayAccentArgb);
            if (isSelected) {
                UiRect innerGap = InsetRect(rect, 2);
                compositor.DrawRectOutline(innerGap, FlyoutBackgroundArgb, 1);
            }
            return;
        }
        if (isHovered) {
            compositor.FillRect(rect, HoverFillArgb);
        }
        if (isSelected) {
            compositor.DrawRectOutline(rect, TodayAccentArgb, 2);
        }
    }

    private void RenderFooter(ICompositor compositor, CalendarFlyoutLayout layout, DateTime localNow) {
        string summary = _model.GetFooterDateSummary(localNow);
        string details = _model.GetFooterYearDetails();
        int lineH = compositor.MeasureTextHeight(layout.SmallFontSize);
        compositor.DrawText(ClipText(compositor, summary, layout.SmallFontSize, layout.FooterTextRect.Width), layout.FooterTextRect.X, layout.FooterTextRect.Y + 2, layout.SmallFontSize, TextPrimaryArgb);
        compositor.DrawText(ClipText(compositor, details, layout.SmallFontSize, layout.FooterTextRect.Width), layout.FooterTextRect.X, layout.FooterTextRect.Y + lineH + 5, layout.SmallFontSize, TextDimmedArgb);

        if (!_model.IsViewingToday(localNow)) {
            uint fill = _hoveredTarget == CalendarFlyoutHitTarget.TodayButton ? HoverFillArgb : ButtonSurfaceArgb;
            compositor.FillRect(layout.TodayButtonRect, fill);
            compositor.DrawRectOutline(layout.TodayButtonRect, TodayAccentArgb, 1);
            DrawCenteredText(compositor, layout.TodayButtonRect, "Today", layout.SmallFontSize, TextPrimaryArgb);
        }
    }

    private static void DrawDivider(ICompositor compositor, UiRect flyoutRect, int y) {
        compositor.FillRect(new UiRect(flyoutRect.X + 1, y, Math.Max(0, flyoutRect.Width - 2), 1), SectionDividerArgb);
    }

    private static void DrawChevron(ICompositor compositor, UiRect box, bool pointUp, uint argb) {
        int cx = box.X + box.Width / 2;
        int cy = box.Y + box.Height / 2;
        for (int row = 0; row < 4; row++) {
            int dy = pointUp ? row - 2 : 1 - row;
            int spread = row;
            compositor.FillRect(new UiRect(cx - spread, cy + dy, 2, 1), argb);
            compositor.FillRect(new UiRect(cx + spread - 1, cy + dy, 2, 1), argb);
        }
    }

    private static void DrawCenteredText(ICompositor compositor, UiRect rect, string text, int fontSize, uint argb) {
        int tw = compositor.MeasureTextWidth(text, fontSize);
        int th = compositor.MeasureTextHeight(fontSize);
        int tx = rect.X + Math.Max(0, (rect.Width - tw) / 2);
        int ty = rect.Y + Math.Max(0, (rect.Height - th) / 2);
        compositor.DrawText(text, tx, ty, fontSize, argb);
    }

    private static UiRect InsetRect(UiRect rect, int pad) {
        return new UiRect(
            rect.X + pad,
            rect.Y + pad,
            Math.Max(0, rect.Width - pad * 2),
            Math.Max(0, rect.Height - pad * 2)
        );
    }

    private static string ClipText(ICompositor compositor, string text, int fontSize, int maxWidth) {
        if (string.IsNullOrEmpty(text) || compositor.MeasureTextWidth(text, fontSize) <= maxWidth) {
            return text;
        }
        int len = text.Length;
        while (len > 1 && compositor.MeasureTextWidth(text.Substring(0, len) + "...", fontSize) > maxWidth) {
            len--;
        }
        return len > 1 ? text.Substring(0, len) + "..." : text.Substring(0, 1);
    }

    private void ResetHeaderCache() {
        _lastHeaderYear = -1;
        _lastHeaderMonth = -1;
        _lastHeaderDay = -1;
        _lastHeaderHour = -1;
        _lastHeaderMinute = -1;
        _lastHeaderSecond = -1;
    }

    private static void InvalidateFlyoutAndClock(DesktopLayout desktopLayout, ICompositor? compositor) {
        if (compositor is null) {
            return;
        }
        compositor.Invalidate(CalendarFlyoutLayout.Create(desktopLayout).FlyoutRect);
        compositor.Invalidate(desktopLayout.TrayClockRect);
    }
}
