using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Rabisco.Services;

namespace Rabisco.Models;

public sealed class Note : INotifyPropertyChanged
{
    private const int PreviewMaxLength = 280;

    private string _content = string.Empty;
    private NoteColor _color = NoteColor.Yellow;
    private DateTimeOffset _updatedAt;
    private string? _cachedPreview;
    private string? _cachedFirstLine;

    public event PropertyChangedEventHandler? PropertyChanged;

    // Sem `required`/`init`: o gerador de XAML (XamlTypeInfo.g.cs) cria Note por
    // reflexão-like activators e não suporta esses modificadores (CS9035/CS8852).
    public string Id { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public string Content
    {
        get => _content;
        set
        {
            if (SetField(ref _content, value))
            {
                _cachedPreview = null;
                _cachedFirstLine = null;
                OnPropertyChanged(nameof(Preview));
                OnPropertyChanged(nameof(FirstLine));
            }
        }
    }

    public NoteColor Color
    {
        get => _color;
        set => SetField(ref _color, value);
    }

    public DateTimeOffset UpdatedAt
    {
        get => _updatedAt;
        set
        {
            if (SetField(ref _updatedAt, value))
            {
                OnPropertyChanged(nameof(UpdatedLabel));
            }
        }
    }

    public NoteKind Kind { get; set; }

    public bool IsCalendar => Kind == NoteKind.Calendar;

    // Ícone do tipo na lista de notas (notas de texto não mostram nenhum).
    public bool HasKindIcon => Kind != NoteKind.Text;

    public string KindGlyph => Kind switch
    {
        NoteKind.Checklist => "",
        NoteKind.Vault => "",
        NoteKind.Calculator => "",
        NoteKind.Image => "",
        NoteKind.Timer => "",
        NoteKind.Clock => "",
        NoteKind.Counter => "",
        _ => "",
    };

    // Dia (yyyy-MM-dd) em que os lembretes deste calendário foram verificados pela última vez.
    public string? NotifiedOn { get; set; }

    public bool IsOpen { get; set; }

    public bool IsPinned { get; set; }

    // Posição e tamanho da janela em pixels físicos. X/Y nulos = o Windows escolhe a posição.
    public int? X { get; set; }
    public int? Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    // Relógio, contador e timer não têm texto, mas não são "vazios": não podem ser descartados ao fechar.
    public bool IsEmpty => Kind is not (NoteKind.Clock or NoteKind.Counter or NoteKind.Timer) && string.IsNullOrWhiteSpace(_content);

    private bool IsRunningTimer =>
        Kind == NoteKind.Timer &&
        _content.Contains("\"EndsAt\":", StringComparison.Ordinal) &&
        !_content.Contains("\"EndsAt\":null", StringComparison.Ordinal);

    public string Preview => IsRunningTimer ? ComputePreview() : (_cachedPreview ??= ComputePreview());

    // Lista compacta: só a primeira linha do resumo.
    public string FirstLine => IsRunningTimer ? ComputeFirstLine() : (_cachedFirstLine ??= ComputeFirstLine());

    private string ComputeFirstLine()
    {
        var preview = Preview;
        var end = preview.IndexOf('\n');
        return (end < 0 ? preview : preview[..end]).Trim();
    }

    private string ComputePreview()
    {
        if (Kind == NoteKind.Calendar)
        {
            return CalendarPreview();
        }

        if (Kind == NoteKind.Checklist)
        {
            return ChecklistPreview();
        }

        if (Kind == NoteKind.Vault)
        {
            return VaultPreview();
        }

        if (Kind == NoteKind.Calculator)
        {
            return CalculatorPreview();
        }

        switch (Kind)
        {
            case NoteKind.Image:
                var image = ImageCardData.Parse(_content);
                return image.Name.Length > 0 ? image.Name : image.File.Length == 0 ? "Sem imagem" : "Imagem";
            case NoteKind.Clock:
                return "Relógio";
            case NoteKind.Counter:
                return long.TryParse(_content, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)
                    ? $"Contador: {count.ToString("N0", CultureInfo.CurrentCulture)}"
                    : "Contador: 0";
            case NoteKind.Timer:
                return TimerPreview();
        }

        // O editor do WinUI usa '\r' como quebra de linha.
        var text = _content;
        if (text.Contains("\r\n", StringComparison.Ordinal))
        {
            text = text.Replace("\r\n", "\n");
        }

        if (text.Contains('\r'))
        {
            text = text.Replace('\r', '\n');
        }

        text = text.Trim();
        if (text.Length == 0)
        {
            return "Nota vazia";
        }

        return text.Length > PreviewMaxLength ? text[..PreviewMaxLength] + "…" : text;
    }

    public string UpdatedLabel
    {
        get
        {
            var local = _updatedAt.ToLocalTime();
            var culture = CultureInfo.CurrentCulture;
            return local.Date == DateTime.Today
                ? local.ToString("t", culture)
                : local.ToString("d MMM", culture);
        }
    }

    // Só nomes de apps/sites; nunca usuários nem senhas.
    private string VaultPreview()
    {
        var entries = VaultEntries.Parse(_content);
        if (entries.Count == 0)
        {
            return "Cofre vazio";
        }

        var header = entries.Count == 1 ? "1 senha guardada" : $"{entries.Count} senhas guardadas";
        return string.Join('\n', entries.Take(3).Select(e => e.Site).Prepend(header));
    }

    // Progresso e os primeiros itens pendentes.
    private string TimerPreview()
    {
        var state = TimerState.Parse(_content);
        if (state.Finished)
        {
            return "Timer: tempo esgotado";
        }

        var remaining = TimerState.Format(state.RemainingAt(DateTimeOffset.UtcNow));
        return state.IsRunning ? $"Timer em andamento: {remaining}" : $"Timer: {remaining}";
    }

    private string CalculatorPreview()
    {
        var expression = _content.Trim();
        if (expression.Length == 0)
        {
            return "Calculadora vazia";
        }

        var result = ExpressionEvaluator.Evaluate(expression);
        return result.Value is double value ? $"{expression} = {ExpressionEvaluator.Format(value)}" : expression;
    }

    private string ChecklistPreview()
    {
        var items = ChecklistItems.Parse(_content);
        if (items.Count == 0)
        {
            return "Lista vazia";
        }

        var done = items.Count(i => i.Done);
        var pending = items.Where(i => !i.Done).Take(3).Select(i => $"☐ {i.Text}");
        var header = $"{done} de {items.Count} concluídos";
        return string.Join('\n', pending.Prepend(header));
    }

    // Próximas datas marcadas, uma por linha.
    private string CalendarPreview()
    {
        var events = CalendarEvents.Parse(_content);
        var today = DateOnly.FromDateTime(DateTime.Today);
        var upcoming = events.Where(e => e.Date >= today).OrderBy(e => e.Date).Take(4).ToList();
        if (upcoming.Count == 0)
        {
            return events.Count == 0 ? "Calendário vazio" : "Nenhum evento futuro";
        }

        var culture = CultureInfo.CurrentCulture;
        return string.Join('\n', upcoming.Select(e => $"{e.Date.ToString("d MMM", culture)}  {e.Title}"));
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged(string? propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
