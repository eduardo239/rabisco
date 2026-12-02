using System.Security.Cryptography;
using System.Text;

namespace Rabisco.Services;

/// <summary>
/// Criptografia das senhas do cofre.
/// <list type="bullet">
/// <item>Cada senha é cifrada com AES-256-GCM (nonce aleatório novo por senha; o id da credencial entra como
/// dado associado, então um texto cifrado não pode ser trocado de uma credencial para outra).</item>
/// <item>A chave AES vem de <see cref="VaultKey"/>: só existe em memória com o cofre desbloqueado pela senha mestra.</item>
/// </list>
/// </summary>
public static class SecretProtector
{
    private const byte FormatVersion = 1;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <summary>Formato: versão (1) | nonce (12) | tag (16) | texto cifrado.</summary>
    /// <exception cref="VaultLockedException">Cofre bloqueado.</exception>
    public static byte[] Encrypt(string plaintext, string associatedData)
    {
        var key = VaultKey.UseKey();
        var plain = Encoding.UTF8.GetBytes(plaintext);
        try
        {
            var blob = new byte[1 + NonceSize + TagSize + plain.Length];
            blob[0] = FormatVersion;
            var nonce = blob.AsSpan(1, NonceSize);
            var tag = blob.AsSpan(1 + NonceSize, TagSize);
            var cipher = blob.AsSpan(1 + NonceSize + TagSize);

            RandomNumberGenerator.Fill(nonce);
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plain, cipher, tag, Encoding.UTF8.GetBytes(associatedData));
            return blob;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <exception cref="VaultLockedException">Cofre bloqueado.</exception>
    /// <exception cref="CryptographicException">Dados adulterados ou de outra chave.</exception>
    public static string Decrypt(byte[] blob, string associatedData)
    {
        if (blob.Length < 1 + NonceSize + TagSize || blob[0] != FormatVersion)
        {
            throw new CryptographicException("Formato de senha desconhecido.");
        }

        var key = VaultKey.UseKey();
        var plain = new byte[blob.Length - 1 - NonceSize - TagSize];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(
                blob.AsSpan(1, NonceSize),
                blob.AsSpan(1 + NonceSize + TagSize),
                blob.AsSpan(1 + NonceSize, TagSize),
                plain,
                Encoding.UTF8.GetBytes(associatedData));
            return Encoding.UTF8.GetString(plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(plain);
        }
    }
}
