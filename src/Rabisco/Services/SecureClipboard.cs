using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Dispatching;
using Rabisco.Interop;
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

    /// <summary>
    /// Ao encerrar o app: apaga já a senha copiada, se ela ainda estiver na área de transferência.
    /// Sem isto, sair antes dos <see cref="ClearAfter"/> deixava a senha lá indefinidamente.
    /// </summary>
    public static void ClearNow()
    {
        _timer?.Stop();
        var expected = _hash;
        _hash = null;
        if (expected is null || !NativeMethods.OpenClipboard(0))
        {
            return;
        }

        try
        {
            if (ReadClipboardText() is { } text &&
                CryptographicOperations.FixedTimeEquals(SHA256.HashData(Encoding.UTF8.GetBytes(text)), expected))
            {
                NativeMethods.EmptyClipboard();
            }
        }
        finally
        {
            NativeMethods.CloseClipboard();
        }
    }

    // Chamar com a área de transferência aberta.
    private static string? ReadClipboardText()
    {
        var handle = NativeMethods.GetClipboardData(NativeMethods.CF_UNICODETEXT);
        if (handle == 0)
        {
            return null;
        }

        var pointer = NativeMethods.GlobalLock(handle);
        if (pointer == 0)
        {
            return null;
        }

        try
        {
            var maxChars = (int)Math.Min((ulong)NativeMethods.GlobalSize(handle) / 2, int.MaxValue);
            var text = Marshal.PtrToStringUni(pointer, maxChars);
            var end = text.IndexOf('\0');
            return end >= 0 ? text[..end] : text;
        }
        finally
        {
            NativeMethods.GlobalUnlock(handle);
        }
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
