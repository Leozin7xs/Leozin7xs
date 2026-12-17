using System.Text.Json;
using System.Text.Json.Serialization;
using WPSupportTools.Core.Logging;

namespace WPSupportTools.Core.Telemetry;

/// <summary>Como terminou a última procura por atualização neste computador.</summary>
public enum UpdateOutcome
{
    /// <summary>A versão instalada é a liberada para as unidades (ou mais nova).</summary>
    UpToDate,
    /// <summary>A versão nova já foi baixada e espera a janela do programa fechar.</summary>
    WaitingToClose,
    /// <summary>Ainda não há versão liberada para as unidades.</summary>
    NothingPublished,
    /// <summary>Há versão nova, mas não deu para instalar (sem internet, arquivo que não confere...).</summary>
    Failed,
    /// <summary>Esta compilação não tem a chave de atualização: nunca vai se atualizar sozinha.</summary>
    Disabled,
}

public sealed record UpdateCheck(UpdateOutcome Outcome, string? Detail = null);

/// <summary>
/// "Estou aqui, nesta versão": o serviço manda ao painel ao ligar o PC e uma vez por dia, para dar para ver se a
/// atualização automática chegou em todos. Sem dados pessoais nem nome do computador, como em <see cref="UsageEvent"/>.
/// </summary>
public sealed record ComputerSignal(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("enviado_em")] DateTimeOffset SentAt,
    [property: JsonPropertyName("pc_id")] string PcId,
    [property: JsonPropertyName("laboratorio")] string? Laboratory,
    [property: JsonPropertyName("unidade")] string? Unit,
    [property: JsonPropertyName("versao")] string AppVersion,
    [property: JsonPropertyName("atualizacao")] string Update,
    [property: JsonPropertyName("detalhe")] string? Detail)
{
    public const int MaxDetail = 200;

    public static string NameOf(UpdateOutcome outcome) => outcome switch
    {
        // "em_dia" = a procura correu bem; se o PC está atrasado, o painel vê pela versão.
        UpdateOutcome.UpToDate or UpdateOutcome.WaitingToClose => "em_dia",
        UpdateOutcome.NothingPublished => "sem_versao",
        UpdateOutcome.Disabled => "desligada",
        _ => "erro",
    };
}

/// <summary>Manda o sinal quando algo mudou ou depois de um dia. Sem internet, tenta na próxima procura por atualização.</summary>
public sealed class SignalReporter(
    IUsageTransport transport, Func<UnitInfo?> unit, IAppLog log, string pcId, string version, Func<DateTimeOffset>? now = null)
{
    internal static readonly TimeSpan Interval = TimeSpan.FromHours(20);

    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.UtcNow);
    private (UpdateCheck Check, UnitInfo? Unit, DateTimeOffset At)? _last;

    public static SignalReporter CreateDefault(IAppLog log) => new(
        new SupabaseUsageTransport(TelemetryConstants.SignalEndpoint, TelemetryConstants.PublicKey),
        UnitStore.Default.Load, log, MachineId.Current, AppInfo.Version);

    /// <summary>Nunca lança por causa do painel: a atualização não pode parar por isso.</summary>
    public async Task ReportAsync(UpdateCheck check, CancellationToken cancellationToken)
    {
        if (!transport.IsConfigured)
            return;
        var current = unit();
        var at = _now();
        if (_last is { } last && last.Check == check && last.Unit == current && at - last.At < Interval)
            return;

        var detail = check.Detail is { Length: > 0 } text ? LogRedactor.Redact(text) : null;
        var signal = new ComputerSignal(Guid.NewGuid(), at, pcId, current?.Laboratory, current?.Unit, version,
            ComputerSignal.NameOf(check.Outcome), detail?[..Math.Min(detail.Length, ComputerSignal.MaxDetail)]);
        try
        {
            var result = await transport.SendAsync(JsonSerializer.Serialize(signal), cancellationToken);
            if (result == SendResult.Sent)
                _last = (check, current, at);
            else
                log.Write(LogLevel.Warning, $"Painel: não deu para avisar a versão deste PC agora ({result}).");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Write(LogLevel.Warning, $"Painel: não deu para avisar a versão deste PC ({ex.GetType().Name}: {ex.Message}).");
        }
    }
}
