using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Rabisco.Data;
using Rabisco.Services;

namespace Rabisco;

public partial class App : Application
{
    private const string WelcomeText =
        "Bem-vindo ao Rabisco! ✏️\n\n" +
        "• Ctrl+N cria uma nova nota\n" +
        "• Ctrl+Alt+N cria uma nota de qualquer lugar do Windows\n" +
        "• Ctrl+Alt+R abre a lista de notas\n" +
        "• O alfinete mantém a nota sempre no topo\n" +
        "• Tudo é salvo automaticamente";

    private NoteRepository? _repository;
    private NoteManager? _notes;
    private MainWindow? _mainWindow;
    private DispatcherQueueTimer? _reminderTimer;
    private DispatcherQueueTimer? _timerCheck;

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    // Não engole o erro (o app cai como antes), mas não deixa uma senha copiada para trás e registra o motivo.
    private static void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        try
        {
            SecureClipboard.ClearNow();
            VaultKey.Lock();
            Directory.CreateDirectory(AppPaths.DataFolder);
            File.AppendAllText(
                Path.Combine(AppPaths.DataFolder, "crash.log"),
                $"[{DateTimeOffset.Now:O}] {e.Exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // Já estamos caindo: nada mais a fazer.
        }
    }

    public static new App Current => (App)Application.Current;

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        _repository = new NoteRepository(NoteRepository.DefaultDatabasePath);
        _repository.Initialize();

        _notes = new NoteManager(_repository);
        _notes.Load();

        StartupRegistration.Refresh();

        _mainWindow = new MainWindow(_notes);
        // No início automático com o Windows o app sobe só na bandeja, com as notas abertas.
        var background = Environment.GetCommandLineArgs().Contains(StartupRegistration.BackgroundArgument);
        if (!background)
        {
            _mainWindow.Activate();
        }

        if (_notes.Notes.Count == 0)
        {
            _notes.Create(WelcomeText);
        }
        else
        {
            _notes.RestoreOpenNotes();
        }

        StartReminders();

        // Uma segunda execução do Rabisco é redirecionada para cá (ver Program.cs).
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        AppInstance.GetCurrent().Activated += (_, _) => dispatcher.TryEnqueue(ShowMainWindow);
    }

    // Confere os calendários logo após subir (com um respiro para a bandeja existir) e depois a cada minuto.
    private void StartReminders()
    {
        _notes!.RemindersDue += events => _mainWindow?.ShowReminder(events);
        _notes.NotificationRequested += (title, message) => _mainWindow?.ShowNotification(title, message);

        // Timers terminam mesmo com o cartão fechado: a checagem fica aqui, não na janela.
        _timerCheck = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _timerCheck.Interval = TimeSpan.FromSeconds(1);
        _timerCheck.IsRepeating = true;
        _timerCheck.Tick += (_, _) =>
        {
            _notes.CheckTimers();
            VaultKey.CheckIdle();
        };
        _timerCheck.Start();

        _reminderTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _reminderTimer.Interval = TimeSpan.FromSeconds(5);
        _reminderTimer.IsRepeating = true;
        _reminderTimer.Tick += (_, _) =>
        {
            _reminderTimer.Interval = TimeSpan.FromMinutes(1);
            _notes.CheckReminders();
        };
        _reminderTimer.Start();
    }

    public void ShowMainWindow() => _mainWindow?.ShowAndActivate();

    // Encerra o app mantendo as notas abertas marcadas para reabrir na próxima execução.
    public void Quit()
    {
        _timerCheck?.Stop();
        _reminderTimer?.Stop();
        _mainWindow?.SaveBounds();
        _notes?.BeginShutdown();
        _notes?.CloseAllWindows();
        _repository?.Dispose();
        VaultKey.Lock();
        SecureClipboard.ClearNow();
        Exit();
    }

    /// <summary>Fecha e reabre o Rabisco (o novo processo aplica a restauração do backup ao subir).</summary>
    public void Restart()
    {
        Program.StartReplacementProcess();
        Quit();
    }
}
