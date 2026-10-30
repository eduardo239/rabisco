using System.Security.Cryptography;
using System.Text;

namespace Rabisco.Services;

/// <summary>
/// Criptografia das senhas do cofre.
/// <list type="bullet">
/// <item>Cada senha é cifrada com AES-256-GCM (nonce aleatório novo por senha; o id da credencial entra como
/// dado associado, então um texto cifrado não pode ser trocado de uma credencial para outra).</item>
/// <item>A chave AES é aleatória e fica em <c>vault.key</c>, protegida pelo DPAPI do Windows (escopo do usuário
/// atual + entropia do app). Só a conta do Windows que a criou, neste computador, consegue abri-la.</item>
/// <item>O arquivo da chave e o banco ficam em %LOCALAPPDATA%\Rabisco, fora da pasta do projeto e da pasta
/// <c>publish</c>: nada disso vai para o git nem acompanha o app se ele for copiado para outro PC.</item>
/// </list>
/// </summary>
public static class SecretProtector
{
    private const byte FormatVersion = 1;
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private static readonly byte[] Entropy = "Rabisco.Vault.v1"u8.ToArray();

    private static readonly string KeyPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Rabisco",
        "vault.key");

    /// <summary>Formato: versão (1) | nonce (12) | tag (16) | texto cifrado.</summary>
    public static byte[] Encrypt(string plaintext, string associatedData)
    {
        var key = LoadKey(createIfMissing: true)!;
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

    /// <exception cref="CryptographicException">Chave ausente/de outro usuário ou dados adulterados.</exception>
    public static string Decrypt(byte[] blob, string associatedData)
    {
        if (blob.Length < 1 + NonceSize + TagSize || blob[0] != FormatVersion)
        {
            throw new CryptographicException("Formato de senha desconhecido.");
        }

        var key = LoadKey(createIfMissing: false)
            ?? throw new CryptographicException("A chave do cofre não existe neste computador.");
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

    // Uma chave nova só nasce ao guardar uma senha; ao ler, chave ausente é erro (nunca se recria em silêncio).
    private static byte[]? LoadKey(bool createIfMissing)
    {
        if (File.Exists(KeyPath))
        {
            return ProtectedData.Unprotect(File.ReadAllBytes(KeyPath), Entropy, DataProtectionScope.CurrentUser);
        }

        if (!createIfMissing)
        {
            return null;
        }

        var key = RandomNumberGenerator.GetBytes(KeySize);
        var protectedKey = ProtectedData.Protect(key, Entropy, DataProtectionScope.CurrentUser);

        Directory.CreateDirectory(Path.GetDirectoryName(KeyPath)!);
        var temp = KeyPath + ".tmp";
        File.WriteAllBytes(temp, protectedKey);
        File.Move(temp, KeyPath, overwrite: true);
        return key;
    }
}
