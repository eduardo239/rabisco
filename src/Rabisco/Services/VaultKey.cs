using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Rabisco.Services;

public enum VaultKeyState
{
    /// <summary>Nenhuma chave criada ainda (cofre nunca usado).</summary>
    None,

    /// <summary>Chave de versões antigas, protegida só pelo Windows: precisa ganhar uma senha mestra.</summary>
    NoMasterPassword,

    Locked,
    Unlocked,
}

/// <summary>Tentativa de usar a chave do cofre com ele bloqueado.</summary>
public sealed class VaultLockedException : InvalidOperationException
{
    public VaultLockedException() : base("O cofre está bloqueado.")
    {
    }
}

/// <summary>
/// Chave do cofre protegida por senha mestra.
/// <list type="bullet">
/// <item>A chave AES-256 que cifra as senhas é aleatória. Ela é embrulhada (AES-256-GCM) com uma chave derivada da
/// senha mestra por PBKDF2-SHA256 (600 mil iterações, sal aleatório). Sem a senha mestra a chave não abre.</item>
/// <item>Em disco, esse envelope ainda passa pelo DPAPI do Windows (conta atual), como antes: copiar o
/// <c>vault.key</c> para outro PC não basta, e quem está logado na conta ainda precisa da senha mestra.</item>
/// <item>O backup leva só o envelope (sem DPAPI), então abre em outro PC com a senha mestra.</item>
/// <item>A chave aberta fica só em memória e é apagada ao bloquear, após <see cref="AutoLockAfter"/> sem uso.</item>
/// </list>
/// </summary>
public static class VaultKey
{
    public const int MinPasswordLength = 8;
    public static readonly TimeSpan AutoLockAfter = TimeSpan.FromMinutes(5);

    internal const int Iterations = 600_000;
    internal const int MinIterations = 100_000;
    internal const int MaxIterations = 10_000_000;
    internal const int SaltSize = 16;
    internal const int NonceSize = 12;
    internal const int TagSize = 16;
    private const int KeySize = 32;

    // Envelope: "RBVK" | versão (1) | iterações (4) | sal (16) | nonce (12) | tag (16) | chave embrulhada (32).
    private static readonly byte[] Magic = "RBVK"u8.ToArray();
    private const byte EnvelopeVersion = 2;
    private const int HeaderSize = 4 + 1 + 4 + SaltSize + NonceSize;
    private const int EnvelopeSize = HeaderSize + TagSize + KeySize;

    private static readonly byte[] Entropy = "Rabisco.Vault.v1"u8.ToArray();

    private static byte[]? _key;
    private static DateTimeOffset _lastUse;

    public static string KeyPath { get; } = Path.Combine(AppPaths.DataFolder, "vault.key");

    /// <summary>Disparado ao bloquear, desbloquear ou criar a senha mestra (na thread de quem chamou).</summary>
    public static event EventHandler? StateChanged;

    public static VaultKeyState State
    {
        get
        {
            if (_key is not null)
            {
                return VaultKeyState.Unlocked;
            }

            byte[]? stored;
            try
            {
                stored = ReadStored();
            }
            catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
            {
                // Chave ilegível (arquivo corrompido ou de outra conta do Windows). Tratar como "Locked" evita que a
                // interface ofereça criar uma senha nova por cima dela; abrir mostra o erro e nada é sobrescrito.
                return VaultKeyState.Locked;
            }

            if (stored is null)
            {
                return VaultKeyState.None;
            }

            var legacy = stored.Length == KeySize;
            CryptographicOperations.ZeroMemory(stored);
            return legacy ? VaultKeyState.NoMasterPassword : VaultKeyState.Locked;
        }
    }

    public static bool HasMasterPassword => State is VaultKeyState.Locked or VaultKeyState.Unlocked;

    /// <summary>Mensagem de erro para uma senha nova inválida, ou null se ela serve.</summary>
    public static string? ValidateNew(string password, string confirmation)
    {
        if (password.Length < MinPasswordLength)
        {
            return $"A senha mestra precisa ter pelo menos {MinPasswordLength} caracteres.";
        }

        return password == confirmation ? null : "As senhas não são iguais.";
    }

    /// <summary>Cria a senha mestra. Uma chave antiga (sem senha) é mantida, então as senhas guardadas continuam valendo.</summary>
    public static async Task SetMasterPasswordAsync(string password)
    {
        var stored = ReadStored();
        if (stored is not null && stored.Length != KeySize)
        {
            CryptographicOperations.ZeroMemory(stored);
            throw new InvalidOperationException("O cofre já tem senha mestra.");
        }

        var key = stored ?? RandomNumberGenerator.GetBytes(KeySize);
        var envelope = await Task.Run(() => Wrap(key, password, Iterations));
        WriteProtected(KeyPath, envelope);
        SetKey(key);
    }

    /// <returns>false se a senha estiver errada.</returns>
    public static async Task<bool> UnlockAsync(string password)
    {
        var envelope = ReadEnvelope();
        var key = await Task.Run(() => TryUnwrap(envelope, password));
        if (key is null)
        {
            return false;
        }

        SetKey(key);
        return true;
    }

    /// <summary>Confere a senha mestra sem desbloquear o cofre.</summary>
    public static async Task<bool> VerifyAsync(string password)
    {
        var envelope = ReadEnvelope();
        var key = await Task.Run(() => TryUnwrap(envelope, password));
        if (key is null)
        {
            return false;
        }

        CryptographicOperations.ZeroMemory(key);
        return true;
    }

    /// <returns>false se a senha atual estiver errada.</returns>
    public static async Task<bool> ChangeMasterPasswordAsync(string current, string newPassword)
    {
        var envelope = ReadEnvelope();
        var rewrapped = await Task.Run(() =>
        {
            var key = TryUnwrap(envelope, current);
            if (key is null)
            {
                return null;
            }

            try
            {
                return Wrap(key, newPassword, Iterations);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        });

        if (rewrapped is null)
        {
            return false;
        }

        WriteProtected(KeyPath, rewrapped);
        return true;
    }

    public static void Lock()
    {
        if (_key is null)
        {
            return;
        }

        CryptographicOperations.ZeroMemory(_key);
        _key = null;
        StateChanged?.Invoke(null, EventArgs.Empty);
    }

    /// <summary>Chamado periodicamente: bloqueia o cofre depois de <see cref="AutoLockAfter"/> sem uso.</summary>
    public static void CheckIdle()
    {
        if (_key is not null && DateTimeOffset.UtcNow - _lastUse > AutoLockAfter)
        {
            Lock();
        }
    }

    /// <summary>Cópia da chave aberta (o chamador deve zerá-la). Conta como uso para o bloqueio automático.</summary>
    /// <exception cref="VaultLockedException">Cofre bloqueado.</exception>
    internal static byte[] UseKey()
    {
        if (_key is null)
        {
            throw new VaultLockedException();
        }

        _lastUse = DateTimeOffset.UtcNow;
        return (byte[])_key.Clone();
    }

    /// <summary>Envelope portátil (sem DPAPI) para o backup, ou null se não há senha mestra.</summary>
    internal static byte[]? ExportEnvelope()
    {
        var stored = ReadStored();
        if (stored is null || stored.Length != EnvelopeSize)
        {
            if (stored is not null)
            {
                CryptographicOperations.ZeroMemory(stored);
            }

            return null;
        }

        return stored;
    }

    /// <summary>Confere se um envelope (vindo de um backup) abre com a senha.</summary>
    internal static bool EnvelopeOpens(byte[] envelope, string password)
    {
        var key = TryUnwrap(envelope, password);
        if (key is null)
        {
            return false;
        }

        CryptographicOperations.ZeroMemory(key);
        return true;
    }

    /// <summary>Grava um envelope protegido pelo DPAPI da conta atual.</summary>
    internal static void WriteProtected(string path, byte[] envelope)
    {
        var protectedBytes = ProtectedData.Protect(envelope, Entropy, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, protectedBytes);
        File.Move(temp, path, overwrite: true);
    }

    internal static byte[] DeriveKey(string password, ReadOnlySpan<byte> salt, int iterations)
    {
        var bytes = Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC));
        try
        {
            return Rfc2898DeriveBytes.Pbkdf2(bytes, salt, iterations, HashAlgorithmName.SHA256, KeySize);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static void SetKey(byte[] key)
    {
        if (_key is not null)
        {
            CryptographicOperations.ZeroMemory(_key);
        }

        _key = key;
        _lastUse = DateTimeOffset.UtcNow;
        StateChanged?.Invoke(null, EventArgs.Empty);
    }

    private static byte[]? ReadStored()
    {
        if (!File.Exists(KeyPath))
        {
            return null;
        }

        return ProtectedData.Unprotect(File.ReadAllBytes(KeyPath), Entropy, DataProtectionScope.CurrentUser);
    }

    private static byte[] ReadEnvelope() =>
        ExportEnvelope() ?? throw new InvalidOperationException("O cofre ainda não tem senha mestra.");

    private static byte[] Wrap(byte[] key, string password, int iterations)
    {
        var envelope = new byte[EnvelopeSize];
        Magic.CopyTo(envelope, 0);
        envelope[4] = EnvelopeVersion;
        BinaryPrimitives.WriteInt32LittleEndian(envelope.AsSpan(5, 4), iterations);
        var salt = envelope.AsSpan(9, SaltSize);
        var nonce = envelope.AsSpan(9 + SaltSize, NonceSize);
        RandomNumberGenerator.Fill(salt);
        RandomNumberGenerator.Fill(nonce);

        var kek = DeriveKey(password, salt, iterations);
        try
        {
            using var aes = new AesGcm(kek, TagSize);
            aes.Encrypt(
                nonce,
                key,
                envelope.AsSpan(HeaderSize + TagSize, KeySize),
                envelope.AsSpan(HeaderSize, TagSize),
                envelope.AsSpan(0, HeaderSize));
            return envelope;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    private static byte[]? TryUnwrap(byte[] envelope, string password)
    {
        if (envelope.Length != EnvelopeSize ||
            !envelope.AsSpan(0, 4).SequenceEqual(Magic) ||
            envelope[4] != EnvelopeVersion)
        {
            return null;
        }

        var iterations = BinaryPrimitives.ReadInt32LittleEndian(envelope.AsSpan(5, 4));
        if (iterations is < MinIterations or > MaxIterations)
        {
            return null;
        }

        var kek = DeriveKey(password, envelope.AsSpan(9, SaltSize), iterations);
        var key = new byte[KeySize];
        try
        {
            using var aes = new AesGcm(kek, TagSize);
            aes.Decrypt(
                envelope.AsSpan(9 + SaltSize, NonceSize),
                envelope.AsSpan(HeaderSize + TagSize, KeySize),
                envelope.AsSpan(HeaderSize, TagSize),
                key,
                envelope.AsSpan(0, HeaderSize));
            return key;
        }
        catch (AuthenticationTagMismatchException)
        {
            CryptographicOperations.ZeroMemory(key);
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }
    }
}
