using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Platform;

namespace WPSupportTools.Core.Telemetry;

/// <summary>
/// Medidas de um PC para o painel (tabela "saude"). Só medidas: o que é alerta quem decide é o painel, para dar para
/// ajustar os limites sem atualizar todos os computadores. Sem dados pessoais, como em <see cref="ComputerSignal"/>.
/// Null = o Windows não informou.
/// </summary>
/// <param name="SlowPercent">Quanto do tempo o PC esteve no limite (processador ≥ 85% ou memória ≥ 90%).</param>
public sealed record ComputerCareReport(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("enviado_em")] DateTimeOffset SentAt,
    [property: JsonPropertyName("pc_id")] string PcId,
    [property: JsonPropertyName("laboratorio")] string? Laboratory,
    [property: JsonPropertyName("unidade")] string? Unit,
    [property: JsonPropertyName("versao")] string AppVersion,
    [property: JsonPropertyName("disco_tipo")] string? DiskKind,
    [property: JsonPropertyName("disco_defeito")] bool? DiskFailing,
    [property: JsonPropertyName("disco_desgaste")] int? DiskWear,
    [property: JsonPropertyName("disco_erros")] int? DiskErrors,
    [property: JsonPropertyName("disco_total_gb")] double? DiskTotalGB,
    [property: JsonPropertyName("disco_livre_gb")] double? DiskFreeGB,
    [property: JsonPropertyName("memoria_gb")] double? MemoryGB,
    [property: JsonPropertyName("lento_pct")] int? SlowPercent,
    [property: JsonPropertyName("dias_ligado")] int UptimeDays,
    [property: JsonPropertyName("reinicio_pendente")] bool RestartPending,
    [property: JsonPropertyName("desligamentos")] int? PowerLosses,
    [property: JsonPropertyName("telas_azuis")] int? BlueScreens,
    [property: JsonPropertyName("apagou")] IReadOnlyList<ComputerCareReport.Outage>? PowerLossTimes)
{
    /// <param name="Off">Null = o Windows não guardou a hora.</param>
    public sealed record Outage(
        [property: JsonPropertyName("desligou")] DateTimeOffset? Off,
        [property: JsonPropertyName("ligou")] DateTimeOffset On);
}

/// <summary>Mede o PC a cada 10 minutos e manda ao painel ao ligar e a cada 4 horas. Só lê; nunca lança por causa do painel.</summary>
public sealed class ComputerCare(
    IComputerHealth health, IComputerWear wear, IUsageTransport transport, Func<UnitInfo?> unit, IAppLog log,
    string pcId, string version, Func<DateTimeOffset>? now = null)
{
    public static readonly TimeSpan SampleInterval = TimeSpan.FromMinutes(10);
    internal static readonly TimeSpan SendInterval = TimeSpan.FromHours(4);
    private static readonly TimeSpan LoadSampleTime = TimeSpan.FromSeconds(4);

    /// <summary>Com menos de uma hora de medidas, um momento ruim pareceria um PC lento.</summary>
    private const int MinSamples = 6;

    /// <summary>O painel aceita até 20; quem apaga mais do que isso já está mais do que explicado.</summary>
    private const int MaxPowerLossTimes = 20;
    private const double BusyCpuPercent = 85;
    private const double FullMemoryPercent = 90;
    private const double GB = 1024.0 * 1024 * 1024;

    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.UtcNow);
    private DateTimeOffset? _sentAt;
    private bool _warned;
    private int _samples;
    private int _slowSamples;

    public static ComputerCare CreateDefault(IAppLog log) => new(
        PlatformServices.Windows.Health!, new WindowsComputerWear(),
        new SupabaseUsageTransport(TelemetryConstants.CareEndpoint, TelemetryConstants.PublicKey),
        UnitStore.Default.Load, log, MachineId.Current, AppInfo.Version);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        // Ao ligar, todo PC fica pesado por alguns minutos.
        await Task.Delay(SampleInterval, cancellationToken);
        while (true)
        {
            await TickAsync(cancellationToken);
            await Task.Delay(SampleInterval, cancellationToken);
        }
    }

    internal async Task TickAsync(CancellationToken cancellationToken)
    {
        try
        {
            await SampleAsync(cancellationToken);
            if (transport.IsConfigured && (_sentAt is not { } last || _now() - last >= SendInterval))
                await SendAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            Warn($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private async Task SampleAsync(CancellationToken cancellationToken)
    {
        try
        {
            var load = await health.SampleLoadAsync(LoadSampleTime, cancellationToken);
            var memory = health.Memory();
            var used = memory.TotalBytes == 0 ? 0 : 100.0 * (memory.TotalBytes - memory.AvailableBytes) / memory.TotalBytes;
            _samples++;
            if (load.TotalCpuPercent >= BusyCpuPercent || used >= FullMemoryPercent)
                _slowSamples++;
        }
        catch (Win32Exception)
        {
            // Sem esta medida; a próxima vem em 10 minutos.
        }
    }

    private async Task SendAsync(CancellationToken cancellationToken)
    {
        var current = unit();
        var disk = TryRead(() => health.SystemDisk());
        var memory = TryRead(() => health.Memory());
        var hardware = await health.SystemDiskHardwareAsync(cancellationToken);
        var worn = await ReadWearAsync(cancellationToken);
        var report = new ComputerCareReport(Guid.NewGuid(), _now(), pcId, current?.Laboratory, current?.Unit, version,
            hardware.IsHardDrive switch { true => "hd", false => "ssd", null => null }, hardware.IsFailing, worn.WearPercent, worn.DiskErrors,
            ToGB(disk?.TotalBytes), ToGB(disk?.FreeBytes), ToGB(memory?.TotalBytes),
            _samples < MinSamples ? null : (int)Math.Round(100.0 * _slowSamples / _samples),
            (int)health.Uptime().TotalDays, health.RestartPending(), worn.PowerLosses?.Count, worn.BlueScreens,
            worn.PowerLosses?.Take(MaxPowerLossTimes).Select(p => new ComputerCareReport.Outage(p.Off?.ToUniversalTime(), p.On.ToUniversalTime())).ToList());

        var result = await transport.SendAsync(JsonSerializer.Serialize(report), cancellationToken);
        if (result != SendResult.Sent)
        {
            Warn(result.ToString());
            return;
        }
        (_sentAt, _samples, _slowSamples, _warned) = (_now(), 0, 0, false);
    }

    private async Task<ComputerWear> ReadWearAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await wear.ReadAsync(cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            log.Write(LogLevel.Warning, $"Saúde do PC: não deu para ler os sinais de desgaste ({ex.GetType().Name}: {ex.Message}).");
            return new ComputerWear(null, null, null, null);
        }
    }

    private static T? TryRead<T>(Func<T> read) where T : class
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static double? ToGB(long? bytes) => bytes is { } value ? Math.Round(value / GB, 1) : null;

    /// <summary>Uma vez por queda: sem internet, tentaria e avisaria a cada 10 minutos.</summary>
    private void Warn(string reason)
    {
        if (!_warned)
            log.Write(LogLevel.Warning, $"Saúde do PC: não deu para avisar o painel agora ({reason}).");
        _warned = true;
    }
}
