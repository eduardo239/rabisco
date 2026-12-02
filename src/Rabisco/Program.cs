using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Rabisco.Interop;
using Rabisco.Services;

namespace Rabisco;

public static class Program
{
    private const string InstanceKey = "Rabisco.Main";

    /// <summary>Argumento do reinício: "--restart-after &lt;pid&gt;" espera o processo antigo terminar.</summary>
    public const string RestartAfterArgument = "--restart-after";

    /// <summary>Abre um novo Rabisco que espera este terminar (usar logo antes de encerrar o app).</summary>
    public static void StartReplacementProcess()
    {
        var path = Environment.ProcessPath ?? throw new InvalidOperationException("Caminho do Rabisco desconhecido.");
        Process.Start(new ProcessStartInfo(path)
        {
            ArgumentList = { RestartAfterArgument, Environment.ProcessId.ToString(CultureInfo.InvariantCulture) },
            UseShellExecute = false,
        });
    }

    private static void WaitForExit(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            process.WaitForExit(TimeSpan.FromSeconds(15));
        }
        catch (ArgumentException)
        {
            // Já terminou.
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();

        // Reinício depois de restaurar um backup: espera o processo antigo largar o banco e a instância única.
        var waitIndex = Array.IndexOf(args, RestartAfterArgument);
        if (waitIndex >= 0 && waitIndex + 1 < args.Length && int.TryParse(args[waitIndex + 1], out var oldProcessId))
        {
            WaitForExit(oldProcessId);
        }

        if (TryRedirectToRunningInstance())
        {
            return 0;
        }

        // Antes de qualquer acesso ao banco, à chave do cofre ou às configurações.
        BackupService.ApplyPendingRestore();

        Application.Start(p =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new App();
        });
        return 0;
    }

    // Se o Rabisco já estiver aberto, entrega a ativação para ele (que mostra a lista de notas)
    // e encerra este processo. Evita dois processos escrevendo no mesmo banco.
    private static bool TryRedirectToRunningInstance()
    {
        var mainInstance = AppInstance.FindOrRegisterForKey(InstanceKey);
        if (mainInstance.IsCurrent)
        {
            return false;
        }

        NativeMethods.AllowSetForegroundWindow(mainInstance.ProcessId);
        var activationArgs = AppInstance.GetCurrent().GetActivatedEventArgs();
        Task.Run(() => mainInstance.RedirectActivationToAsync(activationArgs).AsTask()).Wait();
        return true;
    }
}
