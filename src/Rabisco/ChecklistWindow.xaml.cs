using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Rabisco.Interop;
using Rabisco.Models;
using Rabisco.Services;
using Rabisco.Theming;
using Windows.Graphics;
using TextDecorations = Windows.UI.Text.TextDecorations;
using VirtualKey = Windows.System.VirtualKey;
using WinRT.Interop;

namespace Rabisco;

/// <summary>Cartão de lista de tarefas: itens com caixa de seleção e barra de progresso.</summary>
public sealed partial class ChecklistWindow : Window, INoteWindow
{
    private const int DefaultWidth = 300;
    private const int DefaultHeight = 400;
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(400);

    private readonly NoteManager _manager;
    private readonly nint _hwnd;
    private readonly DispatcherQueueTimer _layoutTimer;
    private readonly Dictionary<NoteColor, FontIcon> _swatchChecks = new();
    private readonly List<ChecklistItem> _items;
    private Brush _ink = new SolidColorBrush(Colors.Black);
    private bool _layoutDirty;

    public ChecklistWindow(Note note, NoteManager manager)
    {
        Note = note;
        _manager = manager;
        InitializeComponent();
        WindowTheme.Attach(this, RootGrid);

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

        _items = ChecklistItems.Parse(note.Content);
        _layoutTimer = DispatcherQueue.CreateTimer();
        _layoutTimer.Interval = SaveDelay;
        _layoutTimer.IsRepeating = false;
        _layoutTimer.Tick += (_, _) => FlushLayout();

        BuildColorPicker();
        ApplyFont();
        UpdatePinButton();
        AddBox.IsSpellCheckEnabled = AppSettings.SpellCheck;
        AppSettings.FontChanged += OnFontChanged;
        AppSettings.SpellCheckChanged += OnSpellCheckChanged;

        RootGrid.Loaded += (_, _) =>
        {
            ApplyColors();
            UpdateCaptionInset();
            AddBox.Focus(FocusState.Programmatic);
        };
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

    public void FlushPendingChanges() => FlushLayout();

    private void OnClosed(object sender, WindowEventArgs args)
    {
        AppSettings.FontChanged -= OnFontChanged;
        AppSettings.SpellCheckChanged -= OnSpellCheckChanged;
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

    // ---- Fonte, corretor e cores ----

    private void ApplyFont() => FontScope.FontFamily = NoteFonts.Get(AppSettings.FontKey).Family;

    private void OnFontChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(ApplyFont);

    private void OnSpellCheckChanged(object? sender, EventArgs e) =>
        DispatcherQueue.TryEnqueue(() => AddBox.IsSpellCheckEnabled = AppSettings.SpellCheck);

    private void ApplyColors()
    {
        var dark = RootGrid.ActualTheme == ElementTheme.Dark;
        _ink = new SolidColorBrush(NotePalette.Ink(dark));
        RootGrid.Background = new SolidColorBrush(NotePalette.Body(Note.Color, dark));
        Progress.Foreground = NotePalette.AccentBrush(Note.Color);
        ProgressText.Foreground = _ink;
        TitleBarColors.Apply(AppWindow.TitleBar, dark);
        UpdateSwatchChecks();
        Render();
    }

    private void BuildColorPicker()
    {
        var checkBrush = new SolidColorBrush(ColorHelper.FromArgb(0xFF, 0x1F, 0x1F, 0x1F));

        foreach (var color in Enum.GetValues<NoteColor>())
        {
            var check = new FontIcon { Glyph = "", FontSize = 12, Foreground = checkBrush };
            var button = new Button
            {
                Padding = new Thickness(2),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                Content = new Border
                {
                    Width = 28,
                    Height = 28,
                    CornerRadius = new CornerRadius(14),
                    Background = NotePalette.AccentBrush(color),
                    Child = check,
                },
            };

            var name = NotePalette.DisplayName(color);
            ToolTipService.SetToolTip(button, name);
            AutomationProperties.SetName(button, name);
            button.Click += (_, _) => SetColor(color);

            _swatchChecks[color] = check;
            ColorSwatches.Children.Add(button);
        }
    }

    private void UpdateSwatchChecks()
    {
        foreach (var (color, check) in _swatchChecks)
        {
            check.Visibility = color == Note.Color ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void SetColor(NoteColor color)
    {
        Note.Color = color;
        ApplyColors();
        _manager.SaveContent(Note);
    }

    // ---- Itens ----

    private void Render()
    {
        var done = _items.Count(i => i.Done);
        Progress.Maximum = Math.Max(_items.Count, 1);
        Progress.Value = done;
        ProgressText.Text = _items.Count == 0
            ? "Sem itens"
            : string.Create(CultureInfo.CurrentCulture, $"{done} de {_items.Count}");

        ItemsPanel.Children.Clear();
        for (var i = 0; i < _items.Count; i++)
        {
            ItemsPanel.Children.Add(CreateRow(i));
        }
    }

    private UIElement CreateRow(int index)
    {
        var item = _items[index];

        var label = new TextBlock
        {
            Text = item.Text,
            FontSize = 14,
            Foreground = _ink,
            TextWrapping = TextWrapping.Wrap,
            Opacity = item.Done ? 0.55 : 1,
            TextDecorations = item.Done ? TextDecorations.Strikethrough : TextDecorations.None,
        };

        var box = new CheckBox
        {
            MinWidth = 0,
            IsChecked = item.Done,
            Content = label,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(box, item.Text);
        box.Click += (_, _) => Toggle(index, box.IsChecked == true);

        var remove = new Button
        {
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = new FontIcon { Glyph = "", FontSize = 10 },
        };
        ToolTipService.SetToolTip(remove, "Remover");
        AutomationProperties.SetName(remove, "Remover item");
        remove.Click += (_, _) => Remove(index);
        Grid.SetColumn(remove, 1);

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(box);
        row.Children.Add(remove);
        return row;
    }

    private void Toggle(int index, bool done)
    {
        _items[index] = _items[index] with { Done = done };
        Persist();
        Render();
    }

    private void Remove(int index)
    {
        _items.RemoveAt(index);
        Persist();
        Render();
    }

    private void AddItem()
    {
        var text = AddBox.Text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (text.Length == 0)
        {
            return;
        }

        _items.Add(new ChecklistItem(false, text));
        AddBox.Text = string.Empty;
        Persist();
        Render();
    }

    private void Persist()
    {
        Note.Content = ChecklistItems.Serialize(_items);
        _manager.SaveContent(Note);
    }

    private void Add_Click(object sender, RoutedEventArgs e) => AddItem();

    private void AddBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            AddItem();
            e.Handled = true;
        }
    }

    private void ClearDone_Click(object sender, RoutedEventArgs e)
    {
        if (_items.RemoveAll(i => i.Done) > 0)
        {
            Persist();
            Render();
        }

        MoreFlyout.Hide();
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
        PinIcon.Glyph = Note.IsPinned ? "" : "";
        var label = Note.IsPinned ? "Desafixar do topo" : "Fixar sempre no topo";
        ToolTipService.SetToolTip(PinButton, label);
        AutomationProperties.SetName(PinButton, label);
    }

    private void MoreFlyout_Opening(object sender, object e)
    {
        DeleteButton.Visibility = Visibility.Visible;
        DeleteConfirmPanel.Visibility = Visibility.Collapsed;
        ClearDoneButton.IsEnabled = _items.Any(i => i.Done);
        UpdateSwatchChecks();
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
