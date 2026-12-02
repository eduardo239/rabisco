using System.Globalization;
using Microsoft.Data.Sqlite;
using Rabisco.Models;

namespace Rabisco.Data;

public sealed class NoteRepository : IDisposable
{
    /// <summary>Versão do esquema que este app sabe ler (um backup de versão maior é recusado).</summary>
    public const int SchemaVersion = 3;

    private readonly string _connectionString;
    private SqliteConnection? _connection;

    public NoteRepository(string databasePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
        }.ToString();
    }

    public static string DefaultDatabasePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Rabisco",
        "rabisco.db");

    public void Initialize()
    {
        var connection = GetConnection();
        using var command = connection.CreateCommand();

        command.CommandText = "PRAGMA user_version;";
        var version = Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);

        if (version < 1)
        {
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS notes (
                    id          TEXT PRIMARY KEY,
                    content     TEXT    NOT NULL DEFAULT '',
                    color       TEXT    NOT NULL DEFAULT 'Yellow',
                    x           INTEGER NULL,
                    y           INTEGER NULL,
                    width       INTEGER NOT NULL DEFAULT 0,
                    height      INTEGER NOT NULL DEFAULT 0,
                    is_open     INTEGER NOT NULL DEFAULT 1,
                    is_pinned   INTEGER NOT NULL DEFAULT 0,
                    created_at  TEXT    NOT NULL,
                    updated_at  TEXT    NOT NULL
                );
                """;
            command.ExecuteNonQuery();
        }

        if (version < 2)
        {
            // Cartões de calendário: tipo da nota e último dia em que os lembretes foram verificados.
            command.CommandText = """
                ALTER TABLE notes ADD COLUMN kind       TEXT NOT NULL DEFAULT 'Text';
                ALTER TABLE notes ADD COLUMN notified_on TEXT NULL;
                PRAGMA user_version = 2;
                """;
            command.ExecuteNonQuery();
        }

        if (version < 3)
        {
            // Senhas do cofre: só o texto cifrado (ver SecretProtector), uma linha por credencial.
            command.CommandText = $"""
                CREATE TABLE IF NOT EXISTS vault_secrets (
                    entry_id TEXT PRIMARY KEY,
                    data     BLOB NOT NULL
                );
                PRAGMA user_version = {SchemaVersion};
                """;
            command.ExecuteNonQuery();
        }

        command.CommandText = "PRAGMA journal_mode = WAL;";
        command.ExecuteNonQuery();
    }

    public List<Note> GetAll()
    {
        var connection = GetConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, content, color, x, y, width, height, is_open, is_pinned, created_at, updated_at, kind, notified_on
            FROM notes
            ORDER BY updated_at DESC;
            """;

        var notes = new List<Note>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            notes.Add(new Note
            {
                Id = reader.GetString(0),
                Content = reader.GetString(1),
                Color = Enum.TryParse<NoteColor>(reader.GetString(2), out var color) ? color : NoteColor.Yellow,
                X = reader.IsDBNull(3) ? null : reader.GetInt32(3),
                Y = reader.IsDBNull(4) ? null : reader.GetInt32(4),
                Width = reader.GetInt32(5),
                Height = reader.GetInt32(6),
                IsOpen = reader.GetBoolean(7),
                IsPinned = reader.GetBoolean(8),
                CreatedAt = ParseDate(reader.GetString(9)),
                UpdatedAt = ParseDate(reader.GetString(10)),
                Kind = Enum.TryParse<NoteKind>(reader.GetString(11), out var kind) ? kind : NoteKind.Text,
                NotifiedOn = reader.IsDBNull(12) ? null : reader.GetString(12),
            });
        }

        return notes;
    }

    public void Upsert(Note note)
    {
        var connection = GetConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO notes (id, content, color, x, y, width, height, is_open, is_pinned, created_at, updated_at, kind, notified_on)
            VALUES ($id, $content, $color, $x, $y, $width, $height, $isOpen, $isPinned, $createdAt, $updatedAt, $kind, $notifiedOn)
            ON CONFLICT(id) DO UPDATE SET
                content    = excluded.content,
                color      = excluded.color,
                x          = excluded.x,
                y          = excluded.y,
                width      = excluded.width,
                height     = excluded.height,
                is_open    = excluded.is_open,
                is_pinned  = excluded.is_pinned,
                updated_at = excluded.updated_at,
                notified_on = excluded.notified_on;
            """;
        command.Parameters.AddWithValue("$id", note.Id);
        command.Parameters.AddWithValue("$content", note.Content);
        command.Parameters.AddWithValue("$color", note.Color.ToString());
        command.Parameters.AddWithValue("$x", (object?)note.X ?? DBNull.Value);
        command.Parameters.AddWithValue("$y", (object?)note.Y ?? DBNull.Value);
        command.Parameters.AddWithValue("$width", note.Width);
        command.Parameters.AddWithValue("$height", note.Height);
        command.Parameters.AddWithValue("$isOpen", note.IsOpen);
        command.Parameters.AddWithValue("$isPinned", note.IsPinned);
        command.Parameters.AddWithValue("$createdAt", FormatDate(note.CreatedAt));
        command.Parameters.AddWithValue("$updatedAt", FormatDate(note.UpdatedAt));
        command.Parameters.AddWithValue("$kind", note.Kind.ToString());
        command.Parameters.AddWithValue("$notifiedOn", (object?)note.NotifiedOn ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    /// <summary>Atualiza apenas posição, tamanho e estado da janela sem regravar o conteúdo.</summary>
    public void UpdateLayout(Note note)
    {
        var connection = GetConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE notes SET
                x           = $x,
                y           = $y,
                width       = $width,
                height      = $height,
                is_open     = $isOpen,
                is_pinned   = $isPinned,
                notified_on = $notifiedOn
            WHERE id = $id;
            """;
        command.Parameters.AddWithValue("$id", note.Id);
        command.Parameters.AddWithValue("$x", (object?)note.X ?? DBNull.Value);
        command.Parameters.AddWithValue("$y", (object?)note.Y ?? DBNull.Value);
        command.Parameters.AddWithValue("$width", note.Width);
        command.Parameters.AddWithValue("$height", note.Height);
        command.Parameters.AddWithValue("$isOpen", note.IsOpen);
        command.Parameters.AddWithValue("$isPinned", note.IsPinned);
        command.Parameters.AddWithValue("$notifiedOn", (object?)note.NotifiedOn ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    public void Delete(string id)
    {
        var connection = GetConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM notes WHERE id = $id;";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
    }

    public void SaveSecret(string entryId, byte[] data)
    {
        var connection = GetConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO vault_secrets (entry_id, data) VALUES ($id, $data)
            ON CONFLICT(entry_id) DO UPDATE SET data = excluded.data;
            """;
        command.Parameters.AddWithValue("$id", entryId);
        command.Parameters.AddWithValue("$data", data);
        command.ExecuteNonQuery();
    }

    public byte[]? GetSecret(string entryId)
    {
        var connection = GetConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT data FROM vault_secrets WHERE entry_id = $id;";
        command.Parameters.AddWithValue("$id", entryId);
        return command.ExecuteScalar() as byte[];
    }

    public void DeleteSecret(string entryId)
    {
        var connection = GetConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM vault_secrets WHERE entry_id = $id;";
        command.Parameters.AddWithValue("$id", entryId);
        command.ExecuteNonQuery();
    }

    /// <summary>Cópia consistente do banco (inclui o que ainda está no WAL) em um arquivo novo.</summary>
    public void BackupTo(string destinationPath)
    {
        using var source = new SqliteConnection(_connectionString);
        source.Open();
        using var destination = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = destinationPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        }.ToString());
        destination.Open();
        source.BackupDatabase(destination);
    }

    public void Dispose()
    {
        _connection?.Dispose();
        _connection = null;
    }

    // Mantém uma conexão aberta para evitar reabrir e reconfigurar PRAGMAs a cada salvamento automático.
    private SqliteConnection GetConnection()
    {
        if (_connection is not null)
        {
            return _connection;
        }

        var connection = new SqliteConnection(_connectionString);
        connection.Open();

        // Páginas apagadas são sobrescritas com zeros: uma senha removida não sobra no arquivo.
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA secure_delete = ON; PRAGMA synchronous = NORMAL;";
        command.ExecuteNonQuery();

        _connection = connection;
        return connection;
    }

    // Sempre em UTC, para que a ordenação por texto no SQLite seja cronológica.
    private static string FormatDate(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    // Uma data ilegível (banco editado à mão ou restaurado de fora) não pode impedir o app de abrir.
    private static DateTimeOffset ParseDate(string value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : DateTimeOffset.UnixEpoch;
}
