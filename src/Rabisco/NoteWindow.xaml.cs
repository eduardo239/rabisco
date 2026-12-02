using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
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
    private bool _scrollBarsHooked;
    private bool? _rectNeedsScrollOffset;
    private readonly LinkedList<(string Text, int Caret)> _undoStack = new();
    private readonly Stack<(string Text, int Caret)> _redoStack = new();
    private readonly List<int> _paragraphStarts = [0];
    private readonly List<TextBlock> _gutterPool = [];
    private bool _paragraphStartsDirty = true;
    private string? _lastHighlightedDocText;
    private bool _highlightFullPending = true;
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
        NativeMethods.HideFromSwitchers(AppWindow, _hwnd);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMinimizable = false;
            presenter.IsMaximizable = false;
            presenter.IsAlwaysOnTop = note.IsPinned;
        }

        RestoreBounds();

        _contentTimer = CreateDebounceTimer(FlushContent);
        _layoutTimer = CreateDebounceTimer(FlushLayout);
        // O realce reformata o trecho alterado: espera a digitação dar uma pausa em vez de rodar a cada tecla.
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
        ContentBox.Loaded += (_, _) =>
        {
            HookScroller();
            ScheduleGutter();
        };
        ContentBox.SelectionChanged += (_, _) => ScheduleGutter();
        ContentBox.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, _) => ScheduleGutter()), handledEventsToo: true);
        ApplyLineNumbers();
        UpdatePinButton();

        RootGrid.Loaded += OnLoaded;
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
        _gutterRetryTimer?.Stop();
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
            RootGrid.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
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
        if (text.Contains("\r\n", StringComparison.Ordinal))
        {
            text = text.Replace("\r\n", "\n");
        }

        text = text.Replace('\r', '\n');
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
            _undoStack.AddLast((Note.Content, _lastCaret));
            if (_undoStack.Count > MaxUndoSteps)
            {
                _undoStack.RemoveFirst();
            }
        }

        _lastUndoPush = now;
        _redoStack.Clear();

        Note.Content = text;
        _lastCaret = ContentBox.Document.Selection.StartPosition;
        _paragraphStartsDirty = true;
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
            Undo();
        }
        else if (e.Key == VirtualKey.Y || (e.Key == VirtualKey.Z && shift))
        {
            e.Handled = true;
            Redo();
        }
    }

    private static bool IsKeyDown(VirtualKey key) =>
        InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

    private void Undo()
    {
        if (_undoStack.Last is null)
        {
            return;
        }

        _redoStack.Push((Note.Content, _lastCaret));
        var step = _undoStack.Last.Value;
        _undoStack.RemoveLast();
        ApplyRestoredStep(step.Text, step.Caret);
    }

    private void Redo()
    {
        if (_redoStack.Count == 0)
        {
            return;
        }

        _undoStack.AddLast((Note.Content, _lastCaret));
        if (_undoStack.Count > MaxUndoSteps)
        {
            _undoStack.RemoveFirst();
        }

        var (text, caret) = _redoStack.Pop();
        ApplyRestoredStep(text, caret);
    }

    private void ApplyRestoredStep(string text, int caret)
    {
        // Note.Content já igual ao novo texto: o TextChanged resultante é ignorado.
        Note.Content = text;
        ContentBox.Document.SetText(TextSetOptions.None, text.Replace("\r\n", "\n").Replace('\n', '\r'));
        ContentBox.Document.Selection.SetRange(caret, caret);
        _lastCaret = caret;
        _lastUndoPush = DateTime.MinValue;
        _paragraphStartsDirty = true;
        _contentDirty = true;
        _highlightFullPending = true;
        Restart(_contentTimer);
        Highlight();
        ScheduleGutter();
    }

    private void Highlight()
    {
        _highlighting = true;
        try
        {
            var document = ContentBox.Document;
            document.GetText(TextGetOptions.None, out var text);

            if (_highlightFullPending || _lastHighlightedDocText is null)
            {
                NoteHighlighter.ApplyRange(document, text, ThemePalette.Ink, 0, text.Length);
                _highlightFullPending = false;
            }
            else if (text != _lastHighlightedDocText)
            {
                var (start, end) = DirtyLineBounds(_lastHighlightedDocText, text);
                NoteHighlighter.ApplyRange(document, text, ThemePalette.Ink, start, end);
            }

            _lastHighlightedDocText = text;
        }
        finally
        {
            _highlighting = false;
        }
    }

    private static (int Start, int End) DirtyLineBounds(string previous, string current)
    {
        var minLen = Math.Min(previous.Length, current.Length);
        var prefix = 0;
        while (prefix < minLen && previous[prefix] == current[prefix])
        {
            prefix++;
        }

        var maxSuffix = minLen - prefix;
        var suffix = 0;
        while (suffix < maxSuffix && previous[previous.Length - 1 - suffix] == current[current.Length - 1 - suffix])
        {
            suffix++;
        }

        var dirtyStart = prefix;
        while (dirtyStart > 0 && current[dirtyStart - 1] != '\r')
        {
            dirtyStart--;
        }

        var dirtyEnd = current.Length - suffix;
        while (dirtyEnd < current.Length && current[dirtyEnd] != '\r')
        {
            dirtyEnd++;
        }

        return (dirtyStart, dirtyEnd);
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
        if (_scroller is null)
        {
            ContentBox.ApplyTemplate();
            _scroller = FindDescendant<ScrollViewer>(ContentBox);
            if (_scroller is not null)
            {
                _scroller.ViewChanging += (_, _) => ScheduleGutter();
                _scroller.ViewChanged += (_, _) => ScheduleGutter();
                _scroller.Loaded += (_, _) => HookScrollBars();
            }
        }

        HookScrollBars();
    }

    private void HookScrollBars()
    {
        if (_scroller is null || _scrollBarsHooked)
        {
            return;
        }

        _scroller.ApplyTemplate();
        var count = 0;
        HookScrollBarsRecursive(_scroller, ref count);
        if (count > 0)
        {
            _scrollBarsHooked = true;
        }
    }

    private void HookScrollBarsRecursive(DependencyObject parent, ref int hookedCount)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollBar bar)
            {
                bar.ValueChanged += (_, _) => ScheduleGutter();
                hookedCount++;
            }
            else
            {
                HookScrollBarsRecursive(child, ref hookedCount);
            }
        }
    }

    private static T? FindDescendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }

            if (FindDescendant<T>(child) is { } found)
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
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, UpdateGutter);
    }

    // Um número por parágrafo, na altura onde ele começa: acompanha as linhas quebradas pelo texto longo.
    // Só os parágrafos visíveis são medidos; reutiliza TextBlocks do pool durante a rolagem.
    private void UpdateGutter()
    {
        _gutterPending = false;
        if (!AppSettings.LineNumbers || ContentBox.ActualHeight <= 0)
        {
            HideUnusedGutterLabels(0);
            return;
        }

        try
        {
            RenderGutter();
            _gutterRetries = 0;
        }
        catch (ArgumentException)
        {
            // O RichEditBox recusa medir (E_INVALIDARG) enquanto o layout do texto não está pronto, por exemplo logo
            // ao abrir a nota. Sem este catch a exceção escapava do callback do dispatcher e derrubava o app.
            HideUnusedGutterLabels(0);
            if (_gutterRetries++ < MaxGutterRetries)
            {
                RetryGutterLater();
            }
        }
    }

    private const int MaxGutterRetries = 5;
    private static readonly TimeSpan GutterRetryDelay = TimeSpan.FromMilliseconds(200);
    private int _gutterRetries;
    private DispatcherQueueTimer? _gutterRetryTimer;

    private static int? PositionAt(RichEditTextDocument document, double x, double y)
    {
        try
        {
            return document.GetRangeFromPoint(new Point(x, y), PointOptions.ClientCoordinates | PointOptions.AllowOffClient).StartPosition;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    // Tenta de novo depois de um respiro, para dar tempo ao layout do texto.
    private void RetryGutterLater()
    {
        if (_gutterRetryTimer is null)
        {
            _gutterRetryTimer = DispatcherQueue.CreateTimer();
            _gutterRetryTimer.IsRepeating = false;
            _gutterRetryTimer.Interval = GutterRetryDelay;
            _gutterRetryTimer.Tick += (_, _) => ScheduleGutter();
        }

        _gutterRetryTimer.Stop();
        _gutterRetryTimer.Start();
    }

    private void RenderGutter()
    {
        var document = ContentBox.Document;
        if (_paragraphStartsDirty)
        {
            document.GetText(TextGetOptions.None, out var text);
            _paragraphStarts.Clear();
            _paragraphStarts.Add(0);
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\r' && i + 1 < text.Length)
                {
                    _paragraphStarts.Add(i + 1);
                }
            }

            _paragraphStartsDirty = false;
        }

        if (_scroller is null)
        {
            HookScroller();
        }

        var scrollOffset = 0.0;
        if (_scroller is { VerticalOffset: var vOffset } && vOffset > 0)
        {
            if (_rectNeedsScrollOffset is null && vOffset > ContentBox.Padding.Top + 4)
            {
                document.GetRange(0, 0)
                    .GetRect(PointOptions.ClientCoordinates | PointOptions.Start | PointOptions.AllowOffClient, out var originRect, out _);
                if (originRect.Height > 0)
                {
                    _rectNeedsScrollOffset = originRect.Y >= ContentBox.Padding.Top - 1;
                }
            }

            if (_rectNeedsScrollOffset == true)
            {
                scrollOffset = vOffset;
            }
        }

        var height = ContentBox.ActualHeight;
        var xQuery = ContentBox.Padding.Left + 4;
        var topY = ContentBox.Padding.Top + 2 + scrollOffset;
        var bottomY = Math.Max(height - ContentBox.Padding.Bottom - 2, ContentBox.Padding.Top + 3) + scrollOffset;
        // Antes do primeiro layout o RichEditBox recusa consultar por ponto: mede a partir do início do texto
        // (os parágrafos fora da área visível são descartados pelo GetRect logo abaixo).
        var top = PositionAt(document, xQuery, topY) ?? 0;
        var bottom = PositionAt(document, xQuery, bottomY) ?? int.MaxValue;
        var first = ParagraphAt(_paragraphStarts, top);
        var last = Math.Min(ParagraphAt(_paragraphStarts, bottom), first + MaxGutterLines);

        var foreground = ThemePalette.InkFaintBrush;
        var fontFamily = ContentBox.FontFamily;
        var fontSize = ContentBox.FontSize * 0.85;
        var labelWidth = Gutter.Width - 6;
        var used = 0;

        for (var paragraph = first; paragraph <= last; paragraph++)
        {
            document.GetRange(_paragraphStarts[paragraph], _paragraphStarts[paragraph])
                .GetRect(PointOptions.ClientCoordinates | PointOptions.Start | PointOptions.AllowOffClient, out var rect, out _);
            var y = rect.Y - scrollOffset;
            if (rect.Height <= 0 || y + rect.Height < 0 || y > height)
            {
                continue;
            }

            var label = GetOrCreateGutterLabel(used++);
            label.Text = (paragraph + 1).ToString(CultureInfo.CurrentCulture);
            label.Width = labelWidth;
            label.FontFamily = fontFamily;
            label.FontSize = fontSize;
            label.LineHeight = rect.Height;
            label.Foreground = foreground;
            label.Visibility = Visibility.Visible;
            Canvas.SetTop(label, y);
        }

        HideUnusedGutterLabels(used);
    }

    private TextBlock GetOrCreateGutterLabel(int index)
    {
        if (index < _gutterPool.Count)
        {
            return _gutterPool[index];
        }

        var label = new TextBlock
        {
            TextAlignment = TextAlignment.Right,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            IsHitTestVisible = false,
        };
        _gutterPool.Add(label);
        Gutter.Children.Add(label);
        return label;
    }

    private void HideUnusedGutterLabels(int fromIndex)
    {
        for (var i = fromIndex; i < _gutterPool.Count; i++)
        {
            _gutterPool[i].Visibility = Visibility.Collapsed;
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
        RootGrid.Background = ThemePalette.BackgroundBrush;
        ContentBox.Foreground = ThemePalette.InkBrush;
        _highlightFullPending = true;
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
