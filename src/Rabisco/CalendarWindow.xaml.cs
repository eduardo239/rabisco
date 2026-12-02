using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Rabisco.Interop;
using Rabisco.Models;
using Rabisco.Services;
using Rabisco.Theming;
using Windows.Graphics;
using VirtualKey = Windows.System.VirtualKey;
using WinRT.Interop;

namespace Rabisco;

/// <summary>Cartão de calendário compacto: marque datas importantes e o Rabisco avisa no dia.</summary>
public sealed partial class CalendarWindow : Window, INoteWindow
{
    private const int DefaultWidth = 300;
    private const int DefaultHeight = 440;
    private const int WeekRows = 6;
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(400);

    private sealed class DayCell
    {
        public required Grid Container { get; init; }
        public required Border Disc { get; init; }
        public required TextBlock Label { get; init; }
        public required Ellipse Dot { get; init; }
        public DateOnly Date { get; set; }
    }

    private readonly NoteManager _manager;
    private readonly nint _hwnd;
    private readonly DispatcherQueueTimer _layoutTimer;
    private readonly DispatcherQueueTimer _dayTimer;
    private readonly List<CalendarEvent> _events;
    private readonly List<TextBlock> _weekdayHeaders = new(7);
    private readonly DayCell[] _dayCells = new DayCell[7 * WeekRows];
    private DateOnly _today = Today();
    private DateOnly _selected = Today();
    private DateOnly _month = FirstOfMonth(Today());
    private DateOnly? _renderedEventsMonth;
    private bool _eventsDirty = true;
    private Brush _ink = ThemePalette.InkBrush;
    private Brush _marker = ThemePalette.KeywordBrush;
    private bool _layoutDirty;

    public CalendarWindow(Note note, NoteManager manager)
    {
        Note = note;
        _manager = manager;
        InitializeComponent();
        WindowTheme.Attach(this, RootGrid, ApplyColors);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);

        _hwnd = WindowNative.GetWindowHandle(this);
        NativeMethods.HideFromSwitchers(AppWindow, _hwnd);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsAlwaysOnTop = note.IsPinned;
        }

        RestoreBounds();

        _events = CalendarEvents.Parse(note.Content);
        _layoutTimer = DispatcherQueue.CreateTimer();
        _layoutTimer.Interval = SaveDelay;
        _layoutTimer.IsRepeating = false;
        _layoutTimer.Tick += (_, _) => FlushLayout();

        // Se a janela ficar aberta na virada do dia, o "hoje" acompanha.
        _dayTimer = DispatcherQueue.CreateTimer();
        _dayTimer.Interval = TimeSpan.FromMinutes(1);
        _dayTimer.IsRepeating = true;
        _dayTimer.Tick += (_, _) =>
        {
            if (Today() != _today)
            {
                _today = Today();
                Render();
            }
        };
        _dayTimer.Start();

        InitMonthGrid(CultureInfo.CurrentCulture);
        ApplyFont();
        UpdatePinButton();
        AppSettings.FontChanged += OnFontChanged;

        RootGrid.Loaded += (_, _) =>
        {
            ApplyColors();
            UpdateCaptionInset();
        };
        AppWindow.Changed += OnAppWindowChanged;
        Closed += OnClosed;
    }

    public Note Note { get; }

    public void BringToFront()
    {
        AppWindow.Show();
        Activate();
        NativeMethods.SetForegroundWindow(_hwnd);
    }

    public void FlushPendingChanges() => FlushLayout();

    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.Today);

    private static DateOnly FirstOfMonth(DateOnly date) => new(date.Year, date.Month, 1);

    private void OnClosed(object sender, WindowEventArgs args)
    {
        AppSettings.FontChanged -= OnFontChanged;
        _dayTimer.Stop();
        FlushLayout();
        _manager.OnWindowClosed(this);
    }

    // ---- Posição e tamanho ----

    private void RestoreBounds()
    {
        var scale = NativeMethods.GetDpiForWindow(_hwnd) / 96.0;
        var width = Note.Width > 0 ? Note.Width : (int)(DefaultWidth * scale);
        var height = Note.Height > 0 ? Note.Height : (int)(DefaultHeight * scale);

        if (Note.X is int x && Note.Y is int y)
        {
            var bounds = new RectInt32(x, y, width, height);
            // Ignora a posição salva se o monitor onde o cartão estava não existe mais.
            if (DisplayArea.GetFromRect(bounds, DisplayAreaFallback.None) is not null)
            {
                AppWindow.MoveAndResize(bounds);
                return;
            }
        }

        AppWindow.Resize(new SizeInt32(width, height));
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (args.DidSizeChange)
        {
            UpdateCaptionInset();
        }

        if (!args.DidPositionChange && !args.DidSizeChange)
        {
            return;
        }

        Note.X = sender.Position.X;
        Note.Y = sender.Position.Y;
        Note.Width = sender.Size.Width;
        Note.Height = sender.Size.Height;
        _layoutDirty = true;
        _layoutTimer.Stop();
        _layoutTimer.Start();
    }

    private void FlushLayout()
    {
        _layoutTimer.Stop();
        if (!_layoutDirty)
        {
            return;
        }

        _layoutDirty = false;
        _manager.SaveLayout(Note);
    }

    // Reserva espaço para o botão fechar desenhado pelo sistema.
    private void UpdateCaptionInset()
    {
        if (RootGrid.XamlRoot is { } root)
        {
            CaptionInsetColumn.Width = new GridLength(AppWindow.TitleBar.RightInset / root.RasterizationScale);
        }
    }

    // ---- Fonte e cores ----

    private void ApplyFont() => FontScope.FontFamily = NoteFonts.Get(AppSettings.FontKey).Family;

    private void OnFontChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(ApplyFont);

    private void ApplyColors()
    {
        var dark = RootGrid.ActualTheme == ElementTheme.Dark;
        _ink = ThemePalette.InkBrush;
        // Marcações (hoje, dias com evento) na cor de destaque do tema.
        _marker = ThemePalette.KeywordBrush;
        RootGrid.Background = ThemePalette.BackgroundBrush;
        TitleBarColors.Apply(AppWindow.TitleBar, dark);
        _eventsDirty = true;
        Render();
    }

    // ---- Calendário ----

    private void InitMonthGrid(CultureInfo culture)
    {
        for (var column = 0; column < 7; column++)
        {
            MonthGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        MonthGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(22) });
        for (var row = 0; row < WeekRows; row++)
        {
            MonthGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
        }

        var firstDay = culture.DateTimeFormat.FirstDayOfWeek;
        for (var column = 0; column < 7; column++)
        {
            var day = (DayOfWeek)(((int)firstDay + column) % 7);
            var header = new TextBlock
            {
                Text = culture.DateTimeFormat.GetShortestDayName(day).ToUpper(culture),
                FontSize = 11,
                Opacity = 0.65,
                Foreground = _ink,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(header, column);
            MonthGrid.Children.Add(header);
            _weekdayHeaders.Add(header);
        }

        for (var i = 0; i < _dayCells.Length; i++)
        {
            var label = new TextBlock
            {
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };

            var disc = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 1, 0, 0),
                Child = label,
            };

            var dot = new Ellipse
            {
                Width = 4,
                Height = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 1),
                Visibility = Visibility.Collapsed,
            };

            var container = new Grid { Background = ThemePalette.TransparentBrush };
            container.Children.Add(disc);
            container.Children.Add(dot);

            var cell = new DayCell { Container = container, Disc = disc, Label = label, Dot = dot };
            container.Tapped += (_, _) => Select(cell.Date);

            Grid.SetColumn(container, i % 7);
            Grid.SetRow(container, 1 + i / 7);
            MonthGrid.Children.Add(container);
            _dayCells[i] = cell;
        }
    }

    private void Render()
    {
        var culture = CultureInfo.CurrentCulture;
        var monthName = _month.ToString("MMMM yyyy", culture);
        MonthText.Text = char.ToUpper(monthName[0], culture) + monthName[1..];
        MonthText.Foreground = _ink;

        SelectedText.Text = _selected.ToString("dddd, d 'de' MMMM", culture);
        SelectedText.Foreground = _ink;

        UpdateMonthGrid(culture);
        if (_eventsDirty || _renderedEventsMonth != _month)
        {
            BuildEvents();
            _renderedEventsMonth = _month;
            _eventsDirty = false;
        }
    }

    private void UpdateMonthGrid(CultureInfo culture)
    {
        for (var i = 0; i < _weekdayHeaders.Count; i++)
        {
            _weekdayHeaders[i].Foreground = _ink;
        }

        var eventDays = _events.Select(e => e.Date).ToHashSet();
        var firstDay = culture.DateTimeFormat.FirstDayOfWeek;
        var offset = ((int)_month.DayOfWeek - (int)firstDay + 7) % 7;
        var start = _month.AddDays(-offset);
        var bgBrush = ThemePalette.BackgroundBrush;
        var inkBrush = ThemePalette.InkBrush;

        for (var i = 0; i < _dayCells.Length; i++)
        {
            var date = start.AddDays(i);
            var cell = _dayCells[i];
            var isToday = date == _today;
            var hasEvent = eventDays.Contains(date);

            cell.Date = date;
            cell.Label.Text = date.Day.ToString(culture);
            cell.Label.Foreground = isToday ? bgBrush : _ink;
            cell.Label.FontWeight = hasEvent ? FontWeights.Bold : FontWeights.Normal;

            cell.Disc.Background = isToday ? inkBrush : null;
            cell.Disc.BorderBrush = _ink;
            cell.Disc.BorderThickness = new Thickness(date == _selected ? 1.5 : 0);

            cell.Container.Opacity = date.Month == _month.Month ? 1 : 0.4;
            cell.Dot.Fill = _marker;
            cell.Dot.Visibility = hasEvent ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void BuildEvents()
    {
        EventsPanel.Children.Clear();

        var inMonth = _events
            .Where(e => e.Date.Year == _month.Year && e.Date.Month == _month.Month)
            .OrderBy(e => e.Date)
            .ThenBy(e => e.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        if (inMonth.Count == 0)
        {
            EventsPanel.Children.Add(new TextBlock
            {
                Text = "Nenhuma data marcada neste mês.",
                FontSize = 12,
                Opacity = 0.65,
                Foreground = _ink,
                Margin = new Thickness(0, 4, 0, 0),
            });
            return;
        }

        foreach (var ev in inMonth)
        {
            EventsPanel.Children.Add(CreateEventRow(ev));
        }
    }

    private UIElement CreateEventRow(CalendarEvent ev)
    {
        var isToday = ev.Date == _today;

        var row = new Grid
        {
            ColumnSpacing = 8,
            Background = ThemePalette.TransparentBrush,
            Opacity = ev.Date < _today ? 0.55 : 1,
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var day = new TextBlock
        {
            Text = ev.Date.Day.ToString("00", CultureInfo.CurrentCulture),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = isToday ? _marker : _ink,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var title = new TextBlock
        {
            Text = ev.Title,
            FontSize = 13,
            FontWeight = isToday ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = _ink,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(title, 1);

        var remove = new Button
        {
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            Background = ThemePalette.TransparentBrush,
            BorderThickness = new Thickness(0),
            Content = new FontIcon { Glyph = "", FontSize = 10 },
        };
        AutomationProperties.SetName(remove, "Remover evento");
        remove.Tapped += (_, e) => e.Handled = true;
        remove.Click += (_, _) => RemoveEvent(ev);
        Grid.SetColumn(remove, 2);

        row.Children.Add(day);
        row.Children.Add(title);
        row.Children.Add(remove);
        row.Tapped += (_, _) => Select(ev.Date);
        return row;
    }

    private void Select(DateOnly date)
    {
        var previousSelected = _selected;
        _selected = date;
        var targetMonth = FirstOfMonth(date);
        if (targetMonth == _month)
        {
            SelectedText.Text = _selected.ToString("dddd, d 'de' MMMM", CultureInfo.CurrentCulture);
            foreach (var cell in _dayCells)
            {
                if (cell.Date == previousSelected)
                {
                    cell.Disc.BorderThickness = new Thickness(0);
                }
                else if (cell.Date == _selected)
                {
                    cell.Disc.BorderThickness = new Thickness(1.5);
                }
            }

            return;
        }

        _month = targetMonth;
        Render();
    }

    private void ShiftMonth(int months)
    {
        _month = _month.AddMonths(months);
        // A data selecionada acompanha o mês exibido, para o novo evento cair onde o usuário está olhando.
        var day = Math.Min(_selected.Day, DateTime.DaysInMonth(_month.Year, _month.Month));
        _selected = new DateOnly(_month.Year, _month.Month, day);
        Render();
    }

    private void PreviousMonth_Click(object sender, RoutedEventArgs e) => ShiftMonth(-1);

    private void NextMonth_Click(object sender, RoutedEventArgs e) => ShiftMonth(1);

    private void Today_Click(object sender, RoutedEventArgs e) => Select(_today);

    // ---- Eventos ----

    private void AddEvent()
    {
        var title = AddBox.Text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (title.Length == 0)
        {
            return;
        }

        var added = new CalendarEvent(_selected, title);
        _events.Add(added);
        AddBox.Text = string.Empty;
        Persist();
        Render();
        _manager.NotifyAdded(Note, added);
    }

    private void RemoveEvent(CalendarEvent ev)
    {
        _events.Remove(ev);
        Persist();
        Render();
    }

    private void Persist()
    {
        _eventsDirty = true;
        Note.Content = CalendarEvents.Serialize(_events);
        _manager.SaveContent(Note);
    }

    private void Add_Click(object sender, RoutedEventArgs e) => AddEvent();

    private void AddBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            AddEvent();
            e.Handled = true;
        }
    }

    // ---- Barra superior e menu ----

    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        Note.IsPinned = !Note.IsPinned;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = Note.IsPinned;
        }

        UpdatePinButton();
        _manager.SaveLayout(Note);
    }

    private void UpdatePinButton()
    {
        PinIcon.Glyph = Note.IsPinned ? "" : "";
        var label = Note.IsPinned ? "Desafixar do topo" : "Fixar sempre no topo";
        AutomationProperties.SetName(PinButton, label);
    }

    private void MoreFlyout_Opening(object sender, object e)
    {
        DeleteButton.Visibility = Visibility.Visible;
        DeleteConfirmPanel.Visibility = Visibility.Collapsed;
    }

    private void ShowList_Click(object sender, RoutedEventArgs e)
    {
        MoreFlyout.Hide();
        App.Current.ShowMainWindow();
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (Note.IsEmpty)
        {
            MoreFlyout.Hide();
            _manager.Delete(Note);
            return;
        }

        DeleteButton.Visibility = Visibility.Collapsed;
        DeleteConfirmPanel.Visibility = Visibility.Visible;
    }

    private void CancelDelete_Click(object sender, RoutedEventArgs e)
    {
        DeleteButton.Visibility = Visibility.Visible;
        DeleteConfirmPanel.Visibility = Visibility.Collapsed;
    }

    private void ConfirmDelete_Click(object sender, RoutedEventArgs e)
    {
        MoreFlyout.Hide();
        _manager.Delete(Note);
    }
}
