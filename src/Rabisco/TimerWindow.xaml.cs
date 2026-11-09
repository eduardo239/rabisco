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
    private bool _syncingInputs;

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

        SetInputs(State.DurationSeconds);
        ApplyFont();
        AppSettings.FontChanged += OnFontChanged;

        _tick = DispatcherQueue.CreateTimer();
        _tick.Interval = TimeSpan.FromMilliseconds(200);
        _tick.IsRepeating = true;
        _tick.Tick += (_, _) => Refresh();
        _tick.Start();
        Refresh();

        Closed += OnClosed;
    }

    public Note Note { get; }

    private TimerState State => TimerState.Parse(Note.Content);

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
        var state = State;
        var remaining = state.RemainingAt(DateTimeOffset.UtcNow);
        var paused = !state.IsRunning && !state.Finished && state.RemainingSeconds < state.DurationSeconds;

        DisplayText.Text = TimerState.Format(remaining);
        StatusText.Text = state.IsRunning ? "Em andamento" : state.Finished ? "Tempo esgotado" : paused ? "Pausado" : string.Empty;
        StartPauseButton.Content = state.IsRunning ? "Pausar" : paused ? "Continuar" : "Iniciar";

        // A duração só muda com o timer parado e inteiro.
        var editable = !state.IsRunning && !paused;
        HoursBox.IsEnabled = editable;
        MinutesBox.IsEnabled = editable;
        SecondsBox.IsEnabled = editable;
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
            SetInputs(State.DurationSeconds);
            return;
        }

        Save(State.WithDuration(seconds));
    }

    private void StartPause_Click(object sender, RoutedEventArgs e)
    {
        var state = State;
        var now = DateTimeOffset.UtcNow;
        Save(state.IsRunning ? state.Pause(now) : state.Start(now));
    }

    private void ResetTimer_Click(object sender, RoutedEventArgs e) => Save(State.Reset());
}
