using Microsoft.UI.Xaml;
using System.Collections.ObjectModel;
using Rabisco.Data;
using Rabisco.Models;

namespace Rabisco.Services;

/// <summary>
/// Fonte única das notas: mantém a coleção em memória, persiste no SQLite
/// e controla qual nota tem janela aberta.
/// </summary>
public sealed class NoteManager
{
    private const int CascadeOffset = 40;

    private readonly NoteRepository _repository;
    private readonly Dictionary<string, INoteWindow> _windows = new();
    private readonly HashSet<Note> _runningTimers = new();
    private readonly List<Note> _completedTimersBuffer = new();

    public NoteManager(NoteRepository repository)
    {
        _repository = repository;
    }

    /// <summary>Todas as notas, da editada mais recentemente para a mais antiga.</summary>
    public ObservableCollection<Note> Notes { get; } = new();

    public bool HasOpenNotes => _windows.Count > 0;

    /// <summary>
    /// Durante o encerramento (Sair, logoff, desligamento) as janelas fecham sem marcar
    /// as notas como fechadas, para que reabram na próxima execução.
    /// </summary>
    public bool IsShuttingDown { get; private set; }

    public event EventHandler? AllNotesClosed;

    /// <summary>Pedido de notificação do Windows (título, mensagem), por exemplo quando um timer termina.</summary>
    public event Action<string, string>? NotificationRequested;

    /// <summary>Disparado quando há eventos de calendário marcados para hoje que ainda não foram avisados.</summary>
    public event Action<IReadOnlyList<CalendarEvent>>? RemindersDue;

    public void Load()
    {
        foreach (var note in _repository.GetAll())
        {
            Notes.Add(note);
            TrackTimer(note);
        }
    }

    public void RestoreOpenNotes()
    {
        foreach (var note in Notes.Where(n => n.IsOpen).ToList())
        {
            Open(note);
        }
    }

    public Note Create(string content = "", Note? near = null, NoteKind kind = NoteKind.Text)
    {
        var now = DateTimeOffset.Now;
        var note = new Note
        {
            Id = Guid.NewGuid().ToString("N"),
            CreatedAt = now,
            UpdatedAt = now,
            Kind = kind,
            Content = content,
            Color = near?.Color ?? kind switch
            {
                NoteKind.Calendar => NoteColor.Blue,
                NoteKind.Checklist => NoteColor.Green,
                NoteKind.Vault => NoteColor.Purple,
                _ => NoteColor.Yellow,
            },
        };

        if (near is { X: int x, Y: int y })
        {
            note.X = x + CascadeOffset;
            note.Y = y + CascadeOffset;
            note.Width = near.Width;
            note.Height = near.Height;
        }

        Notes.Insert(0, note);
        Open(note);
        return note;
    }

    public void Open(Note note)
    {
        if (_windows.TryGetValue(note.Id, out var existing))
        {
            existing.BringToFront();
            return;
        }

        if (!note.IsOpen)
        {
            note.IsOpen = true;
            _repository.Upsert(note);
        }

        Window window = note.Kind switch
        {
            NoteKind.Calendar => new CalendarWindow(note, this),
            NoteKind.Vault => new VaultWindow(note, this),
            NoteKind.Checklist => new ChecklistWindow(note, this),
            NoteKind.Calculator => new CalculatorWindow(note, this),
            NoteKind.Image => new ImageWindow(note, this),
            NoteKind.Timer => new TimerWindow(note, this),
            NoteKind.Clock => new ClockWindow(note, this),
            NoteKind.Counter => new CounterWindow(note, this),
            _ => new NoteWindow(note, this),
        };

        _windows[note.Id] = (INoteWindow)window;
        window.Activate();
    }

    /// <summary>Avisa dos eventos de hoje de todos os calendários ainda não verificados no dia.</summary>
    public void CheckReminders()
    {
        var today = CalendarEvents.Key(DateOnly.FromDateTime(DateTime.Today));
        List<CalendarEvent>? due = null;

        for (var i = 0; i < Notes.Count; i++)
        {
            var note = Notes[i];
            if (!note.IsCalendar || note.NotifiedOn == today)
            {
                continue;
            }

            foreach (var ev in CalendarEvents.Parse(note.Content))
            {
                if (CalendarEvents.Key(ev.Date) == today)
                {
                    due ??= new List<CalendarEvent>();
                    due.Add(ev);
                }
            }

            note.NotifiedOn = today;
            SaveLayout(note);
        }

        if (due is { Count: > 0 })
        {
            RemindersDue?.Invoke(due);
        }
    }

    /// <summary>Finaliza os timers cujo tempo acabou e avisa. Vale para cartões abertos ou fechados.</summary>
    public void CheckTimers()
    {
        if (_runningTimers.Count == 0)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        _completedTimersBuffer.Clear();

        foreach (var note in _runningTimers)
        {
            var state = TimerState.Parse(note.Content);
            if (state.EndsAt is not { } end)
            {
                _completedTimersBuffer.Add(note);
                continue;
            }

            if (end > now)
            {
                continue;
            }

            note.Content = state.Complete().Serialize();
            _repository.Upsert(note);
            _completedTimersBuffer.Add(note);
            NotificationRequested?.Invoke("Timer finalizado", $"O timer de {TimerState.Format(state.DurationSeconds)} chegou ao fim.");
        }

        for (var i = 0; i < _completedTimersBuffer.Count; i++)
        {
            _runningTimers.Remove(_completedTimersBuffer[i]);
        }

        _completedTimersBuffer.Clear();
    }

    /// <summary>Evento recém-criado: se for para hoje, avisa na hora em vez de esperar o dia seguinte.</summary>
    public void NotifyAdded(Note note, CalendarEvent added)
    {
        if (added.Date != DateOnly.FromDateTime(DateTime.Today))
        {
            return;
        }

        if (note.NotifiedOn != CalendarEvents.Key(added.Date))
        {
            CheckReminders();
        }
        else
        {
            RemindersDue?.Invoke([added]);
        }
    }

    /// <summary>Salva uma alteração de conteúdo/cor e move a nota para o topo da lista.</summary>
    public void SaveContent(Note note)
    {
        var index = Notes.IndexOf(note);
        if (index < 0)
        {
            return;
        }

        TrackTimer(note);
        note.UpdatedAt = DateTimeOffset.Now;
        _repository.Upsert(note);
        if (index > 0)
        {
            Notes.Move(index, 0);
        }
    }

    /// <summary>Salva posição, tamanho ou fixação sem alterar a data de edição nem regravar o conteúdo.</summary>
    public void SaveLayout(Note note)
    {
        if (Notes.Contains(note))
        {
            _repository.UpdateLayout(note);
        }
    }

    private void TrackTimer(Note note)
    {
        if (note.Kind != NoteKind.Timer)
        {
            return;
        }

        if (TimerState.Parse(note.Content).IsRunning)
        {
            _runningTimers.Add(note);
        }
        else
        {
            _runningTimers.Remove(note);
        }
    }

    public void SaveSecret(string entryId, byte[] data) => _repository.SaveSecret(entryId, data);

    public byte[]? LoadSecret(string entryId) => _repository.GetSecret(entryId);

    public void DeleteSecret(string entryId) => _repository.DeleteSecret(entryId);

    public void Delete(Note note)
    {
        if (note.Kind == NoteKind.Image)
        {
            ImageStore.Delete(ImageCardData.Parse(note.Content).File);
        }

        if (note.Kind == NoteKind.Vault)
        {
            foreach (var entry in VaultEntries.Parse(note.Content))
            {
                _repository.DeleteSecret(entry.Id);
            }
        }

        _runningTimers.Remove(note);
        _repository.Delete(note.Id);
        Notes.Remove(note);

        if (_windows.TryGetValue(note.Id, out var window))
        {
            window.Close();
        }
    }

    /// <summary>Grava o que as janelas abertas ainda têm pendente (antes de um backup, por exemplo).</summary>
    public void FlushOpenWindows()
    {
        foreach (var window in _windows.Values.ToList())
        {
            window.FlushPendingChanges();
        }
    }

    public void BackupDatabase(string destinationPath) => _repository.BackupTo(destinationPath);

    public void BeginShutdown()
    {
        if (IsShuttingDown)
        {
            return;
        }

        foreach (var window in _windows.Values.ToList())
        {
            window.FlushPendingChanges();
        }

        IsShuttingDown = true;
    }

    /// <summary>Fecha todos os cards abertos (usado ao sair do app; depois de <see cref="BeginShutdown"/>).</summary>
    public void CloseAllWindows()
    {
        foreach (var window in _windows.Values.ToList())
        {
            window.Close();
        }
    }

    public void CancelShutdown() => IsShuttingDown = false;

    internal void OnWindowClosed(INoteWindow window)
    {
        var note = window.Note;
        _windows.Remove(note.Id);

        if (!IsShuttingDown && Notes.Contains(note))
        {
            if (note.IsEmpty)
            {
                // Nota fechada sem conteúdo não vale a pena guardar.
                _runningTimers.Remove(note);
                _repository.Delete(note.Id);
                Notes.Remove(note);
            }
            else
            {
                note.IsOpen = false;
                _repository.UpdateLayout(note);
            }
        }

        if (_windows.Count == 0 && !IsShuttingDown)
        {
            AllNotesClosed?.Invoke(this, EventArgs.Empty);
        }
    }
}
