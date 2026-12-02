using System.Globalization;
using System.Text.Json;

namespace Rabisco.Services;

/// <summary>
/// Estado de um cartão de timer, guardado como JSON no conteúdo da nota. Rodando, vale o instante em que
/// termina (<see cref="EndsAt"/>), então o timer segue contando com o cartão fechado ou o app reiniciado.
/// </summary>
public sealed record TimerState(int DurationSeconds, double RemainingSeconds, DateTimeOffset? EndsAt, bool Finished)
{
    public const int DefaultSeconds = 5 * 60;
    public const int MaxSeconds = 99 * 3600 + 59 * 60 + 59;

    public static TimerState Default { get; } = new(DefaultSeconds, DefaultSeconds, null, false);

    public bool IsRunning => EndsAt.HasValue;

    public static TimerState Parse(string content)
    {
        try
        {
            var state = JsonSerializer.Deserialize(content, AppJsonContext.Default.TimerState);
            return state is null ? Default : state with
            {
                DurationSeconds = Math.Clamp(state.DurationSeconds, 1, MaxSeconds),
                RemainingSeconds = Math.Clamp(state.RemainingSeconds, 0, MaxSeconds),
            };
        }
        catch (JsonException)
        {
            return Default;
        }
    }

    public string Serialize() => JsonSerializer.Serialize(this, AppJsonContext.Default.TimerState);

    /// <summary>Segundos que faltam agora (parado, o que sobrou quando foi pausado).</summary>
    public double RemainingAt(DateTimeOffset now) =>
        EndsAt is { } end ? Math.Clamp((end - now).TotalSeconds, 0, MaxSeconds) : RemainingSeconds;

    public TimerState Start(DateTimeOffset now)
    {
        var remaining = Finished || RemainingSeconds <= 0 ? DurationSeconds : RemainingSeconds;
        return new TimerState(DurationSeconds, remaining, now.AddSeconds(remaining), false);
    }

    public TimerState Pause(DateTimeOffset now) => this with { RemainingSeconds = RemainingAt(now), EndsAt = null };

    public TimerState Reset() => new(DurationSeconds, DurationSeconds, null, false);

    public TimerState WithDuration(int seconds)
    {
        seconds = Math.Clamp(seconds, 1, MaxSeconds);
        return new TimerState(seconds, seconds, null, false);
    }

    public TimerState Complete() => new(DurationSeconds, 0, null, true);

    /// <summary>"05:00" ou "1:05:00". Arredonda para cima: 0,4 s restantes ainda mostra 00:01.</summary>
    public static string Format(double seconds)
    {
        var total = (int)Math.Ceiling(Math.Max(seconds, 0));
        var hours = total / 3600;
        var minutes = total % 3600 / 60;
        var secs = total % 60;
        return hours > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{hours}:{minutes:00}:{secs:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{minutes:00}:{secs:00}");
    }
}
