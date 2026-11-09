using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rabisco.Interop;
using Rabisco.Models;
using Rabisco.Services;
using Rabisco.Theming;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using VirtualKey = Windows.System.VirtualKey;
using VirtualKeyModifiers = Windows.System.VirtualKeyModifiers;
using Point = Windows.Foundation.Point;
using WinRT.Interop;

namespace Rabisco;

/// <summary>Janela de uma nota adesiva.</summary>
public sealed partial class NoteWindow : Window, INoteWindow
{
    private const int DefaultSize = 320;
    private const int MaxUndoSteps = 200;
    private static readonly TimeSpan UndoGroupDelay = TimeSpan.FromMilliseconds(700);
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(400);

    private readonly NoteManager _manager;
    private readonly nint _hwnd;
    private readonly DispatcherQueueTimer _contentTimer;
    private readonly DispatcherQueueTimer _layoutTimer;
    private bool _syncingFontPicker;
    private bool _contentDirty;
    private bool _layoutDirty;
    private bool _highlighting;
    private bool _syncingToggles;
    private readonly DispatcherQueueTimer _highlightTimer;
    private bool _gutterPending;
    private ScrollViewer? _scroller;
    private readonly Stack<(string Text, int Caret)> _undoStack = new();
    private readonly Stack<(string Text, int Caret)> _redoStack = new();
    private int _lastCaret;
    private DateTime _lastUndoPush;

    public NoteWindow(Note note, NoteManager manager)
    {
        Note = note;
        _manager = manager;
        InitializeComponent();
        WindowTheme.Attach(this, RootGrid, ApplyColors);

        // Barra de título nativa e fina, sobreposta ao papel: o sistema move a janela sem atraso.
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragRegion);

        _hwnd = WindowNative.GetWindowHandle(this);
        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsAlwaysOnTop = note.IsPinned;
        }

        RestoreBounds();

        _contentTimer = CreateDebounceTimer(FlushContent);
        _layoutTimer = CreateDebounceTimer(FlushLayout);
        // O realce reformata o texto todo: espera a digitação dar uma pausa em vez de rodar a cada tecla.
        _highlightTimer = CreateDebounceTimer(Highlight, TimeSpan.FromMilliseconds(120));

        ContentBox.Document.SetText(TextSetOptions.None, note.Content.Replace("\r\n", "\n").Replace('\n', '\r'));
        ContentBox.PreviewKeyDown += ContentBox_PreviewKeyDown;
        ApplyFont();
        AddZoomAccelerators();
        AppSettings.FontChanged += OnFontChanged;
        AppSettings.LineNumbersChanged += OnLineNumbersChanged;
        AppSettings.SpellCheckChanged += OnSpellCheckChanged;
        ContentBox.IsSpellCheckEnabled = AppSettings.SpellCheck;
        ContentBox.SizeChanged += (_, _) => ScheduleGutter();
        ApplyLineNumbers();
        UpdatePinButton();

        RootGrid.Loaded += OnLoaded;
        RootGrid.ActualThemeChanged += (_, _) => ApplyColors();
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

    public void FlushPendingChanges()
    {
        FlushContent();
        FlushLayout();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        HookScroller();
        ScheduleGutter();
        ApplyColors();
        UpdateCaptionInset();
        ContentBox.Focus(FocusState.Programmatic);
        ContentBox.Document.Selection.SetRange(TextConstants.MaxUnitCount, TextConstants.MaxUnitCount);
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        AppSettings.FontChanged -= OnFontChanged;
        AppSettings.LineNumbersChanged -= OnLineNumbersChanged;
        _highlightTimer.Stop();
        AppSettings.SpellCheckChanged -= OnSpellCheckChanged;
        FlushPendingChanges();
        _manager.OnWindowClosed(this);
    }

    // ---- Posição e tamanho ----

    private void RestoreBounds()
    {
        var scale = NativeMethods.GetDpiForWindow(_hwnd) / 96.0;
        var width = Note.Width > 0 ? Note.Width : (int)(DefaultSize * scale);
        var height = Note.Height > 0 ? Note.Height : (int)(DefaultSize * scale);

        if (Note.X is int x && Note.Y is int y)
        {
            var bounds = new RectInt32(x, y, width, height);
            // Ignora a posição salva se o monitor onde a nota estava não existe mais.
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
        Restart(_layoutTimer);
    }

    // Reserva espaço para o botão fechar desenhado pelo sistema.
    private void UpdateCaptionInset()
    {
        if (RootGrid.XamlRoot is { } root)
        {
            CaptionInsetColumn.Width = new GridLength(AppWindow.TitleBar.RightInset / root.RasterizationScale);
        }
    }

    // ---- Fonte e tamanho ----

    private void ApplyFont()
    {
        ContentBox.FontFamily = NoteFonts.Get(AppSettings.FontKey).Family;
        ContentBox.FontSize = AppSettings.GetFontSize(AppSettings.FontKey);
        SizeText.Text = ((int)ContentBox.FontSize).ToString(CultureInfo.CurrentCulture);
        ScheduleGutter();
    }

    private void ChangeFontSize(double delta)
    {
        var key = AppSettings.FontKey;
        AppSettings.SetFontSize(key, AppSettings.GetFontSize(key) + delta);
    }

    // Ctrl + / Ctrl - (teclado principal e numérico).
    private void AddZoomAccelerators()
    {
        foreach (var key in new[] { (VirtualKey)187, VirtualKey.Add, (VirtualKey)189, VirtualKey.Subtract })
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = VirtualKeyModifiers.Control };
            accelerator.Invoked += ZoomAccelerator_Invoked;
            RootGrid.KeyboardAccelerators.Add(accelerator);
        }
    }

    private void FontSmaller_Click(object sender, RoutedEventArgs e) => ChangeFontSize(-1);

    private void FontLarger_Click(object sender, RoutedEventArgs e) => ChangeFontSize(1);

    private void ZoomAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        ChangeFontSize(sender.Key == VirtualKey.Subtract || (int)sender.Key == 189 ? -1 : 1);
        args.Handled = true;
    }

    private void BuildFontPicker()
    {
        foreach (var option in NoteFonts.All)
        {
            // Cada item aparece na própria fonte, como prévia.
            FontPicker.Items.Add(new ComboBoxItem { Content = option.Name, Tag = option.Key, FontFamily = option.Family });
        }

        SelectCurrentFont();
    }

    private void SelectCurrentFont()
    {
        _syncingFontPicker = true;
        FontPicker.SelectedItem = FontPicker.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(item => (string)item.Tag == AppSettings.FontKey);
        _syncingFontPicker = false;
    }

    private void FontPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingFontPicker && FontPicker.SelectedItem is ComboBoxItem { Tag: string key })
        {
            AppSettings.FontKey = key;
        }
    }

    // Disparado por qualquer nota; todas as janelas abertas acompanham.
    private void OnFontChanged(object? sender, EventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyFont();
            SelectCurrentFont();
        });
    }

    // ---- Conteúdo e salvamento ----

    // Texto puro do editor: o RichEditBox separa parágrafos com \r e sempre termina com um \r extra.
    private string GetPlainText()
    {
        ContentBox.Document.GetText(TextGetOptions.None, out var text);
        text = text.Replace("\r\n", "\n").Replace('\r', '\n');
        return text.EndsWith('\n') ? text[..^1] : text;
    }

    private void ContentBox_TextChanged(object sender, RoutedEventArgs e)
    {
        // Mudanças de formatação (o próprio realce) também disparam este evento.
        if (_highlighting)
        {
            return;
        }

        var text = GetPlainText();
        if (text == Note.Content)
        {
            return;
        }

        // Desfazer próprio: o realce altera a formatação e quebraria o histórico nativo.
        // Digitação em sequência rápida vira um único passo.
        var now = DateTime.UtcNow;
        if (_undoStack.Count == 0 || now - _lastUndoPush > UndoGroupDelay)
        {
            _undoStack.Push((Note.Content, _lastCaret));
            if (_undoStack.Count > MaxUndoSteps)
            {
                var kept = _undoStack.Take(MaxUndoSteps).Reverse().ToArray();
                _undoStack.Clear();
                foreach (var step in kept)
                {
                    _undoStack.Push(step);
                }
            }
        }

        _lastUndoPush = now;
        _redoStack.Clear();

        Note.Content = text;
        _lastCaret = ContentBox.Document.Selection.StartPosition;
        _contentDirty = true;
        Restart(_contentTimer);
        Restart(_highlightTimer);
        ScheduleGutter();
    }

    private void ContentBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!IsKeyDown(VirtualKey.Control) || IsKeyDown(VirtualKey.Menu))
        {
            return;
        }

        var shift = IsKeyDown(VirtualKey.Shift);
        if (e.Key == VirtualKey.Z && !shift)
        {
            e.Handled = true;
            Restore(_undoStack, _redoStack);
        }
        else if (e.Key == VirtualKey.Y || (e.Key == VirtualKey.Z && shift))
        {
            e.Handled = true;
            Restore(_redoStack, _undoStack);
        }
    }

    private static bool IsKeyDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void Restore(Stack<(string Text, int Caret)> from, Stack<(string Text, int Caret)> to)
    {
        if (from.Count == 0)
        {
            return;
        }

        to.Push((Note.Content, _lastCaret));
        var (text, caret) = from.Pop();

        // Note.Content já igual ao novo texto: o TextChanged resultante é ignorado.
        Note.Content = text;
        ContentBox.Document.SetText(TextSetOptions.None, text.Replace("\r\n", "\n").Replace('\n', '\r'));
        ContentBox.Document.Selection.SetRange(caret, caret);
        _lastCaret = caret;
        _lastUndoPush = DateTime.MinValue;
        _contentDirty = true;
        Restart(_contentTimer);
        Highlight();
    }

    private void Highlight()
    {
        _highlighting = true;
        try
        {
            NoteHighlighter.Apply(ContentBox.Document, ThemePalette.Ink, RootGrid.ActualTheme == ElementTheme.Dark);
        }
        finally
        {
            _highlighting = false;
        }
    }

    // Cola sempre texto puro, sem trazer formatação de outros programas.
    private async void ContentBox_Paste(object sender, TextControlPasteEventArgs e)
    {
        var content = Clipboard.GetContent();
        if (!content.Contains(StandardDataFormats.Text))
        {
            return;
        }

        e.Handled = true;
        var text = await content.GetTextAsync();
        var selection = ContentBox.Document.Selection;
        selection.SetText(TextSetOptions.None, text.Replace("\r\n", "\n").Replace('\n', '\r'));
        selection.Collapse(false);
    }

    private void FlushContent()
    {
        _contentTimer.Stop();
        if (!_contentDirty)
        {
            return;
        }

        _contentDirty = false;
        _manager.SaveContent(Note);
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

    private DispatcherQueueTimer CreateDebounceTimer(Action action, TimeSpan? delay = null)
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = delay ?? SaveDelay;
        timer.IsRepeating = false;
        timer.Tick += (_, _) => action();
        return timer;
    }

    private static void Restart(DispatcherQueueTimer timer)
    {
        timer.Stop();
        timer.Start();
    }

    // ---- Numeração das linhas ----

    private const int MaxGutterLines = 400;

    private void OnLineNumbersChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(ApplyLineNumbers);

    private void ApplyLineNumbers()
    {
        var on = AppSettings.LineNumbers;
        Gutter.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ContentBox.Margin = new Thickness(on ? 4 : 14, 30, 14, 14);
        if (on)
        {
            HookScroller();
        }

        ScheduleGutter();
    }

    private void Gutter_SizeChanged(object sender, SizeChangedEventArgs e) =>
        Gutter.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };

    // Rolar o texto precisa mover os números junto.
    private void HookScroller()
    {
        if (_scroller is not null)
        {
            return;
        }

        ContentBox.ApplyTemplate();
        _scroller = FindScrollViewer(ContentBox);
        if (_scroller is not null)
        {
            _scroller.ViewChanged += (_, _) => ScheduleGutter();
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer viewer)
            {
                return viewer;
            }

            if (FindScrollViewer(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    // Vários eventos seguidos (texto, rolagem, tamanho) viram uma única repintura.
    private void ScheduleGutter()
    {
        if (_gutterPending || !AppSettings.LineNumbers)
        {
            return;
        }

        _gutterPending = true;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, UpdateGutter);
    }

    // Um número por parágrafo, na altura onde ele começa: acompanha as linhas quebradas pelo texto longo.
    // Só os parágrafos visíveis são medidos.
    private void UpdateGutter()
    {
        _gutterPending = false;
        Gutter.Children.Clear();
        if (!AppSettings.LineNumbers || ContentBox.ActualHeight <= 0)
        {
            return;
        }

        var document = ContentBox.Document;
        document.GetText(TextGetOptions.None, out var text);

        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r' && i + 1 < text.Length)
            {
                starts.Add(i + 1);
            }
        }

        var height = ContentBox.ActualHeight;
        var top = document.GetRangeFromPoint(new Point(ContentBox.Padding.Left + 4, 2), PointOptions.ClientCoordinates).StartPosition;
        var bottom = document.GetRangeFromPoint(new Point(ContentBox.Padding.Left + 4, Math.Max(height - 2, 3)), PointOptions.ClientCoordinates).StartPosition;
        var first = ParagraphAt(starts, top);
        var last = Math.Min(ParagraphAt(starts, bottom), first + MaxGutterLines);

        var foreground = new SolidColorBrush(ThemePalette.InkFaint);
        for (var paragraph = first; paragraph <= last; paragraph++)
        {
            document.GetRange(starts[paragraph], starts[paragraph])
                .GetRect(PointOptions.ClientCoordinates | PointOptions.Start, out var rect, out _);
            if (rect.Height <= 0 || rect.Y + rect.Height < 0 || rect.Y > height)
            {
                continue;
            }

            var label = new TextBlock
            {
                Text = (paragraph + 1).ToString(CultureInfo.CurrentCulture),
                Width = Gutter.Width - 6,
                TextAlignment = TextAlignment.Right,
                FontFamily = ContentBox.FontFamily,
                FontSize = ContentBox.FontSize * 0.85,
                LineHeight = rect.Height,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Foreground = foreground,
                IsHitTestVisible = false,
            };
            Canvas.SetTop(label, rect.Y);
            Gutter.Children.Add(label);
        }
    }

    private static int ParagraphAt(List<int> starts, int position)
    {
        var index = starts.BinarySearch(position);
        return Math.Clamp(index < 0 ? ~index - 1 : index, 0, starts.Count - 1);
    }

    private void LineNumbersToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_syncingToggles)
        {
            AppSettings.LineNumbers = LineNumbersToggle.IsOn;
        }
    }

    // ---- Cores ----

    private void ApplyColors()
    {
        var dark = RootGrid.ActualTheme == ElementTheme.Dark;
        RootGrid.Background = new SolidColorBrush(ThemePalette.Background);
        ContentBox.Foreground = new SolidColorBrush(ThemePalette.Ink);
        Highlight();
        TitleBarColors.Apply(AppWindow.TitleBar, dark);
        ScheduleGutter();
    }

    // ---- Barra superior e menu ----

    private void NewNote_Click(object sender, RoutedEventArgs e) => _manager.Create(near: Note);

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
        _syncingToggles = true;
        if (FontPicker.Items.Count == 0)
        {
            BuildFontPicker();
        }

        SpellCheckToggle.IsOn = AppSettings.SpellCheck;
        LineNumbersToggle.IsOn = AppSettings.LineNumbers;
        StartupToggle.IsOn = StartupRegistration.IsEnabled;
        _syncingToggles = false;
        DeleteButton.Visibility = Visibility.Visible;
        DeleteConfirmPanel.Visibility = Visibility.Collapsed;
    }

    private void SpellCheckToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_syncingToggles)
        {
            AppSettings.SpellCheck = SpellCheckToggle.IsOn;
        }
    }

    private void StartupToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_syncingToggles)
        {
            StartupRegistration.SetEnabled(StartupToggle.IsOn);
        }
    }

    // Disparado por qualquer nota; todas as janelas abertas acompanham.
    private void OnSpellCheckChanged(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(() => ContentBox.IsSpellCheckEnabled = AppSettings.SpellCheck);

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
