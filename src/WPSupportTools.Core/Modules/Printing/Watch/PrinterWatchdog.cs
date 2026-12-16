using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Modules.Printing.Correction;
using WPSupportTools.Core.Platform;

namespace WPSupportTools.Core.Modules.Printing.Watch;

/// <summary>
/// Vigia da impressão (roda no serviço, uma vez por minuto). Destrava a comunicação entre o Windows e a impressora
/// antes de alguém precisar ligar para o suporte:
/// <list type="bullet">
///   <item>serviço de impressão parado → liga de novo;</item>
///   <item>documento parado com a impressora pronta → reinicia o serviço de impressão, <b>sem apagar nada</b>: o
///         Windows tenta imprimir o mesmo documento de novo;</item>
///   <item>impressora USB ou de rede que responde mas está marcada como "offline" → volta para online.</item>
/// </list>
/// Não age quando o problema é da impressora (desligada, sem papel, cabo solto, em pausa): reiniciar não resolveria.
/// Cada documento só causa um reinício, e nunca há dois em menos de <see cref="RestartInterval"/>.
/// </summary>
public sealed class PrinterWatchdog(PlatformServices platform, IAppLog log)
{
    public static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(1);

    /// <summary>Documento com erro, ou esperando sem começar.</summary>
    internal static readonly TimeSpan StuckAfter = TimeSpan.FromMinutes(3);
    /// <summary>Documento "imprimindo" sem sair nenhuma página: pode ser só um arquivo pesado, então espera mais.</summary>
    internal static readonly TimeSpan SilentAfter = TimeSpan.FromMinutes(10);
    internal static readonly TimeSpan RestartInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan TriedMemory = TimeSpan.FromHours(24);

    /// <summary>O próprio documento diz que a impressora precisa de alguém: reiniciar não resolve.</summary>
    private const PrintJobStatus NeedsSomeone = PrintJobStatus.Offline | PrintJobStatus.PaperOut | PrintJobStatus.UserInterventionRequired;

    private sealed record Head(uint JobId, uint? Pages, PrintJobStatus Status, DateTime Since);

    private readonly HashSet<string> _offlineBefore = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Head> _heads = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// Documento → quando causou um reinício. Não sai daqui quando some da fila: logo após o reinício a fila aparece
    /// vazia por instantes, e o mesmo documento causaria outro reinício.
    /// </summary>
    private readonly Dictionary<(string Printer, uint JobId), DateTime> _alreadyTried = [];
    private DateTime? _lastRestart;
    private bool _spoolerWasDown;
    private string? _lastReadError;

    /// <summary>Uma conferência. Nunca lança por causa do Windows: anota no log e tenta de novo na próxima.</summary>
    public void Check()
    {
        try
        {
            if (!SpoolerIsRunning())
                return;
            BringBackOnline();
            CheckQueues();
            _lastReadError = null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // O mesmo erro a cada minuto encheria o log.
            if (_lastReadError != ex.Message)
                log.Write(LogLevel.Warning, $"Vigia: não deu para conferir a impressão agora ({ex.GetType().Name}: {ex.Message}).");
            _lastReadError = ex.Message;
        }
    }

    private bool SpoolerIsRunning()
    {
        var spooler = platform.Services.Find(PrintingConstants.SpoolerServiceName);
        if (spooler is null || spooler.IsDisabled)
            return false;
        if (spooler.State == ServiceState.Running)
        {
            _spoolerWasDown = false;
            return true;
        }

        _heads.Clear();
        // Só na segunda conferência seguida: alguém pode estar reiniciando o serviço neste instante.
        if (spooler.State == ServiceState.Stopped && _spoolerWasDown)
        {
            platform.Services.Start(spooler.Name, PrintingConstants.ServiceTimeout);
            log.Write(LogLevel.Warning, "Vigia: o serviço de impressão estava parado; liguei de novo.");
            _spoolerWasDown = false;
            return false;
        }
        _spoolerWasDown = spooler.State == ServiceState.Stopped;
        return false;
    }

    /// <summary>Só na segunda conferência seguida: ao religar, o próprio Windows costuma tirar o "offline" em segundos.</summary>
    private void BringBackOnline()
    {
        if (platform.Online is not { } online)
            return;
        var found = PrinterLink.FindFalseOfflineAsync(platform, CancellationToken.None).GetAwaiter().GetResult();
        var again = found.Where(p => _offlineBefore.Contains(p.Name)).ToList();
        _offlineBefore.Clear();
        _offlineBefore.UnionWith(found.Except(again).Select(p => p.Name));
        foreach (var printer in again.Where(online.BringOnline))
            log.Write(LogLevel.Warning, $"Vigia: '{printer.Name}' responde mas o Windows a marcava como offline; voltou para online.");
    }

    private void CheckQueues()
    {
        var now = platform.Now();
        var jobs = platform.PrintQueue.ReadJobs();
        Track(jobs, now);
        if (_heads.Count == 0)
            return;

        var printers = platform.Printers.List().ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var stuck = _heads
            .Where(h => IsStuck(h.Value, now) && printers.TryGetValue(h.Key, out var p) && IsReady(p) && (h.Value.Status & NeedsSomeone) == 0 &&
                        !_alreadyTried.ContainsKey((h.Key, h.Value.JobId)))
            .ToList();
        if (stuck.Count == 0)
            return;

        // Reiniciar o serviço interrompe todas as impressoras: espera se outra estiver imprimindo normalmente.
        if (_heads.Any(h => h.Value.Status.HasFlag(PrintJobStatus.Printing) && !IsStuck(h.Value, now)))
            return;
        if (_lastRestart is { } last && now - last < RestartInterval)
            return;

        var spooler = platform.Services.Find(PrintingConstants.SpoolerServiceName);
        if (spooler is null || spooler.RunningDependents.Count > 0)
            return;

        foreach (var head in stuck)
            _alreadyTried[(head.Key, head.Value.JobId)] = now;
        _lastRestart = now;
        var names = string.Join(", ", stuck.Select(h => h.Key));
        try
        {
            platform.Services.Stop(spooler.Name, PrintingConstants.ServiceTimeout);
        }
        finally
        {
            // O serviço nunca pode ficar desligado, nem se parar der erro no meio.
            if (platform.Services.Find(spooler.Name)?.State != ServiceState.Running)
                platform.Services.Start(spooler.Name, PrintingConstants.ServiceTimeout);
        }
        _heads.Clear();
        log.Write(LogLevel.Warning, $"Vigia: documento parado em {names} com a impressora pronta; reiniciei o serviço de impressão sem apagar a fila.");
    }

    /// <summary>Primeiro documento de cada fila e desde quando ele está igual (mesmo documento, mesmas páginas, mesmo estado).</summary>
    private void Track(IReadOnlyList<PrintJobInfo> jobs, DateTime now)
    {
        var current = jobs
            .Where(j => j.JobId is not null && !j.Status.HasFlag(PrintJobStatus.Paused) && !j.Status.HasFlag(PrintJobStatus.Spooling) &&
                        !IsDone(j.Status))
            .GroupBy(j => j.PrinterName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.MinBy(j => j.JobId)!, StringComparer.OrdinalIgnoreCase);

        foreach (var gone in _heads.Keys.Where(k => !current.ContainsKey(k)).ToList())
            _heads.Remove(gone);
        foreach (var (printer, job) in current)
        {
            var same = _heads.TryGetValue(printer, out var before) && before.JobId == job.JobId &&
                       before.Pages == job.PagesPrinted && before.Status == job.Status;
            if (!same)
                _heads[printer] = new Head(job.JobId!.Value, job.PagesPrinted, job.Status, now);
        }
        foreach (var old in _alreadyTried.Where(t => now - t.Value > TriedMemory).Select(t => t.Key).ToList())
            _alreadyTried.Remove(old);
    }

    /// <summary>Já impresso e guardado de propósito na fila ("manter documentos impressos").</summary>
    private static bool IsDone(PrintJobStatus status) =>
        (status & (PrintJobStatus.Printed | PrintJobStatus.Complete | PrintJobStatus.Retained)) != 0 &&
        (status & (PrintJobStatus.Deleting | PrintJobStatus.Error)) == 0;

    private static bool IsStuck(Head head, DateTime now)
    {
        var printing = head.Status.HasFlag(PrintJobStatus.Printing) && (head.Status & (PrintJobStatus.Error | PrintJobStatus.Deleting | PrintJobStatus.Blocked)) == 0;
        return now - head.Since >= (printing ? SilentAfter : StuckAfter);
    }

    private static bool IsReady(InstalledPrinter printer) =>
        !printer.IsOffline && !printer.IsPaused && printer.Problem is null && printer.UsbConnected != false && !printer.IsConnection;
}
