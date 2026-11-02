using System.Security.Cryptography;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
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
using VirtualKey = Windows.System.VirtualKey;
using WinRT.Interop;

namespace Rabisco;

/// <summary>
/// Cartão de cofre de senhas. Sem login: a proteção vem da criptografia ligada à conta do Windows
/// (ver <see cref="SecretProtector"/>). A senha só é descriptografada no instante da cópia.
/// </summary>
public sealed partial class VaultWindow : Window, INoteWindow
{
    private const int DefaultWidth = 320;
    private const int DefaultHeight = 420;
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan FeedbackDelay = TimeSpan.FromSeconds(4);

    private readonly NoteManager _manager;
    private readonly nint _hwnd;
    private readonly DispatcherQueueTimer _layoutTimer;
    private readonly DispatcherQueueTimer _feedbackTimer;
    private readonly Dictionary<NoteColor, FontIcon> _swatchChecks = new();
    private readonly List<VaultEntry> _entries;
    private Brush _ink = new SolidColorBrush(Colors.Black);
    private string? _copiedId;
    private bool _layoutDirty;

    public VaultWindow(Note note, NoteManager manager)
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

        _entries = VaultEntries.Parse(note.Content);
        _layoutTimer = DispatcherQueue.CreateTimer();
        _layoutTimer.Interval = SaveDelay;
        _layoutTimer.IsRepeating = false;
        _layoutTimer.Tick += (_, _) => FlushLayout();

        // Some o aviso de "senha copiada" e volta o ícone de copiar.
        _feedbackTimer = DispatcherQueue.CreateTimer();
        _feedbackTimer.Interval = FeedbackDelay;
        _feedbackTimer.IsRepeating = false;
        _feedbackTimer.Tick += (_, _) =>
        {
            _copiedId = null;
            StatusText.Text = string.Empty;
            Render();
        };

        BuildColorPicker();
        ApplyFont();
        UpdatePinButton();
        AppSettings.FontChanged += OnFontChanged;

        RootGrid.Loaded += (_, _) =>
        {
            ApplyColors();
            UpdateCaptionInset();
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
        PassBox.Password = string.Empty;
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
        _ink = new SolidColorBrush(NotePalette.Ink(dark));
        RootGrid.Background = new SolidColorBrush(NotePalette.Body(Note.Color, dark));
        StatusText.Foreground = _ink;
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

    // ---- Credenciais ----

    private void Render()
    {
        EntriesPanel.Children.Clear();

        if (_entries.Count == 0)
        {
            EntriesPanel.Children.Add(new TextBlock
            {
                Text = "Nenhuma senha guardada.",
                FontSize = 12,
                Opacity = 0.65,
                Foreground = _ink,
                Margin = new Thickness(0, 4, 0, 0),
            });
            return;
        }

        foreach (var entry in _entries)
        {
            EntriesPanel.Children.Add(CreateRow(entry));
        }
    }

    private UIElement CreateRow(VaultEntry entry)
    {
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock
        {
            Text = entry.Site,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Foreground = _ink,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        if (entry.User.Length > 0)
        {
            texts.Children.Add(new TextBlock
            {
                Text = entry.User,
                FontSize = 12,
                Opacity = 0.7,
                Foreground = _ink,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        var copy = new Button
        {
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = new FontIcon { Glyph = _copiedId == entry.Id ? "" : "", FontSize = 14 },
        };
        ToolTipService.SetToolTip(copy, "Copiar senha");
        AutomationProperties.SetName(copy, $"Copiar senha de {entry.Site}");
        copy.Click += (_, _) => CopyPassword(entry);
        Grid.SetColumn(copy, 1);

        var remove = new Button
        {
            Width = 28,
            Height = 32,
            Padding = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Content = new FontIcon { Glyph = "", FontSize = 12 },
            Flyout = CreateRemoveConfirmation(entry),
        };
        ToolTipService.SetToolTip(remove, "Excluir");
        AutomationProperties.SetName(remove, $"Excluir {entry.Site}");
        Grid.SetColumn(remove, 2);

        var row = new Grid { ColumnSpacing = 2, Padding = new Thickness(0, 2, 0, 2) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(texts);
        row.Children.Add(copy);
        row.Children.Add(remove);
        return row;
    }

    private Flyout CreateRemoveConfirmation(VaultEntry entry)
    {
        var flyout = new Flyout();
        var confirm = new Button { Content = "Excluir", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        confirm.Click += (_, _) =>
        {
            flyout.Hide();
            RemoveEntry(entry);
        };

        var panel = new StackPanel { Spacing = 8, Width = 200 };
        panel.Children.Add(new TextBlock { Text = $"Excluir a senha de {entry.Site}?", TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(confirm);
        flyout.Content = panel;
        return flyout;
    }

    private void CopyPassword(VaultEntry entry)
    {
        try
        {
            var blob = _manager.LoadSecret(entry.Id);
            if (blob is null)
            {
                ShowStatus("Senha não encontrada.");
                return;
            }

            SecureClipboard.Copy(SecretProtector.Decrypt(blob, entry.Id));
            _copiedId = entry.Id;
            ShowStatus($"Senha copiada. Some da área de transferência em {SecureClipboard.ClearAfter.TotalSeconds:0} s.");
        }
        catch (CryptographicException)
        {
            // Banco copiado de outro PC/usuário, chave apagada ou dados adulterados.
            ShowStatus("Não foi possível abrir esta senha: ela foi criada em outro computador ou usuário.");
        }
    }

    private void ShowStatus(string message)
    {
        StatusText.Text = message;
        Render();
        _feedbackTimer.Stop();
        _feedbackTimer.Start();
    }

    private void SaveEntry()
    {
        var site = VaultEntries.Clean(SiteBox.Text);
        var user = VaultEntries.Clean(UserBox.Text);
        var password = PassBox.Password;

        if (site.Length == 0 || password.Length == 0)
        {
            ShowStatus("Informe o app/site e a senha.");
            return;
        }

        var id = Guid.NewGuid().ToString("N");
        try
        {
            _manager.SaveSecret(id, SecretProtector.Encrypt(password, id));
        }
        catch (CryptographicException)
        {
            ShowStatus("Não foi possível proteger a senha neste computador.");
            return;
        }

        _entries.Add(new VaultEntry(id, site, user));
        Persist();

        SiteBox.Text = string.Empty;
        UserBox.Text = string.Empty;
        PassBox.Password = string.Empty;
        SetFormVisible(false);
        Render();
    }

    private void RemoveEntry(VaultEntry entry)
    {
        _manager.DeleteSecret(entry.Id);
        _entries.Remove(entry);
        Persist();
        Render();
    }

    private void Persist()
    {
        Note.Content = VaultEntries.Serialize(_entries);
        _manager.SaveContent(Note);
    }

    private void SetFormVisible(bool visible)
    {
        AddForm.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        AddToggle.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
        if (visible)
        {
            SiteBox.Focus(FocusState.Programmatic);
        }
    }

    private void AddToggle_Click(object sender, RoutedEventArgs e) => SetFormVisible(true);

    private void CancelAdd_Click(object sender, RoutedEventArgs e)
    {
        SiteBox.Text = string.Empty;
        UserBox.Text = string.Empty;
        PassBox.Password = string.Empty;
        SetFormVisible(false);
    }

    private void SaveEntry_Click(object sender, RoutedEventArgs e) => SaveEntry();

    private void Form_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            SaveEntry();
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
        ToolTipService.SetToolTip(PinButton, label);
        AutomationProperties.SetName(PinButton, label);
    }

    private void MoreFlyout_Opening(object sender, object e)
    {
        DeleteButton.Visibility = Visibility.Visible;
        DeleteConfirmPanel.Visibility = Visibility.Collapsed;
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
