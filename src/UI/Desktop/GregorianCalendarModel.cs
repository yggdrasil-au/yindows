#nullable enable
using System;
using yggdrasilKernel.UI.Core;

namespace yggdrasilKernel.UI.Desktop;

public enum CalendarViewMode {
    Month = 0,
    Year = 1,
    Decade = 2,
}

public readonly record struct CalendarDayCell(
    int Year,
    int Month,
    int Day,
    bool IsCurrentMonth,
    bool IsToday,
    bool IsSelected
);

public readonly record struct CalendarGridCell(
    string Label,
    int ValueYear,
    int ValueMonth,
    bool IsInPrimaryRange,
    bool IsCurrent,
    bool IsSelected
);

/// <summary>
/// Pure Proleptic Gregorian calendar math and navigation state (years 1..9999).
/// Zero Cosmos dependencies, zero LINQ, zero reflection.
/// </summary>
public sealed class GregorianCalendarModel {
    public const int MinYear = 1;
    public const int MaxYear = 9999;
    public const int MonthGridCellCount = 42;
    public const int ZoomGridCellCount = 16;

    public static readonly string[] ShortWeekdayNames = {
        "Su", "Mo", "Tu", "We", "Th", "Fr", "Sa"
    };

    private static readonly string[] ShortMonthNames = {
        "Jan", "Feb", "Mar", "Apr", "May", "Jun",
        "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"
    };

    private static readonly int[] SakamotoOffsets = {
        0, 3, 2, 5, 0, 3, 5, 1, 4, 6, 2, 4
    };

    public CalendarViewMode ViewMode { get; private set; } = CalendarViewMode.Month;
    public int DisplayYear { get; private set; } = 2027;
    public int DisplayMonth { get; private set; } = 1;
    public int SelectedYear { get; private set; } = 2027;
    public int SelectedMonth { get; private set; } = 1;
    public int SelectedDay { get; private set; } = 1;

    public static bool IsLeapYear(int year) {
        return (year % 4 == 0 && year % 100 != 0) || (year % 400 == 0);
    }

    public static int DaysInMonth(int year, int month) {
        int y = Math.Clamp(year, MinYear, MaxYear);
        return month switch {
            2 => IsLeapYear(y) ? 29 : 28,
            4 or 6 or 9 or 11 => 30,
            _ => 31,
        };
    }

    /// <summary>
    /// Returns 0 = Sunday .. 6 = Saturday via Tomohiko Sakamoto's algorithm.
    /// </summary>
    public static int GetDayOfWeek(int year, int month, int day) {
        int y = Math.Clamp(year, MinYear, MaxYear);
        int m = Math.Clamp(month, 1, 12);
        int d = Math.Clamp(day, 1, DaysInMonth(y, m));
        if (m < 3) {
            y--;
        }
        return (y + y / 4 - y / 100 + y / 400 + SakamotoOffsets[m - 1] + d) % 7;
    }

    public static int GetDayOfYear(int year, int month, int day) {
        int y = Math.Clamp(year, MinYear, MaxYear);
        int m = Math.Clamp(month, 1, 12);
        int d = Math.Clamp(day, 1, DaysInMonth(y, m));
        int total = d;
        for (int index = 1; index < m; index++) {
            total += DaysInMonth(y, index);
        }
        return total;
    }

    public static string FormatFullGregorianDate(int year, int month, int day) {
        int y = Math.Clamp(year, MinYear, MaxYear);
        int m = Math.Clamp(month, 1, 12);
        int d = Math.Clamp(day, 1, DaysInMonth(y, m));
        int dow = GetDayOfWeek(y, m, d);
        return $"{FallbackAssets.WeekdayNames[dow]}, {FallbackAssets.MonthNames[m - 1]} {d}, {y}";
    }

    public void ResetToDate(DateTime localToday) {
        ViewMode = CalendarViewMode.Month;
        DisplayYear = Math.Clamp(localToday.Year, MinYear, MaxYear);
        DisplayMonth = Math.Clamp(localToday.Month, 1, 12);
        SelectedYear = DisplayYear;
        SelectedMonth = DisplayMonth;
        SelectedDay = Math.Clamp(localToday.Day, 1, DaysInMonth(SelectedYear, SelectedMonth));
    }

    public bool IsViewingToday(DateTime localToday) {
        return ViewMode == CalendarViewMode.Month
            && DisplayYear == localToday.Year
            && DisplayMonth == localToday.Month
            && SelectedYear == localToday.Year
            && SelectedMonth == localToday.Month
            && SelectedDay == localToday.Day;
    }

    public void StepPrevious() {
        switch (ViewMode) {
            case CalendarViewMode.Month:
                if (DisplayMonth > 1) {
                    DisplayMonth--;
                } else if (DisplayYear > MinYear) {
                    DisplayYear--;
                    DisplayMonth = 12;
                }
                break;
            case CalendarViewMode.Year:
                DisplayYear = Math.Max(MinYear, DisplayYear - 1);
                break;
            case CalendarViewMode.Decade:
                DisplayYear = Math.Max(MinYear, DisplayYear - 10);
                break;
        }
    }

    public void StepNext() {
        switch (ViewMode) {
            case CalendarViewMode.Month:
                if (DisplayMonth < 12) {
                    DisplayMonth++;
                } else if (DisplayYear < MaxYear) {
                    DisplayYear++;
                    DisplayMonth = 1;
                }
                break;
            case CalendarViewMode.Year:
                DisplayYear = Math.Min(MaxYear, DisplayYear + 1);
                break;
            case CalendarViewMode.Decade:
                DisplayYear = Math.Min(MaxYear, DisplayYear + 10);
                break;
        }
    }

    public void ZoomOut() {
        if (ViewMode == CalendarViewMode.Month) {
            ViewMode = CalendarViewMode.Year;
        } else if (ViewMode == CalendarViewMode.Year) {
            ViewMode = CalendarViewMode.Decade;
        }
    }

    public string GetNavigationHeaderLabel() {
        if (ViewMode == CalendarViewMode.Month) {
            return $"{FallbackAssets.MonthNames[DisplayMonth - 1]} {DisplayYear}";
        }
        if (ViewMode == CalendarViewMode.Year) {
            return DisplayYear.ToString();
        }
        int start = GetDecadeStart(DisplayYear);
        int end = Math.Min(MaxYear, start + 9);
        return $"{start} - {end}";
    }

    public string GetFooterDateSummary(DateTime localToday) {
        string full = FormatFullGregorianDate(SelectedYear, SelectedMonth, SelectedDay);
        bool isToday = SelectedYear == localToday.Year
            && SelectedMonth == localToday.Month
            && SelectedDay == localToday.Day;
        return isToday ? $"Today - {full}" : $"Selected: {full}";
    }

    public string GetFooterYearDetails() {
        int dayOfYear = GetDayOfYear(SelectedYear, SelectedMonth, SelectedDay);
        bool leap = IsLeapYear(SelectedYear);
        int totalDays = leap ? 366 : 365;
        string kind = leap ? "Leap year" : "Common year";
        return $"Day {dayOfYear} of {totalDays} ({kind})";
    }

    public CalendarDayCell[] BuildMonthGrid(DateTime localToday) {
        CalendarDayCell[] cells = new CalendarDayCell[MonthGridCellCount];
        int firstDow = GetDayOfWeek(DisplayYear, DisplayMonth, 1);
        int daysInCurrent = DaysInMonth(DisplayYear, DisplayMonth);

        GetPrevMonth(DisplayYear, DisplayMonth, out int prevYear, out int prevMonth);
        int daysInPrev = DaysInMonth(prevYear, prevMonth);

        GetNextMonth(DisplayYear, DisplayMonth, out int nextYear, out int nextMonth);

        int idx = 0;
        for (int lead = 0; lead < firstDow; lead++) {
            int day = daysInPrev - firstDow + 1 + lead;
            bool valid = !(DisplayYear == MinYear && DisplayMonth == 1);
            int cellYear = valid ? prevYear : 0;
            int cellMonth = valid ? prevMonth : 0;
            int cellDay = valid ? day : 0;
            cells[idx++] = CreateDayCell(cellYear, cellMonth, cellDay, isCurrentMonth: false, localToday);
        }

        for (int day = 1; day <= daysInCurrent && idx < MonthGridCellCount; day++) {
            cells[idx++] = CreateDayCell(DisplayYear, DisplayMonth, day, isCurrentMonth: true, localToday);
        }

        int trailDay = 1;
        while (idx < MonthGridCellCount) {
            bool valid = !(DisplayYear == MaxYear && DisplayMonth == 12);
            int cellYear = valid ? nextYear : 0;
            int cellMonth = valid ? nextMonth : 0;
            int cellDay = valid ? trailDay++ : 0;
            cells[idx++] = CreateDayCell(cellYear, cellMonth, cellDay, isCurrentMonth: false, localToday);
        }

        return cells;
    }

    public CalendarGridCell[] BuildYearGrid(DateTime localToday) {
        CalendarGridCell[] cells = new CalendarGridCell[ZoomGridCellCount];
        for (int i = 0; i < ZoomGridCellCount; i++) {
            int monthOffset = i;
            int year = DisplayYear + (monthOffset / 12);
            int month = (monthOffset % 12) + 1;
            bool inRange = year <= MaxYear;
            bool isPrimary = monthOffset < 12 && inRange;
            bool isCurrent = inRange && year == localToday.Year && month == localToday.Month;
            bool isSelected = inRange && year == SelectedYear && month == SelectedMonth;
            cells[i] = new CalendarGridCell(
                inRange ? ShortMonthNames[month - 1] : string.Empty,
                inRange ? year : 0,
                inRange ? month : 0,
                isPrimary,
                isCurrent,
                isSelected
            );
        }
        return cells;
    }

    public CalendarGridCell[] BuildDecadeGrid(DateTime localToday) {
        CalendarGridCell[] cells = new CalendarGridCell[ZoomGridCellCount];
        int decadeStart = GetDecadeStart(DisplayYear);
        int firstYear = decadeStart - 3;
        for (int i = 0; i < ZoomGridCellCount; i++) {
            int year = firstYear + i;
            bool inBounds = year >= MinYear && year <= MaxYear;
            bool isPrimary = inBounds && year >= decadeStart && year <= decadeStart + 9;
            bool isCurrent = inBounds && year == localToday.Year;
            bool isSelected = inBounds && year == SelectedYear;
            cells[i] = new CalendarGridCell(
                inBounds ? year.ToString() : string.Empty,
                inBounds ? year : 0,
                0,
                isPrimary,
                isCurrent,
                isSelected
            );
        }
        return cells;
    }

    public void SelectMonthDayCell(int cellIndex, DateTime localToday) {
        if (cellIndex < 0 || cellIndex >= MonthGridCellCount) {
            return;
        }
        CalendarDayCell cell = BuildMonthGrid(localToday)[cellIndex];
        if (cell.Year <= 0 || cell.Month <= 0 || cell.Day <= 0) {
            return;
        }
        SelectedYear = cell.Year;
        SelectedMonth = cell.Month;
        SelectedDay = cell.Day;
        if (!cell.IsCurrentMonth) {
            DisplayYear = cell.Year;
            DisplayMonth = cell.Month;
        }
    }

    public void SelectYearCell(int cellIndex, DateTime localToday) {
        if (cellIndex < 0 || cellIndex >= ZoomGridCellCount) {
            return;
        }
        CalendarGridCell cell = BuildYearGrid(localToday)[cellIndex];
        if (cell.ValueYear <= 0 || cell.ValueMonth <= 0) {
            return;
        }
        DisplayYear = cell.ValueYear;
        DisplayMonth = cell.ValueMonth;
        ViewMode = CalendarViewMode.Month;
    }

    public void SelectDecadeCell(int cellIndex, DateTime localToday) {
        if (cellIndex < 0 || cellIndex >= ZoomGridCellCount) {
            return;
        }
        CalendarGridCell cell = BuildDecadeGrid(localToday)[cellIndex];
        if (cell.ValueYear <= 0) {
            return;
        }
        DisplayYear = cell.ValueYear;
        ViewMode = CalendarViewMode.Year;
    }

    private CalendarDayCell CreateDayCell(int year, int month, int day, bool isCurrentMonth, DateTime localToday) {
        bool valid = year > 0 && month > 0 && day > 0;
        bool isToday = valid && year == localToday.Year && month == localToday.Month && day == localToday.Day;
        bool isSelected = valid && year == SelectedYear && month == SelectedMonth && day == SelectedDay;
        return new CalendarDayCell(year, month, day, isCurrentMonth, isToday, isSelected);
    }

    private static int GetDecadeStart(int year) {
        int clamped = Math.Clamp(year, MinYear, MaxYear);
        int start = (clamped / 10) * 10;
        return Math.Max(MinYear, start);
    }

    private static void GetPrevMonth(int year, int month, out int prevYear, out int prevMonth) {
        if (month > 1) {
            prevYear = year;
            prevMonth = month - 1;
        } else {
            prevYear = Math.Max(MinYear, year - 1);
            prevMonth = 12;
        }
    }

    private static void GetNextMonth(int year, int month, out int nextYear, out int nextMonth) {
        if (month < 12) {
            nextYear = year;
            nextMonth = month + 1;
        } else {
            nextYear = Math.Min(MaxYear, year + 1);
            nextMonth = 1;
        }
    }
}
