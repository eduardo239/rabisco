using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Rabisco.Models;
using Rabisco.Services;
using Rabisco.Theming;

namespace Rabisco;

/// <summary>Cartão de relógio: hora atual e data, com formato 12/24 horas e segundos opcionais.</summary>
public sealed partial class ClockWindow : Window, INoteWindow
{
    private readonly NoteManager _manager;
    private readonly CardFrame _frame;
    private readonly DispatcherQueueTimer _tick;
    private bool _hour24 = true;
    private bool _seconds = true;
    private bool _syncing;

    public ClockWindow(Note note, NoteManager manager)
    {
        Note = note;
        _manager = manager;
        InitializeComponent();

        _frame = new CardFrame(
            this, note, manager,
            new CardParts(RootGrid, DragRegion, CaptionInsetColumn, PinButton, PinIcon, MoreFlyout, ShowListButton, DeleteButton, DeleteConfirmPanel, CancelDeleteButton, ConfirmDeleteButton),
            defaultWidth: 320,
            defaultHeight: 180);

        ParseOptions();
        ApplyFont();
        AppSettings.FontChanged += OnFontChanged;
        MoreFlyout.Opening += (_, _) => SyncToggles();

        _tick = DispatcherQueue.CreateTimer();
        _tick.Interval = TimeSpan.FromMilliseconds(500);
        _tick.IsRepeating = true;
        _tick.Tick += (_, _) => UpdateClock();
        _tick.Start();
        UpdateClock();

        Closed += OnClosed;
    }

    public Note Note { get; }

    public void BringToFront() => _frame.BringToFront();

    public void FlushPendingChanges() => _frame.FlushLayout();

    private void OnClosed(object sender, WindowEventArgs args)
    {
        _tick.Stop();
        AppSettings.FontChanged -= OnFontChanged;
        _frame.Close();
        _manager.OnWindowClosed(this);
    }

    // ---- Opções (guardadas no conteúdo da nota: "24h,sec") ----

    private void ParseOptions()
    {
        var tokens = Note.Content.Split(',', StringSplitOptions.TrimEntries);
        _hour24 = !tokens.Contains("12h");
        _seconds = !tokens.Contains("nosec");
    }

    private void SyncToggles()
    {
        _syncing = true;
        Hour24Toggle.IsOn = _hour24;
        SecondsToggle.IsOn = _seconds;
        _syncing = false;
    }

    private void Options_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncing)
        {
            return;
        }

        _hour24 = Hour24Toggle.IsOn;
        _seconds = SecondsToggle.IsOn;
        Note.Content = $"{(_hour24 ? "24h" : "12h")},{(_seconds ? "sec" : "nosec")}";
        _manager.SaveContent(Note);
        UpdateClock();
    }

    // ---- Exibição ----

    private void ApplyFont()
    {
        var family = NoteFonts.Get(AppSettings.FontKey).Family;
        TimeText.FontFamily = family;
        DateText.FontFamily = family;
    }

    private void OnFontChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(ApplyFont);

    private void UpdateClock()
    {
        var now = DateTime.Now;

        // Cultura invariável: no pt-BR o "tt" sai vazio, e o AM/PM é o que diferencia o formato de 12 horas.
        var format = (_hour24, _seconds) switch
        {
            (true, true) => "HH:mm:ss",
            (true, false) => "HH:mm",
            (false, true) => "h:mm:ss tt",
            _ => "h:mm tt",
        };
        var time = now.ToString(format, CultureInfo.InvariantCulture);
        var date = now.ToString("D", CultureInfo.CurrentCulture);

        if (TimeText.Text != time)
        {
            TimeText.Text = time;
        }

        if (DateText.Text != date)
        {
            DateText.Text = date;
        }
    }
}
