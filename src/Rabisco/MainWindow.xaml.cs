using System.Collections.ObjectModel;
using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Rabisco.Interop;
using Rabisco.Models;
using Rabisco.Services;
using Rabisco.Theming;
using Windows.Graphics;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Rabisco;

/// <summary>Lista de todas as notas, com busca.</summary>
public sealed partial class MainWindow : Window
{
    private const int HotKeyNewNote = 1;
    private const int HotKeyShowList = 2;

    private readonly NoteManager _manager;
    private readonly nint _hwnd;
    private readonly WindowSubclass _subclass;
    private readonly TrayIcon _tray;
    private readonly DispatcherQueueTimer _filterTimer;
    private string _filter = string.Empty;

    public MainWindow(NoteManager manager)
    {
        _manager = manager;
        InitializeComponent();
        WindowTheme.Attach(this, RootGrid, ApplyTitleBarColors);

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;

        _hwnd = WindowNative.GetWindowHandle(this);
        RestoreBounds();

        _filterTimer = DispatcherQueue.CreateTimer();
        _filterTimer.Interval = TimeSpan.FromMilliseconds(100);
        _filterTimer.IsRepeating = false;
        _filterTimer.Tick += (_, _) => ApplyFilter();

        SyncThemeItems();
        _manager.Notes.CollectionChanged += (_, _) => ApplyFilter();
        ApplyFilter();

        // O Rabisco vive só na área de notificação: sem botão na barra de tarefas.
        NativeMethods.HideFromSwitchers(AppWindow, _hwnd);

        _tray = new TrayIcon(_hwnd, "Rabisco") { IsStartupEnabled = () => StartupRegistration.IsEnabled };
        _tray.CommandInvoked += OnTrayCommand;
        _subclass = new WindowSubclass(_hwnd, OnWindowMessage);
        _tray.Add();
        RegisterHotKeys();

        RootGrid.Loaded += (_, _) => ApplyTitleBarColors();
        AppWindow.Closing += OnClosing;
        Closed += OnClosed;
    }

    public ObservableCollection<Note> FilteredNotes { get; } = new();

    public void ShowAndActivate()
    {
        AppWindow.Show();
        Activate();
        NativeMethods.SetForegroundWindow(_hwnd);
    }

    // Reabre a lista onde ela estava; se o monitor não existe mais, usa o tamanho padrão.
    private void RestoreBounds()
    {
        if (AppSettings.MainWindowBounds is { Width: > 0, Height: > 0 } saved)
        {
            var bounds = new RectInt32(saved.X, saved.Y, saved.Width, saved.Height);
            if (DisplayArea.GetFromRect(bounds, DisplayAreaFallback.None) is not null)
            {
                AppWindow.MoveAndResize(bounds);
                return;
            }
        }

        var scale = NativeMethods.GetDpiForWindow(_hwnd) / 96.0;
        AppWindow.Resize(new SizeInt32((int)(380 * scale), (int)(600 * scale)));
    }

    /// <summary>Guarda a posição atual da lista para a próxima vez que ela abrir.</summary>
    public void SaveBounds()
    {
        // Escondida, minimizada ou maximizada, a posição não é a que o usuário arrumou.
        if (!AppWindow.IsVisible ||
            AppWindow.Presenter is OverlappedPresenter { State: not OverlappedPresenterState.Restored })
        {
            return;
        }

        AppSettings.MainWindowBounds = new AppSettings.WindowBounds(
            AppWindow.Position.X, AppWindow.Position.Y, AppWindow.Size.Width, AppWindow.Size.Height);
    }

    private void ApplyTitleBarColors()
    {
        TitleBarColors.Apply(AppWindow.TitleBar, RootGrid.ActualTheme == ElementTheme.Dark);
        RootGrid.Background = ThemePalette.BackgroundBrush;
    }

    private void ApplyFilter()
    {
        _filterTimer.Stop();
        var matches = _manager.Notes.Where(Matches).ToList();
        SyncFilteredNotes(matches);

        EmptyState.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyStateText.Text = _filter.Length == 0
            ? "Nenhuma nota ainda.\nClique em + para começar a rabiscar."
            : "Nenhuma nota encontrada.";
    }

    private void SyncFilteredNotes(List<Note> matches)
    {
        if (matches.Count == 0)
        {
            if (FilteredNotes.Count > 0)
            {
                FilteredNotes.Clear();
            }

            return;
        }

        if (FilteredNotes.Count == 0)
        {
            foreach (var note in matches)
            {
                FilteredNotes.Add(note);
            }

            return;
        }

        var matchSet = new HashSet<Note>(matches);
        for (var i = FilteredNotes.Count - 1; i >= 0; i--)
        {
            if (!matchSet.Contains(FilteredNotes[i]))
            {
                FilteredNotes.RemoveAt(i);
            }
        }

        for (var i = 0; i < matches.Count; i++)
        {
            var target = matches[i];
            if (i < FilteredNotes.Count && ReferenceEquals(FilteredNotes[i], target))
            {
                continue;
            }

            var current = FilteredNotes.IndexOf(target);
            if (current >= 0)
            {
                FilteredNotes.Move(current, i);
            }
            else
            {
                FilteredNotes.Insert(i, target);
            }
        }
    }

    // Busca sem diferenciar maiúsculas nem acentos ("acao" encontra "Ação").
    private bool Matches(Note note) =>
        _filter.Length == 0 ||
        CultureInfo.CurrentCulture.CompareInfo.IndexOf(
            note.Content, _filter, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        _filter = sender.Text.Trim();
        if (_filter.Length == 0)
        {
            ApplyFilter();
            return;
        }

        _filterTimer.Stop();
        _filterTimer.Start();
    }

    private void NewNote_Click(object sender, RoutedEventArgs e) => _manager.Create();

    private void NewNoteSplit_Click(SplitButton sender, SplitButtonClickEventArgs e) => _manager.Create();

    private void NewCalendar_Click(object sender, RoutedEventArgs e) => _manager.Create(kind: NoteKind.Calendar);

    private void NewVault_Click(object sender, RoutedEventArgs e) => _manager.Create(kind: NoteKind.Vault);

    private void NewImage_Click(object sender, RoutedEventArgs e) => _manager.Create(kind: NoteKind.Image);

    private void NewTimer_Click(object sender, RoutedEventArgs e) => _manager.Create(kind: NoteKind.Timer);

    private void NewClock_Click(object sender, RoutedEventArgs e) => _manager.Create(kind: NoteKind.Clock);

    private void NewCounter_Click(object sender, RoutedEventArgs e) => _manager.Create(kind: NoteKind.Counter);

    private void NewCalculator_Click(object sender, RoutedEventArgs e) => _manager.Create(kind: NoteKind.Calculator);

    private void NewChecklist_Click(object sender, RoutedEventArgs e) => _manager.Create(kind: NoteKind.Checklist);

    /// <summary>Notificação do Windows genérica (ex.: timer finalizado).</summary>
    public void ShowNotification(string title, string message) => _tray.ShowBalloon(title, message);

    /// <summary>Notificação do Windows para os eventos marcados para hoje.</summary>
    public void ShowReminder(IReadOnlyList<CalendarEvent> events)
    {
        var message = string.Join('\n', events.Select(e => e.Title));
        _tray.ShowBalloon(events.Count == 1 ? "Hoje no calendário" : $"Hoje no calendário ({events.Count})", message);
    }

    private void NotesList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is Note note)
        {
            _manager.Open(note);
        }
    }

    private void Card_PointerEntered(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) =>
        CardGlow.Show((Grid)sender);

    private void Card_PointerExited(object sender, Microsoft.UI.Xaml.Input.PointerRoutedEventArgs e) =>
        CardGlow.Hide((Grid)sender);

    private void OpenNote_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is Note note)
        {
            _manager.Open(note);
        }
    }

    private async void DeleteNote_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not Note note)
        {
            return;
        }

        if (!note.IsEmpty)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = Content.XamlRoot,
                RequestedTheme = RootGrid.RequestedTheme,
                Background = ThemePalette.SurfaceBrush,
                Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
                Title = "Excluir nota?",
                Content = "Esta nota será apagada permanentemente.",
                PrimaryButtonText = "Excluir",
                CloseButtonText = "Cancelar",
                DefaultButton = ContentDialogButton.Close,
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }
        }

        _manager.Delete(note);
    }

    private void SyncThemeItems()
    {
        ThemeCrtItem.IsChecked = AppSettings.Theme == AppTheme.Crt;
        ThemeCrtRoseItem.IsChecked = AppSettings.Theme == AppTheme.CrtRose;
        ThemeMidnightItem.IsChecked = AppSettings.Theme == AppTheme.Midnight;
    }

    private void Theme_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string tag && Enum.TryParse<AppTheme>(tag, out var theme))
        {
            AppSettings.Theme = theme;
        }
    }

    private void Quit_Click(object sender, RoutedEventArgs e) => App.Current.Quit();

    // ---- Backup ----

    private bool _backupBusy;

    private async void Backup_Click(object sender, RoutedEventArgs e)
    {
        if (_backupBusy)
        {
            return;
        }

        _backupBusy = true;
        try
        {
            await CreateBackupAsync();
        }
        finally
        {
            _backupBusy = false;
        }
    }

    private async Task CreateBackupAsync()
    {
        var create = !VaultKey.HasMasterPassword;
        var password = await AskPasswordAsync(
            create ? "Crie uma senha mestra" : "Fazer backup",
            create
                ? "O backup é cifrado com a senha mestra, a mesma que protege o cofre de senhas. " +
                  $"Use pelo menos {VaultKey.MinPasswordLength} caracteres. Sem ela, nem você consegue restaurar o backup."
                : "Digite a senha mestra. Ela será pedida para restaurar este backup, inclusive em outro computador.",
            "Continuar",
            confirm: create,
            accept: async value =>
            {
                try
                {
                    if (create)
                    {
                        await VaultKey.SetMasterPasswordAsync(value);
                        return null;
                    }

                    return await VaultKey.VerifyAsync(value) ? null : "Senha incorreta.";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
                {
                    // Sem isto, uma chave ilegível derrubava o app (exceção dentro de um handler async void).
                    return "Não foi possível abrir a chave do cofre neste computador.";
                }
            });
        if (password is null)
        {
            return;
        }

        var picker = new FileSavePicker
        {
            SuggestedStartLocation = PickerLocationId.ComputerFolder,
            SuggestedFileName = $"Rabisco-backup-{DateTime.Now:yyyy-MM-dd}",
        };
        picker.FileTypeChoices.Add("Backup do Rabisco", [BackupService.Extension]);
        InitializeWithWindow.Initialize(picker, _hwnd);
        var file = await picker.PickSaveFileAsync();
        if (file is null || string.IsNullOrEmpty(file.Path))
        {
            return;
        }

        _manager.FlushOpenWindows();
        try
        {
            await BackupService.CreateAsync(_manager.BackupDatabase, file.Path, password);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Data.Sqlite.SqliteException or System.Security.Cryptography.CryptographicException)
        {
            await ShowMessageAsync("Não foi possível salvar o backup", ex.Message);
            return;
        }

        await ShowMessageAsync(
            "Backup salvo",
            $"{file.Path}\n\nO arquivo está cifrado com a senha mestra. Guarde a senha: sem ela o backup não abre.");
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (_backupBusy)
        {
            return;
        }

        _backupBusy = true;
        try
        {
            await RestoreBackupAsync();
        }
        finally
        {
            _backupBusy = false;
        }
    }

    private async Task RestoreBackupAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.ComputerFolder };
        picker.FileTypeFilter.Add(BackupService.Extension);
        InitializeWithWindow.Initialize(picker, _hwnd);
        var file = await picker.PickSingleFileAsync();
        if (file is null || string.IsNullOrEmpty(file.Path))
        {
            return;
        }

        var password = await AskPasswordAsync(
            "Restaurar backup",
            "Todas as notas e senhas deste computador serão substituídas pelas do backup, e o Rabisco vai reiniciar. " +
            $"Os dados atuais ficam guardados em {AppPaths.DataFolder}\\antes-da-restauracao-…\n\n" +
            "Digite a senha mestra usada quando o backup foi feito.",
            "Restaurar",
            confirm: false,
            accept: async value =>
            {
                try
                {
                    return await BackupService.StageRestoreAsync(file.Path, value) switch
                    {
                        RestoreResult.Ok => null,
                        RestoreResult.WrongPassword => "Senha incorreta (ou o arquivo está corrompido).",
                        RestoreResult.NewerVersion => "Este backup foi feito por uma versão mais nova do Rabisco. Atualize o app antes de restaurar.",
                        _ => "Este arquivo não é um backup válido do Rabisco.",
                    };
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
                {
                    return $"Não foi possível ler o backup: {ex.Message}";
                }
            });
        if (password is null)
        {
            return;
        }

        App.Current.Restart();
    }

    /// <summary>
    /// Pede uma senha num diálogo; <paramref name="accept"/> devolve uma mensagem de erro (o diálogo continua aberto)
    /// ou null para aceitar. Retorna a senha aceita, ou null se cancelado.
    /// </summary>
    private async Task<string?> AskPasswordAsync(string title, string message, string primary, bool confirm, Func<string, Task<string?>> accept)
    {
        var passwordBox = new PasswordBox { PlaceholderText = confirm ? "Nova senha mestra" : "Senha mestra", MaxLength = 256 };
        var confirmBox = new PasswordBox
        {
            PlaceholderText = "Confirme a senha",
            MaxLength = 256,
            Visibility = confirm ? Visibility.Visible : Visibility.Collapsed,
        };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var progress = new ProgressRing { Width = 20, Height = 20, IsActive = false, HorizontalAlignment = HorizontalAlignment.Left };

        var panel = new StackPanel { Spacing = 10, MaxWidth = 380 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(passwordBox);
        panel.Children.Add(confirmBox);
        panel.Children.Add(error);
        panel.Children.Add(progress);

        var dialog = CreateDialog(title, panel);
        dialog.PrimaryButtonText = primary;
        dialog.CloseButtonText = "Cancelar";
        dialog.DefaultButton = ContentDialogButton.Primary;

        string? accepted = null;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var value = passwordBox.Password;
                var problem = confirm
                    ? VaultKey.ValidateNew(value, confirmBox.Password)
                    : value.Length == 0 ? "Digite a senha mestra." : null;

                if (problem is null)
                {
                    dialog.IsPrimaryButtonEnabled = false;
                    progress.IsActive = true;
                    try
                    {
                        problem = await accept(value);
                    }
                    finally
                    {
                        progress.IsActive = false;
                        dialog.IsPrimaryButtonEnabled = true;
                    }
                }

                if (problem is not null)
                {
                    error.Text = problem;
                    error.Visibility = Visibility.Visible;
                    passwordBox.Focus(FocusState.Programmatic);
                    args.Cancel = true;
                    return;
                }

                accepted = value;
            }
            finally
            {
                deferral.Complete();
            }
        };

        var result = await dialog.ShowAsync();
        passwordBox.Password = string.Empty;
        confirmBox.Password = string.Empty;
        return result == ContentDialogResult.Primary ? accepted : null;
    }

    private async Task ShowMessageAsync(string title, string message)
    {
        var dialog = CreateDialog(title, new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        dialog.CloseButtonText = "OK";
        await dialog.ShowAsync();
    }

    private ContentDialog CreateDialog(string title, object content)
    {
        ShowAndActivate();
        return new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            RequestedTheme = RootGrid.RequestedTheme,
            Background = ThemePalette.SurfaceBrush,
            Style = (Style)Application.Current.Resources["DefaultContentDialogStyle"],
            Title = title,
            Content = content,
        };
    }

    private void RegisterHotKeys()
    {
        const uint modifiers = NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT;

        // Se outro programa já usa o atalho, o registro falha e o Rabisco segue sem ele.
        NativeMethods.RegisterHotKey(_hwnd, HotKeyNewNote, modifiers, 'N');
        NativeMethods.RegisterHotKey(_hwnd, HotKeyShowList, modifiers, 'R');
    }

    private void OnTrayCommand(int command)
    {
        // Fora do loop de mensagens do menu/ícone.
        DispatcherQueue.TryEnqueue(() =>
        {
            switch (command)
            {
                case TrayIcon.CommandShowList:
                    ShowAndActivate();
                    break;
                case TrayIcon.CommandNewNote:
                    _manager.Create();
                    break;
                case TrayIcon.CommandNewCalendar:
                    _manager.Create(kind: NoteKind.Calendar);
                    break;
                case TrayIcon.CommandNewChecklist:
                    _manager.Create(kind: NoteKind.Checklist);
                    break;
                case TrayIcon.CommandNewVault:
                    _manager.Create(kind: NoteKind.Vault);
                    break;
                case TrayIcon.CommandToggleStartup:
                    StartupRegistration.SetEnabled(!StartupRegistration.IsEnabled);
                    break;
                case TrayIcon.CommandQuit:
                    App.Current.Quit();
                    break;
            }
        });
    }

    private nint? OnWindowMessage(uint message, nuint wParam, nint lParam)
    {
        if (_tray.HandleMessage(message, lParam))
        {
            return 0;
        }

        switch (message)
        {
            case NativeMethods.WM_HOTKEY:
                var id = (int)wParam;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (id == HotKeyNewNote)
                    {
                        _manager.Create();
                    }
                    else if (id == HotKeyShowList)
                    {
                        ShowAndActivate();
                    }
                });
                return 0;

            case NativeMethods.WM_QUERYENDSESSION:
                // Logoff/desligamento: salva tudo e mantém as notas abertas para a próxima sessão.
                SaveBounds();
                _manager.BeginShutdown();
                break;

            case NativeMethods.WM_ENDSESSION when wParam == 0:
                // Outro app cancelou o desligamento.
                _manager.CancelShutdown();
                break;
        }

        return null;
    }

    // Fechar a lista com notas abertas só a esconde; as notas continuam na tela.
    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        SaveBounds();
        if (_manager.HasOpenNotes && !_manager.IsShuttingDown)
        {
            args.Cancel = true;
            sender.Hide();
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        NativeMethods.UnregisterHotKey(_hwnd, HotKeyNewNote);
        NativeMethods.UnregisterHotKey(_hwnd, HotKeyShowList);
        _tray.Dispose();
        _subclass.Dispose();
    }
}
