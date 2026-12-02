using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Rabisco.Models;
using Rabisco.Services;
using Rabisco.Theming;
using VirtualKey = Windows.System.VirtualKey;

namespace Rabisco;

/// <summary>Cartão de contador: número grande com botões − e +, também pelas setas e pelas teclas + e −.</summary>
public sealed partial class CounterWindow : Window, INoteWindow
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(300);

    private readonly NoteManager _manager;
    private readonly CardFrame _frame;
    private readonly DispatcherQueueTimer _saveTimer;
    private long _count;
    private bool _dirty;

    public CounterWindow(Note note, NoteManager manager)
    {
        Note = note;
        _manager = manager;
        InitializeComponent();

        _frame = new CardFrame(
            this, note, manager,
            new CardParts(RootGrid, DragRegion, CaptionInsetColumn, PinButton, PinIcon, MoreFlyout, ShowListButton, DeleteButton, DeleteConfirmPanel, CancelDeleteButton, ConfirmDeleteButton),
            defaultWidth: 240,
            defaultHeight: 260);

        _ = long.TryParse(note.Content, NumberStyles.Integer, CultureInfo.InvariantCulture, out _count);

        _saveTimer = DispatcherQueue.CreateTimer();
        _saveTimer.Interval = SaveDelay;
        _saveTimer.IsRepeating = false;
        _saveTimer.Tick += (_, _) => FlushContent();

        AddKeyboardShortcuts();
        ApplyFont();
        AppSettings.FontChanged += OnFontChanged;
        ShowCount();
        Closed += OnClosed;
    }

    public Note Note { get; }

    public void BringToFront() => _frame.BringToFront();

    public void FlushPendingChanges()
    {
        FlushContent();
        _frame.FlushLayout();
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        AppSettings.FontChanged -= OnFontChanged;
        FlushContent();
        _frame.Close();
        _manager.OnWindowClosed(this);
    }

    private void ApplyFont() => CountText.FontFamily = NoteFonts.Get(AppSettings.FontKey).Family;

    private void OnFontChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(ApplyFont);

    private void ShowCount() => CountText.Text = _count.ToString("N0", CultureInfo.CurrentCulture);

    private void Change(long delta)
    {
        _count = _count == long.MaxValue && delta > 0 || _count == long.MinValue && delta < 0 ? _count : _count + delta;
        ShowCount();
        Note.Content = _count.ToString(CultureInfo.InvariantCulture);
        _dirty = true;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private void FlushContent()
    {
        _saveTimer.Stop();
        if (!_dirty)
        {
            return;
        }

        _dirty = false;
        _manager.SaveContent(Note);
    }

    private void Increment_Click(object sender, RoutedEventArgs e) => Change(1);

    private void Decrement_Click(object sender, RoutedEventArgs e) => Change(-1);

    private void ResetCount_Click(object sender, RoutedEventArgs e)
    {
        MoreFlyout.Hide();
        _count = 0;
        Change(0);
    }

    // ↑ → + aumentam; ↓ ← − diminuem.
    private void AddKeyboardShortcuts()
    {
        foreach (var key in new[] { VirtualKey.Up, VirtualKey.Right, VirtualKey.Add, (VirtualKey)187 })
        {
            AddShortcut(key, 1);
        }

        foreach (var key in new[] { VirtualKey.Down, VirtualKey.Left, VirtualKey.Subtract, (VirtualKey)189 })
        {
            AddShortcut(key, -1);
        }
    }

    private void AddShortcut(VirtualKey key, long delta)
    {
        var accelerator = new KeyboardAccelerator { Key = key };
        accelerator.Invoked += (_, args) =>
        {
            Change(delta);
            args.Handled = true;
        };
        RootGrid.KeyboardAccelerators.Add(accelerator);
        RootGrid.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
    }
}
