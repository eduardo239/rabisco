using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Rabisco.Data;

namespace Rabisco.Services;

public enum RestoreResult
{
    Ok,
    WrongPassword,
    InvalidFile,
    NewerVersion,
}

/// <summary>
/// Backup completo (notas, cofre, configurações e imagens) em um único arquivo <see cref="Extension"/>,
/// cifrado com a senha mestra: pode ir para um pen drive ou nuvem sem expor nada.
/// <list type="bullet">
/// <item>Conteúdo: um zip com o banco, o envelope da chave do cofre (ver <see cref="VaultKey"/>), o settings.json e as imagens.</item>
/// <item>O zip inteiro é cifrado com AES-256-GCM; a chave vem da senha mestra por PBKDF2-SHA256 com sal próprio.</item>
/// <item>Formato: "RBSCBAK1" (8) | iterações (4) | sal (16) | nonce (12) | tag (16) | zip cifrado.
/// O cabeçalho entra como dado associado, então alterá-lo invalida o arquivo.</item>
/// <item>A restauração é preparada em <c>restore-pending</c> e aplicada na próxima abertura do app, antes de o banco
/// ser aberto (<see cref="ApplyPendingRestore"/>). Os dados que estavam no PC vão para <c>antes-da-restauracao-*</c>.</item>
/// </list>
/// </summary>
public static class BackupService
{
    public const string Extension = ".rabisco";

    private const int FormatVersion = 1;
    private static readonly byte[] Magic = "RBSCBAK1"u8.ToArray();
    private const int HeaderSize = 8 + 4 + VaultKey.SaltSize + VaultKey.NonceSize;
    private const int TagSize = VaultKey.TagSize;

    private const string ManifestEntry = "manifest.json";
    private const string DatabaseEntry = "rabisco.db";
    private const string KeyEntry = "vault.key";
    private const string SettingsEntry = "settings.json";
    private const string ImagesPrefix = "images/";
    private const string ReadyMarker = ".ready";

    private static string PendingFolder => Path.Combine(AppPaths.DataFolder, "restore-pending");

    internal sealed record Manifest(int Format, string CreatedAt, int SchemaVersion);

    /// <summary>Gera o backup em <paramref name="destinationPath"/>. Chamar com a senha mestra já conferida.</summary>
    /// <param name="snapshotDatabase">Grava uma cópia consistente do banco no caminho recebido.</param>
    public static Task CreateAsync(Action<string> snapshotDatabase, string destinationPath, string password) =>
        Task.Run(() =>
        {
            var envelope = VaultKey.ExportEnvelope()
                ?? throw new InvalidOperationException("Crie a senha mestra antes de fazer backup.");

            using var buffer = BuildArchive(snapshotDatabase, envelope);
            var segment = buffer.TryGetBuffer(out var seg) ? seg : new ArraySegment<byte>(buffer.ToArray());
            var temp = destinationPath + ".tmp";
            try
            {
                var blob = Encrypt(segment.AsSpan(), password);
                File.WriteAllBytes(temp, blob);
                File.Move(temp, destinationPath, overwrite: true);
            }
            catch
            {
                // Não deixa um arquivo pela metade ao lado do destino (disco cheio, pen drive removido...).
                TryDeleteFile(temp);
                throw;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(segment.AsSpan());
            }
        });

    /// <summary>Confere e prepara a restauração; ela é aplicada quando o app abrir de novo.</summary>
    public static Task<RestoreResult> StageRestoreAsync(string backupPath, string password) =>
        Task.Run(() =>
        {
            var plain = Decrypt(File.ReadAllBytes(backupPath), password, out var result);
            if (plain is null)
            {
                return result;
            }

            try
            {
                return Stage(plain, password);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        });

    /// <summary>
    /// Troca os dados atuais pelos do backup preparado. Roda no início do app, antes de qualquer acesso ao banco,
    /// à chave ou às configurações.
    /// </summary>
    public static void ApplyPendingRestore()
    {
        var pending = PendingFolder;
        if (!Directory.Exists(pending))
        {
            return;
        }

        try
        {
            // Preparação interrompida no meio: descarta.
            if (!File.Exists(Path.Combine(pending, ReadyMarker)))
            {
                Directory.Delete(pending, recursive: true);
                return;
            }

            var data = AppPaths.DataFolder;
            var previous = Path.Combine(data, "antes-da-restauracao-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
            Directory.CreateDirectory(previous);

            // Cada item só sai do lugar se o backup tiver o substituto ainda pendente. Assim, se a troca for
            // interrompida no meio, a próxima abertura continua de onde parou em vez de afastar o que já foi
            // restaurado (o que deixaria o app sem banco ou sem a chave do cofre).
            if (File.Exists(Path.Combine(pending, DatabaseEntry)))
            {
                foreach (var name in new[] { DatabaseEntry, DatabaseEntry + "-wal", DatabaseEntry + "-shm" })
                {
                    MoveIfExists(Path.Combine(data, name), Path.Combine(previous, name));
                }

                File.Move(Path.Combine(pending, DatabaseEntry), Path.Combine(data, DatabaseEntry));
            }

            foreach (var name in new[] { KeyEntry, SettingsEntry })
            {
                if (File.Exists(Path.Combine(pending, name)))
                {
                    MoveIfExists(Path.Combine(data, name), Path.Combine(previous, name));
                    File.Move(Path.Combine(pending, name), Path.Combine(data, name));
                }
            }

            if (Directory.Exists(Path.Combine(pending, "images")))
            {
                MoveDirectoryIfExists(Path.Combine(data, "images"), Path.Combine(previous, "images"));
                Directory.Move(Path.Combine(pending, "images"), Path.Combine(data, "images"));
            }

            Directory.Delete(pending, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Fica para a próxima abertura; o app sobe com o que houver.
        }
    }

    // ---- Montagem do backup ----

    private static MemoryStream BuildArchive(Action<string> snapshotDatabase, byte[] envelope)
    {
        Directory.CreateDirectory(AppPaths.DataFolder);
        var snapshot = Path.Combine(AppPaths.DataFolder, "backup-snapshot.tmp");
        DeleteDatabaseFiles(snapshot);

        try
        {
            snapshotDatabase(snapshot);

            var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                var manifest = new Manifest(
                    FormatVersion,
                    DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
                    NoteRepository.SchemaVersion);
                AddBytes(zip, ManifestEntry, JsonSerializer.SerializeToUtf8Bytes(manifest, AppJsonContext.Default.Manifest));
                zip.CreateEntryFromFile(snapshot, DatabaseEntry, CompressionLevel.Optimal);
                AddBytes(zip, KeyEntry, envelope);

                var settings = Path.Combine(AppPaths.DataFolder, SettingsEntry);
                if (File.Exists(settings))
                {
                    zip.CreateEntryFromFile(settings, SettingsEntry, CompressionLevel.Optimal);
                }

                var images = Path.Combine(AppPaths.DataFolder, "images");
                if (Directory.Exists(images))
                {
                    foreach (var file in Directory.EnumerateFiles(images))
                    {
                        // Imagens já são comprimidas: não vale gastar tempo de novo.
                        zip.CreateEntryFromFile(file, ImagesPrefix + Path.GetFileName(file), CompressionLevel.NoCompression);
                    }
                }
            }

            return buffer;
        }
        finally
        {
            DeleteDatabaseFiles(snapshot);
        }
    }

    private static byte[] Encrypt(ReadOnlySpan<byte> plain, string password)
    {
        var blob = new byte[HeaderSize + TagSize + plain.Length];
        Magic.CopyTo(blob, 0);
        BinaryPrimitives.WriteInt32LittleEndian(blob.AsSpan(8, 4), VaultKey.Iterations);
        var salt = blob.AsSpan(12, VaultKey.SaltSize);
        var nonce = blob.AsSpan(12 + VaultKey.SaltSize, VaultKey.NonceSize);
        RandomNumberGenerator.Fill(salt);
        RandomNumberGenerator.Fill(nonce);

        var key = VaultKey.DeriveKey(password, salt, VaultKey.Iterations);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plain, blob.AsSpan(HeaderSize + TagSize), blob.AsSpan(HeaderSize, TagSize), blob.AsSpan(0, HeaderSize));
            return blob;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    // ---- Restauração ----

    private static byte[]? Decrypt(byte[] blob, string password, out RestoreResult result)
    {
        result = RestoreResult.InvalidFile;
        if (blob.Length < HeaderSize + TagSize || !blob.AsSpan(0, 8).SequenceEqual(Magic))
        {
            return null;
        }

        var iterations = BinaryPrimitives.ReadInt32LittleEndian(blob.AsSpan(8, 4));
        if (iterations is < VaultKey.MinIterations or > VaultKey.MaxIterations)
        {
            return null;
        }

        var key = VaultKey.DeriveKey(password, blob.AsSpan(12, VaultKey.SaltSize), iterations);
        var plain = new byte[blob.Length - HeaderSize - TagSize];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(
                blob.AsSpan(12 + VaultKey.SaltSize, VaultKey.NonceSize),
                blob.AsSpan(HeaderSize + TagSize),
                blob.AsSpan(HeaderSize, TagSize),
                plain,
                blob.AsSpan(0, HeaderSize));
            result = RestoreResult.Ok;
            return plain;
        }
        catch (AuthenticationTagMismatchException)
        {
            // Senha errada ou arquivo corrompido: o GCM não distingue.
            result = RestoreResult.WrongPassword;
            return null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static RestoreResult Stage(byte[] plain, string password)
    {
        var pending = PendingFolder;
        if (Directory.Exists(pending))
        {
            Directory.Delete(pending, recursive: true);
        }

        Directory.CreateDirectory(pending);
        var ok = false;
        try
        {
            using var zip = new ZipArchive(new MemoryStream(plain, writable: false), ZipArchiveMode.Read);

            var manifest = ReadManifest(zip);
            if (manifest is null || manifest.Format != FormatVersion)
            {
                return RestoreResult.InvalidFile;
            }

            if (manifest.SchemaVersion > NoteRepository.SchemaVersion)
            {
                return RestoreResult.NewerVersion;
            }

            if (zip.GetEntry(DatabaseEntry) is not { } database || zip.GetEntry(KeyEntry) is not { } keyEntry)
            {
                return RestoreResult.InvalidFile;
            }

            var databasePath = Path.Combine(pending, DatabaseEntry);
            database.ExtractToFile(databasePath);
            if (!IsValidDatabase(databasePath))
            {
                return RestoreResult.InvalidFile;
            }

            var envelope = ReadAll(keyEntry);
            if (!VaultKey.EnvelopeOpens(envelope, password))
            {
                return RestoreResult.InvalidFile;
            }

            // A chave volta a ser presa ao Windows, agora na conta deste PC.
            VaultKey.WriteProtected(Path.Combine(pending, KeyEntry), envelope);

            zip.GetEntry(SettingsEntry)?.ExtractToFile(Path.Combine(pending, SettingsEntry));

            var images = Path.Combine(pending, "images");
            Directory.CreateDirectory(images);
            foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith(ImagesPrefix, StringComparison.Ordinal)))
            {
                // Só o nome do arquivo: um caminho com ".." no zip não escapa da pasta. E só imagens: um backup
                // adulterado não consegue plantar um .exe, .lnk etc. na pasta de dados.
                var name = Path.GetFileName(entry.FullName);
                if (name.Length > 0 &&
                    ImageStore.Extensions.Contains(Path.GetExtension(name).ToLowerInvariant()))
                {
                    entry.ExtractToFile(Path.Combine(images, name), overwrite: true);
                }
            }

            File.WriteAllText(Path.Combine(pending, ReadyMarker), manifest.CreatedAt);
            ok = true;
            return RestoreResult.Ok;
        }
        catch (InvalidDataException)
        {
            return RestoreResult.InvalidFile;
        }
        finally
        {
            if (!ok)
            {
                try
                {
                    Directory.Delete(pending, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Sem o marcador .ready, a pasta é descartada na próxima abertura.
                }
            }
        }
    }

    private static Manifest? ReadManifest(ZipArchive zip)
    {
        if (zip.GetEntry(ManifestEntry) is not { } entry)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize(ReadAll(entry), AppJsonContext.Default.Manifest);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool IsValidDatabase(string path)
    {
        try
        {
            using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false,
            }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();

            // Banco corrompido não deve substituir o atual.
            command.CommandText = "PRAGMA quick_check;";
            if (command.ExecuteScalar() as string != "ok")
            {
                return false;
            }

            command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name = 'notes';";
            if (Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
            {
                return false;
            }

            // O Rabisco não cria gatilhos nem views. Um banco adulterado com eles poderia rodar SQL escondido a cada
            // nota salva (por exemplo, copiar as senhas cifradas para outra tabela): recusa.
            command.CommandText = "SELECT count(*) FROM sqlite_master WHERE type IN ('trigger', 'view');";
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 0;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    private static byte[] ReadAll(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static void AddBytes(ZipArchive zip, string name, byte[] bytes)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        stream.Write(bytes);
    }

    private static void DeleteDatabaseFiles(string path)
    {
        foreach (var file in new[] { path, path + "-wal", path + "-shm", path + "-journal" })
        {
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Melhor esforço.
        }
    }

    private static void MoveIfExists(string source, string destination)
    {
        if (File.Exists(source))
        {
            File.Move(source, destination, overwrite: true);
        }
    }

    private static void MoveDirectoryIfExists(string source, string destination)
    {
        if (Directory.Exists(source))
        {
            Directory.Move(source, destination);
        }
    }
}
