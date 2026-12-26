using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using IslandTaskbar.Models;
using IslandTaskbar.Services;

namespace IslandTaskbar.ViewModels
{
    /// <summary>WinUI-free ViewModel for the 6x7 (42-cell) monthly calendar grid.</summary>
    internal sealed class CalendarViewModel : INotifyPropertyChanged, IDisposable
    {
        private readonly CalendarService _service;
        private readonly CultureInfo? _culture;
        private bool _disposed;
        private int _visibleYear;
        private int _visibleMonth;
        private DateTime _selectedDate;
        private string _monthYearTitle = string.Empty;
        private string _selectedDateTitle = string.Empty;
        private IReadOnlyList<string> _dayHeaders = Array.Empty<string>();

        internal CalendarViewModel(CalendarService service, CultureInfo? culture = null)
        {
            ArgumentNullException.ThrowIfNull(service);
            _service = service;
            _culture = culture;
            DateTime today = _service.Today;
            _visibleYear = today.Year;
            _visibleMonth = today.Month;
            _selectedDate = today;
            Days = new ObservableCollection<CalendarDayCell>();
            RefreshGrid(notifyHeaders: true);
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public int VisibleYear => _visibleYear;
        public int VisibleMonth => _visibleMonth;
        public DateTime SelectedDate => _selectedDate;
        public string MonthYearTitle => _monthYearTitle;
        public string SelectedDateTitle => _selectedDateTitle;
        public IReadOnlyList<string> DayHeaders => _dayHeaders;
        public ObservableCollection<CalendarDayCell> Days { get; }

        public void PreviousMonth()
        {
            if (_disposed) return;
            if (_visibleMonth == 1)
            {
                if (_visibleYear == 1) return;
                _visibleYear--;
                _visibleMonth = 12;
            }
            else
            {
                _visibleMonth--;
            }
            RefreshGrid(notifyHeaders: false);
        }

        public void NextMonth()
        {
            if (_disposed) return;
            if (_visibleMonth == 12)
            {
                if (_visibleYear == 9999) return;
                _visibleYear++;
                _visibleMonth = 1;
            }
            else
            {
                _visibleMonth++;
            }
            RefreshGrid(notifyHeaders: false);
        }

        // Page from the focused date, including an adjacent-month cell. Selection is independent.
        internal int Page(DateTime focused, int months)
        {
            if (_disposed || months is not (-1 or 1)) return -1;
            if ((focused.Year == 1 && focused.Month == 1 && months < 0) ||
                (focused.Year == 9999 && focused.Month == 12 && months > 0)) return -1;
            DateTime target = focused.Date.AddMonths(months);
            _visibleYear = target.Year;
            _visibleMonth = target.Month;
            RefreshGrid(notifyHeaders: false);
            return IndexOfDate(target);
        }

        internal int IndexOfDate(DateTime date)
        {
            for (int i = 0; i < Days.Count; i++)
                if (Days[i].Date == date.Date) return i;
            return -1;
        }

        public void GoToToday()
        {
            if (_disposed) return;
            DateTime today = _service.Today;
            _visibleYear = today.Year;
            _visibleMonth = today.Month;
            _selectedDate = today;
            RefreshGrid(notifyHeaders: true);
        }

        public void SelectDate(DateTime date)
        {
            if (_disposed) return;
            DateTime target = date.Date;
            _selectedDate = target;
            _visibleYear = target.Year;
            _visibleMonth = target.Month;
            RefreshGrid(notifyHeaders: false);
        }

        private void RefreshGrid(bool notifyHeaders)
        {
            DateTime today = _service.Today;
            _monthYearTitle = _service.GetMonthYearTitle(_visibleYear, _visibleMonth, _culture);
            _selectedDateTitle = _service.FormatSelectedDateTitle(_selectedDate, _culture);
            if (notifyHeaders || _dayHeaders.Count != 7)
            {
                _dayHeaders = _service.GetWeekdayHeaders(_culture);
            }

            var grid = _service.GetMonthGrid(_visibleYear, _visibleMonth, today, _selectedDate, _culture);
            Days.Clear();
            foreach (CalendarDayCell cell in grid)
            {
                Days.Add(cell);
            }

            OnPropertyChanged(nameof(VisibleYear));
            OnPropertyChanged(nameof(VisibleMonth));
            OnPropertyChanged(nameof(SelectedDate));
            OnPropertyChanged(nameof(MonthYearTitle));
            OnPropertyChanged(nameof(SelectedDateTitle));
            if (notifyHeaders) OnPropertyChanged(nameof(DayHeaders));
        }

        private void OnPropertyChanged(string propertyName) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Days.Clear();
        }
    }
}
