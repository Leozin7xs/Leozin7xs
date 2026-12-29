using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Modules.Printing;
using WPSupportTools.Core.Modules.Unilab;
using WPSupportTools.Core.Platform;

namespace WPSupportTools.Core.Telemetry;

/// <summary>
/// Licença do UniLab gravada neste PC, para o painel (tabela "licencas"): quando um PC estraga, dá para ver qual era a
/// licença dele, e qual licença está há mais tempo parada. Vai só a licença (o usuário da estação), nunca a senha.
/// </summary>
/// <param name="System">"novo" (UniLab com o TSPrint embutido) ou "antigo".</param>
/// <param name="LastUsed">Última vez que o serviço viu este UniLab aberto; null = ainda não viu.</param>
public sealed record UnilabLicenseReport(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("enviado_em")] DateTimeOffset SentAt,
    [property: JsonPropertyName("pc_id")] string PcId,
    [property: JsonPropertyName("laboratorio")] string? Laboratory,
    [property: JsonPropertyName("unidade")] string? Unit,
    [property: JsonPropertyName("versao")] string AppVersion,
    [property: JsonPropertyName("sistema")] string System,
    [property: JsonPropertyName("licenca")] string License,
    [property: JsonPropertyName("usado_em")] DateTimeOffset? LastUsed);

/// <summary>O que há de UniLab neste PC. Só lê.</summary>
public interface IUnilabPresence
{
    /// <summary>Licença do UniLab novo (com ou sem "@"); null se não houver.</summary>
    string? CloudLicense();

    /// <summary>Usuário do UniLab antigo; null se não houver.</summary>
    string? LegacyLicense();

    /// <summary>Está aberto agora, em qualquer sessão do Windows?</summary>
    (bool Cloud, bool Legacy) Open();
}

/// <summary>Guarda a última vez que cada UniLab foi visto aberto, para não se perder quando o PC reinicia.</summary>
public interface IUnilabUseMemory
{
    IReadOnlyDictionary<string, DateTimeOffset> Load();
    void Save(IReadOnlyDictionary<string, DateTimeOffset> used);
}

/// <summary>
/// Vê a cada 10 minutos se o UniLab está aberto e manda a licença ao painel ao ligar, quando ela muda e a cada 4 horas.
/// Nunca lança por causa do painel.
/// </summary>
public sealed class UnilabLicenseReporter(
    IUnilabPresence unilab, IUnilabUseMemory memory, IUsageTransport transport, Func<UnitInfo?> unit, IAppLog log,
    string pcId, string version, Func<DateTimeOffset>? now = null)
{
    public const string Cloud = "novo", Legacy = "antigo";
    public static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(10);
    internal static readonly TimeSpan SendInterval = TimeSpan.FromHours(4);
    private static readonly TimeSpan StartDelay = TimeSpan.FromMinutes(3);
    private const int MaxLicense = 80;

    private readonly Func<DateTimeOffset> _now = now ?? (() => DateTimeOffset.UtcNow);
    private readonly Dictionary<string, (string License, UnitInfo? Unit, bool Used, DateTimeOffset At)> _sent = [];
    private Dictionary<string, DateTimeOffset>? _used;
    private bool _warned;

    /// <param name="stateDirectory">Pasta que só administradores alteram (o serviço grava como sistema).</param>
    public static UnilabLicenseReporter CreateDefault(IAppLog log, string stateDirectory) => new(
        new WindowsUnilabPresence(), new UnilabUseFile(Path.Combine(stateDirectory, "unilab-uso.json")),
        new SupabaseUsageTransport(TelemetryConstants.LicenseEndpoint, TelemetryConstants.PublicKey),
        UnitStore.Default.Load, log, MachineId.Current, AppInfo.Version);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(StartDelay, cancellationToken);
        while (true)
        {
            await TickAsync(cancellationToken);
            await Task.Delay(CheckInterval, cancellationToken);
        }
    }

    internal async Task TickAsync(CancellationToken cancellationToken)
    {
        try
        {
            _used ??= new Dictionary<string, DateTimeOffset>(memory.Load());
            var open = unilab.Open();
            if (open.Cloud)
                _used[Cloud] = _now();
            if (open.Legacy)
                _used[Legacy] = _now();
            if (open.Cloud || open.Legacy)
                memory.Save(_used);

            await SendAsync(Cloud, unilab.CloudLicense(), cancellationToken);
            await SendAsync(Legacy, unilab.LegacyLicense(), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            Warn($"{ex.GetType().Name}: {ex.Message}");
        }
    }

    private async Task SendAsync(string system, string? typed, CancellationToken cancellationToken)
    {
        if (!transport.IsConfigured || Normalize(typed) is not { } license)
            return;
        var used = _used!.TryGetValue(system, out var at) ? at : (DateTimeOffset?)null;
        var current = unit();
        // Também na primeira vez que o vê aberto: senão, "ainda não usado" ficaria no painel por horas.
        if (_sent.TryGetValue(system, out var last) && last.License == license && last.Unit == current && last.Used == used.HasValue &&
            _now() - last.At < SendInterval)
            return;

        var report = new UnilabLicenseReport(Guid.NewGuid(), _now(), pcId, current?.Laboratory, current?.Unit, version, system, license, used);
        var result = await transport.SendAsync(JsonSerializer.Serialize(report), cancellationToken);
        if (result != SendResult.Sent)
        {
            Warn(result.ToString());
            return;
        }
        _sent[system] = (license, current, used.HasValue, _now());
        _warned = false;
    }

    /// <summary>"01451exemplo01" e "@01451Exemplo01 " → "@01451exemplo01". Null se estiver vazia ou não parecer licença.</summary>
    internal static string? Normalize(string? typed)
    {
        var text = (typed ?? "").Replace("@", "").Trim().ToLowerInvariant();
        return text.Length is > 0 and < MaxLicense && !text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)) &&
               !text.Equals("00000cent00", StringComparison.Ordinal)
            ? "@" + text
            : null;
    }

    /// <summary>Uma vez por queda, e sem a licença no log.</summary>
    private void Warn(string reason)
    {
        if (!_warned)
            log.Write(LogLevel.Warning, $"Licença do UniLab: não deu para avisar o painel agora ({LogRedactor.Redact(reason)}).");
        _warned = true;
    }
}

internal sealed class WindowsUnilabPresence : IUnilabPresence
{
    private readonly PlatformServices _platform = PlatformServices.Windows;

    public string? CloudLicense() => TryRead(() => UnilabCloud.LicenseOf(_platform.Unilab.ReadCloudConfig()));

    /// <summary>O usuário do UniLab antigo; se não achar o arquivo dele, o que está no TSPrint antigo.</summary>
    public string? LegacyLicense() =>
        TryRead(_platform.TSPrintConfig.ReadUnilabUser) ??
        TryRead(() => TSPrintServerSettings.ConfiguredRdpUser(_platform.TSPrintConfig.ReadGeneralConfig()));

    public (bool Cloud, bool Legacy) Open()
    {
        bool cloud = false, legacy = false;
        foreach (var process in Process.GetProcessesByName(UnilabCloud.ProcessName))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is not { } file)
                        continue;
                    if (ConfigureUnilabProcedure.IsCloud(file))
                        cloud = true;
                    else
                        legacy = true;
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    // Fechou neste instante.
                }
            }
        }
        return (cloud, legacy);
    }

    private static string? TryRead(Func<string?> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

internal sealed class UnilabUseFile(string path) : IUnilabUseMemory
{
    public IReadOnlyDictionary<string, DateTimeOffset> Load()
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(File.ReadAllText(path)) ?? [] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new Dictionary<string, DateTimeOffset>();   // recomeça: na próxima vez que abrir, volta a contar
        }
    }

    public void Save(IReadOnlyDictionary<string, DateTimeOffset> used)
    {
        try
        {
            File.WriteAllText(path, JsonSerializer.Serialize(used));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Vale até o serviço reiniciar.
        }
    }
}
