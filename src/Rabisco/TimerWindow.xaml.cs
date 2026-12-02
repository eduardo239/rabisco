using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Rabisco.Models;
using Rabisco.Services;
using Rabisco.Theming;

namespace Rabisco;

/// <summary>
/// Cartão de timer. O estado fica no conteúdo da nota e quem avisa quando o tempo acaba é o
/// <see cref="NoteManager.CheckTimers"/>, então a notificação sai mesmo com o cartão fechado.
/// </summary>
public sealed partial class TimerWindow : Window, INoteWindow
{
    private readonly NoteManager _manager;
    private readonly CardFrame _frame;
    private readonly DispatcherQueueTimer _tick;
    private TimerState _state;
    private bool _syncingInputs;
    private string? _lastDisplay;
    private string? _lastStatus;
    private string? _lastButton;
    private bool? _lastEditable;

    public TimerWindow(Note note, NoteManager manager)
    {
        Note = note;
        _manager = manager;
        InitializeComponent();

        _frame = new CardFrame(
            this, note, manager,
            new CardParts(RootGrid, DragRegion, CaptionInsetColumn, PinButton, PinIcon, MoreFlyout, ShowListButton, DeleteButton, DeleteConfirmPanel, CancelDeleteButton, ConfirmDeleteButton),
            defaultWidth: 300,
            defaultHeight: 340);

        _state = TimerState.Parse(note.Content);
        SetInputs(_state.DurationSeconds);
        ApplyFont();
        AppSettings.FontChanged += OnFontChanged;

        _tick = DispatcherQueue.CreateTimer();
        _tick.Interval = TimeSpan.FromMilliseconds(200);
        _tick.IsRepeating = true;
        _tick.Tick += (_, _) => Refresh();
        Refresh();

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

    private void ApplyFont()
    {
        var family = NoteFonts.Get(AppSettings.FontKey).Family;
        DisplayText.FontFamily = family;
        StatusText.FontFamily = family;
    }

    private void OnFontChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(ApplyFont);

    // ---- Exibição ----

    private void Refresh()
    {
        var remaining = _state.RemainingAt(DateTimeOffset.UtcNow);
        if (_state.IsRunning && remaining <= 0)
        {
            _state = TimerState.Parse(Note.Content);
            remaining = _state.RemainingAt(DateTimeOffset.UtcNow);
        }

        if (_state.IsRunning)
        {
            if (!_tick.IsRunning)
            {
                _tick.Start();
            }
        }
        else if (_tick.IsRunning)
        {
            _tick.Stop();
        }

        var paused = !_state.IsRunning && !_state.Finished && _state.RemainingSeconds < _state.DurationSeconds;

        var display = TimerState.Format(remaining);
        if (_lastDisplay != display)
        {
            _lastDisplay = display;
            DisplayText.Text = display;
        }

        var status = _state.IsRunning ? "Em andamento" : _state.Finished ? "Tempo esgotado" : paused ? "Pausado" : string.Empty;
        if (_lastStatus != status)
        {
            _lastStatus = status;
            StatusText.Text = status;
        }

        var button = _state.IsRunning ? "Pausar" : paused ? "Continuar" : "Iniciar";
        if (_lastButton != button)
        {
            _lastButton = button;
            StartPauseButton.Content = button;
        }

        // A duração só muda com o timer parado e inteiro.
        var editable = !_state.IsRunning && !paused;
        if (_lastEditable != editable)
        {
            _lastEditable = editable;
            HoursBox.IsEnabled = editable;
            MinutesBox.IsEnabled = editable;
            SecondsBox.IsEnabled = editable;
        }
    }

    private void SetInputs(int totalSeconds)
    {
        _syncingInputs = true;
        HoursBox.Value = totalSeconds / 3600;
        MinutesBox.Value = totalSeconds % 3600 / 60;
        SecondsBox.Value = totalSeconds % 60;
        _syncingInputs = false;
    }

    private void Save(TimerState state)
    {
        _state = state;
        Note.Content = state.Serialize();
        _manager.SaveContent(Note);
        Refresh();
    }

    // ---- Ações ----

    private void Duration_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncingInputs)
        {
            return;
        }

        static int Part(NumberBox box) => double.IsNaN(box.Value) ? 0 : (int)box.Value;
        var seconds = Part(HoursBox) * 3600 + Part(MinutesBox) * 60 + Part(SecondsBox);
        if (seconds < 1)
        {
            // Duração zero não faz sentido: volta para o que estava.
            SetInputs(_state.DurationSeconds);
            return;
        }

        Save(_state.WithDuration(seconds));
    }

    private void StartPause_Click(object sender, RoutedEventArgs e)
    {
        var now = DateTimeOffset.UtcNow;
        Save(_state.IsRunning ? _state.Pause(now) : _state.Start(now));
    }

    private void ResetTimer_Click(object sender, RoutedEventArgs e) => Save(_state.Reset());
}
