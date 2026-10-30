using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Dispatching;
using Windows.ApplicationModel.DataTransfer;

namespace Rabisco.Services;

/// <summary>
/// Copia uma senha para a área de transferência sem deixá-la no histórico (Win+V) nem sincronizada
/// entre dispositivos, e a apaga depois de <see cref="ClearAfter"/> se ainda for o conteúdo copiado.
/// </summary>
public static class SecureClipboard
{
    public static readonly TimeSpan ClearAfter = TimeSpan.FromSeconds(30);

    private static DispatcherQueueTimer? _timer;
    private static byte[]? _hash;

    public static void Copy(string secret)
    {
        var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        package.SetText(secret);
        Clipboard.SetContentWithOptions(package, new ClipboardContentOptions
        {
            IsAllowedInHistory = false,
            IsRoamable = false,
        });

        // Guarda só o hash, para reconhecer a senha depois sem mantê-la em memória.
        _hash = SHA256.HashData(Encoding.UTF8.GetBytes(secret));

        if (_timer is null)
        {
            _timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
            _timer.IsRepeating = false;
            _timer.Interval = ClearAfter;
            _timer.Tick += (_, _) => ClearIfUnchanged();
        }

        _timer.Stop();
        _timer.Start();
    }

    private static async void ClearIfUnchanged()
    {
        var expected = _hash;
        _hash = null;

        try
        {
            var content = Clipboard.GetContent();
            if (expected is not null && content.Contains(StandardDataFormats.Text))
            {
                var text = await content.GetTextAsync();
                if (CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(text)), expected))
                {
                    Clipboard.Clear();
                }
            }
        }
        catch (Exception)
        {
            // Área de transferência ocupada por outro programa: tenta limpar de novo na próxima cópia.
        }
    }
}
