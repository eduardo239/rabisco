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
/// Cartão de cofre de senhas, protegido pela senha mestra (ver <see cref="VaultKey"/>). Bloqueado, não mostra
/// nada; desbloqueado, a senha só é descriptografada no instante da cópia.
/// </summary>
public sealed partial class VaultWindow : Window, INoteWindow
{
    private enum LockMode
    {
        None,
        Setup,
        Unlock,
        Change,
    }

    private const int DefaultWidth = 320;
    private const int DefaultHeight = 420;
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan FeedbackDelay = TimeSpan.FromSeconds(4);

    private readonly NoteManager _manager;
    private readonly nint _hwnd;
    private readonly DispatcherQueueTimer _layoutTimer;
    private readonly DispatcherQueueTimer _feedbackTimer;
    private readonly List<VaultEntry> _entries;
    private readonly Dictionary<string, FontIcon> _copyIcons = new();
    private Brush _ink = ThemePalette.InkBrush;
    private string? _copiedId;
    private bool _layoutDirty;
    private LockMode _lockMode;
    private bool _busy;

    public VaultWindow(Note note, NoteManager manager)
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
            SetCopiedId(null);
            StatusText.Text = string.Empty;
        };

        ApplyFont();
        UpdatePinButton();
        AppSettings.FontChanged += OnFontChanged;
        VaultKey.StateChanged += OnVaultStateChanged;

        RootGrid.Loaded += (_, _) =>
        {
            ApplyColors();
            UpdateCaptionInset();
            UpdateLockUi();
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
        VaultKey.StateChanged -= OnVaultStateChanged;
        PassBox.Password = string.Empty;
        ClearLockBoxes();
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
        RootGrid.Background = ThemePalette.BackgroundBrush;
        StatusText.Foreground = _ink;
        LockIcon.Foreground = _ink;
        LockTitle.Foreground = _ink;
        LockHint.Foreground = _ink;
        LockStatus.Foreground = _ink;
        TitleBarColors.Apply(AppWindow.TitleBar, dark);
        Render();
    }

    // ---- Senha mestra ----

    private void OnVaultStateChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(UpdateLockUi);

    private void UpdateLockUi()
    {
        var state = VaultKey.State;
        if (_lockMode == LockMode.Change && state == VaultKeyState.Unlocked)
        {
            return;
        }

        ShowLockMode(state switch
        {
            VaultKeyState.Unlocked => LockMode.None,
            VaultKeyState.Locked => LockMode.Unlock,
            _ => LockMode.Setup,
        });
    }

    private void ShowLockMode(LockMode mode)
    {
        var changed = mode != _lockMode;
        _lockMode = mode;

        var locked = mode != LockMode.None;
        LockPanel.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
        ContentGrid.Visibility = locked ? Visibility.Collapsed : Visibility.Visible;

        if (!locked)
        {
            ClearLockBoxes();
            Render();
            return;
        }

        // Fecha o formulário de nova senha: ao desbloquear, o cofre volta limpo.
        CancelAdd_Click(this, new RoutedEventArgs());
        if (!changed)
        {
            return;
        }

        ClearLockBoxes();
        LockStatus.Text = string.Empty;
        CurrentBox.Visibility = mode is LockMode.Unlock or LockMode.Change ? Visibility.Visible : Visibility.Collapsed;
        NewBox.Visibility = mode is LockMode.Setup or LockMode.Change ? Visibility.Visible : Visibility.Collapsed;
        ConfirmBox.Visibility = NewBox.Visibility;
        LockCancel.Visibility = mode == LockMode.Change ? Visibility.Visible : Visibility.Collapsed;
        CurrentBox.PlaceholderText = mode == LockMode.Change ? "Senha mestra atual" : "Senha mestra";

        switch (mode)
        {
            case LockMode.Setup:
                LockTitle.Text = "Crie uma senha mestra";
                LockHint.Text = (VaultKey.State == VaultKeyState.NoMasterPassword
                        ? "As senhas já guardadas continuam aqui; a partir de agora, abri-las pede a senha mestra. "
                        : string.Empty) +
                    $"Ela protege o cofre e os backups. Use pelo menos {VaultKey.MinPasswordLength} caracteres. " +
                    "Se você esquecê-la, não há como recuperar as senhas.";
                LockSubmit.Content = "Criar";
                break;
            case LockMode.Unlock:
                LockTitle.Text = "Cofre bloqueado";
                LockHint.Text = $"Digite a senha mestra. O cofre bloqueia sozinho após {VaultKey.AutoLockAfter.TotalMinutes:0} minutos sem uso.";
                LockSubmit.Content = "Desbloquear";
                break;
            case LockMode.Change:
                LockTitle.Text = "Alterar senha mestra";
                LockHint.Text = "Backups feitos antes continuam abrindo só com a senha antiga.";
                LockSubmit.Content = "Alterar";
                break;
        }

        DispatcherQueue.TryEnqueue(() =>
            (CurrentBox.Visibility == Visibility.Visible ? CurrentBox : NewBox).Focus(FocusState.Programmatic));
    }

    private void ClearLockBoxes()
    {
        CurrentBox.Password = string.Empty;
        NewBox.Password = string.Empty;
        ConfirmBox.Password = string.Empty;
    }

    private async Task SubmitLockAsync()
    {
        if (_busy)
        {
            return;
        }

        var mode = _lockMode;
        string? error = null;
        if (mode is LockMode.Setup or LockMode.Change)
        {
            error = VaultKey.ValidateNew(NewBox.Password, ConfirmBox.Password);
        }

        if (error is null && (mode is LockMode.Unlock or LockMode.Change) && CurrentBox.Password.Length == 0)
        {
            error = "Digite a senha mestra.";
        }

        if (error is not null)
        {
            LockStatus.Text = error;
            return;
        }

        SetBusy(true);
        try
        {
            switch (mode)
            {
                case LockMode.Setup:
                    await VaultKey.SetMasterPasswordAsync(NewBox.Password);
                    break;
                case LockMode.Unlock:
                    if (!await VaultKey.UnlockAsync(CurrentBox.Password))
                    {
                        error = "Senha incorreta.";
                    }

                    break;
                case LockMode.Change:
                    if (await VaultKey.ChangeMasterPasswordAsync(CurrentBox.Password, NewBox.Password))
                    {
                        _lockMode = LockMode.None;
                        ShowStatus("Senha mestra alterada.");
                    }
                    else
                    {
                        error = "A senha atual está incorreta.";
                    }

                    break;
            }
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            error = "Não foi possível abrir a chave do cofre neste computador.";
        }
        finally
        {
            SetBusy(false);
        }

        if (error is not null)
        {
            CurrentBox.Password = string.Empty;
            LockStatus.Text = error;
            CurrentBox.Focus(FocusState.Programmatic);
            return;
        }

        UpdateLockUi();
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        LockProgress.IsActive = busy;
        LockSubmit.IsEnabled = !busy;
        LockCancel.IsEnabled = !busy;
    }

    private async void LockSubmit_Click(object sender, RoutedEventArgs e) => await SubmitLockAsync();

    private async void Lock_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            await SubmitLockAsync();
        }
    }

    private void LockCancel_Click(object sender, RoutedEventArgs e)
    {
        _lockMode = LockMode.None;
        UpdateLockUi();
    }

    private void LockNow_Click(object sender, RoutedEventArgs e)
    {
        MoreFlyout.Hide();
        VaultKey.Lock();
    }

    private void ChangePassword_Click(object sender, RoutedEventArgs e)
    {
        MoreFlyout.Hide();
        ShowLockMode(LockMode.Change);
    }

    // ---- Credenciais ----

    private void Render()
    {
        EntriesPanel.Children.Clear();
        _copyIcons.Clear();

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

        var copyIcon = new FontIcon { Glyph = _copiedId == entry.Id ? "" : "", FontSize = 14 };
        _copyIcons[entry.Id] = copyIcon;

        var copy = new Button
        {
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Background = ThemePalette.TransparentBrush,
            BorderThickness = new Thickness(0),
            Content = copyIcon,
        };
        AutomationProperties.SetName(copy, $"Copiar senha de {entry.Site}");
        copy.Click += (_, _) => CopyPassword(entry);
        Grid.SetColumn(copy, 1);

        var remove = new Button
        {
            Width = 28,
            Height = 32,
            Padding = new Thickness(0),
            Background = ThemePalette.TransparentBrush,
            BorderThickness = new Thickness(0),
            Content = new FontIcon { Glyph = "", FontSize = 12 },
            Flyout = CreateRemoveConfirmation(entry),
        };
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
            SetCopiedId(entry.Id);
            ShowStatus($"Senha copiada. Some da área de transferência em {SecureClipboard.ClearAfter.TotalSeconds:0} s.");
        }
        catch (VaultLockedException)
        {
            UpdateLockUi();
        }
        catch (CryptographicException)
        {
            // Dados adulterados ou cifrados com outra chave.
            ShowStatus("Não foi possível abrir esta senha: o dado guardado está corrompido.");
        }
    }

    private void SetCopiedId(string? id)
    {
        if (_copiedId == id)
        {
            return;
        }

        if (_copiedId is not null && _copyIcons.TryGetValue(_copiedId, out var prevIcon))
        {
            prevIcon.Glyph = "";
        }

        _copiedId = id;
        if (_copiedId is not null && _copyIcons.TryGetValue(_copiedId, out var nextIcon))
        {
            nextIcon.Glyph = "";
        }
    }

    private void ShowStatus(string message)
    {
        StatusText.Text = message;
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
        catch (VaultLockedException)
        {
            UpdateLockUi();
            return;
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
        AutomationProperties.SetName(PinButton, label);
    }

    private void MoreFlyout_Opening(object sender, object e)
    {
        // Bloqueado, o menu só leva à lista: nem bloquear de novo, nem trocar a senha, nem excluir o cofre.
        var unlocked = VaultKey.State == VaultKeyState.Unlocked && _lockMode == LockMode.None;
        LockNowButton.Visibility = unlocked ? Visibility.Visible : Visibility.Collapsed;
        ChangePasswordButton.Visibility = unlocked ? Visibility.Visible : Visibility.Collapsed;
        DeleteButton.Visibility = unlocked || Note.IsEmpty ? Visibility.Visible : Visibility.Collapsed;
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
