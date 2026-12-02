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
    private readonly List<ChecklistItem> _items;
    private readonly List<TextBlock> _rowLabels = new();
    private Brush _ink = ThemePalette.InkBrush;
    private bool _layoutDirty;

    public ChecklistWindow(Note note, NoteManager manager)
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

        _items = ChecklistItems.Parse(note.Content);
        _layoutTimer = DispatcherQueue.CreateTimer();
        _layoutTimer.Interval = SaveDelay;
        _layoutTimer.IsRepeating = false;
        _layoutTimer.Tick += (_, _) => FlushLayout();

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
        _ink = ThemePalette.InkBrush;
        RootGrid.Background = ThemePalette.BackgroundBrush;
        Progress.Foreground = _ink;
        ProgressText.Foreground = _ink;
        TitleBarColors.Apply(AppWindow.TitleBar, dark);
        Render();
    }

    // ---- Itens ----

    private void UpdateProgress()
    {
        var done = _items.Count(i => i.Done);
        Progress.Maximum = Math.Max(_items.Count, 1);
        Progress.Value = done;
        ProgressText.Text = _items.Count == 0
            ? "Sem itens"
            : string.Create(CultureInfo.CurrentCulture, $"{done} de {_items.Count}");
    }

    private void Render()
    {
        UpdateProgress();
        ItemsPanel.Children.Clear();
        _rowLabels.Clear();
        for (var i = 0; i < _items.Count; i++)
        {
            ItemsPanel.Children.Add(CreateRow(_items[i]));
        }
    }

    private UIElement CreateRow(ChecklistItem item)
    {
        var label = new TextBlock
        {
            Text = item.Text,
            FontSize = 14,
            Foreground = _ink,
            TextWrapping = TextWrapping.Wrap,
            Opacity = item.Done ? 0.55 : 1,
            TextDecorations = item.Done ? TextDecorations.Strikethrough : TextDecorations.None,
        };
        _rowLabels.Add(label);

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var box = new CheckBox
        {
            MinWidth = 0,
            IsChecked = item.Done,
            Content = label,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(box, item.Text);
        box.Click += (_, _) => Toggle(ItemsPanel.Children.IndexOf(row), box.IsChecked == true);

        var remove = new Button
        {
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = ThemePalette.TransparentBrush,
            BorderThickness = new Thickness(0),
            Content = new FontIcon { Glyph = "", FontSize = 10 },
        };
        AutomationProperties.SetName(remove, "Remover item");
        remove.Click += (_, _) => Remove(ItemsPanel.Children.IndexOf(row));
        Grid.SetColumn(remove, 1);

        row.Children.Add(box);
        row.Children.Add(remove);
        return row;
    }

    private void Toggle(int index, bool done)
    {
        if ((uint)index >= (uint)_items.Count)
        {
            return;
        }

        _items[index] = _items[index] with { Done = done };
        var label = _rowLabels[index];
        label.Opacity = done ? 0.55 : 1;
        label.TextDecorations = done ? TextDecorations.Strikethrough : TextDecorations.None;
        Persist();
        UpdateProgress();
    }

    private void Remove(int index)
    {
        if ((uint)index >= (uint)_items.Count)
        {
            return;
        }

        _items.RemoveAt(index);
        _rowLabels.RemoveAt(index);
        ItemsPanel.Children.RemoveAt(index);
        Persist();
        UpdateProgress();
    }

    private void AddItem()
    {
        var text = AddBox.Text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (text.Length == 0)
        {
            return;
        }

        var item = new ChecklistItem(false, text);
        _items.Add(item);
        AddBox.Text = string.Empty;
        ItemsPanel.Children.Add(CreateRow(item));
        Persist();
        UpdateProgress();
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
        PinIcon.Glyph = Note.IsPinned ? "" : "";
        var label = Note.IsPinned ? "Desafixar do topo" : "Fixar sempre no topo";
        AutomationProperties.SetName(PinButton, label);
    }

    private void MoreFlyout_Opening(object sender, object e)
    {
        DeleteButton.Visibility = Visibility.Visible;
        DeleteConfirmPanel.Visibility = Visibility.Collapsed;
        ClearDoneButton.IsEnabled = _items.Any(i => i.Done);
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
