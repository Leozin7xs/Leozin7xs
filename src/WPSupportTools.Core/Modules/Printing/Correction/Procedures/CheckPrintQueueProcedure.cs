using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Printing.Correction.Procedures;

/// <summary>
/// Passo 1 do procedimento WP: ver se a fila de impressão está travada. Somente leitura.
/// Se o serviço de impressão estiver parado, também segue pelo caminho de reinício.
/// Deixa registrado quais impressoras terão a fila limpa (<see cref="PrintingState.TargetPrinters"/>).
/// </summary>
/// <param name="onlyPrinter">Se informado, considera somente a fila desta impressora (ex.: a etiquetadora).</param>
/// <param name="anyPendingJobIsStuck">
/// Se verdadeiro, qualquer documento parado na fila conta como travado — usado quando a funcionária já
/// informou que "não sai nada". Se falso, contam os documentos com erro e os claramente parados
/// (<see cref="PrintQueueAnalyzer.Waiting"/>).
/// </param>
public sealed class CheckPrintQueueProcedure(
    PlatformServices platform, Func<RunState, string?>? onlyPrinter = null, bool anyPendingJobIsStuck = false)
    : IProcedure
{
    public string Id => "printing.check-queue";
    public string DisplayName => "Verificando fila de impressão";
    public bool RequiresElevation => false;

    /// <summary>Com o spooler ruim, a lista de impressoras pode não vir; aí só valem os documentos com erro.</summary>
    private static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(10);

    public Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        var spooler = platform.Services.Find(PrintingConstants.SpoolerServiceName);
        if (spooler is null)
            return Task.FromResult(ProcedureResult.Fail(
                "Serviço de impressão do Windows (Spooler) não encontrado neste computador."));

        context.Log($"Serviço {spooler.Name} ({spooler.DisplayName}): {spooler.State}.");
        var printer = onlyPrinter?.Invoke(context.State);

        if (spooler.State != ServiceState.Running)
        {
            context.State.Set(PrintingState.QueueNeedsReset, true);
            if (printer is not null)
                PrintingState.SetTargets(context.State, [printer]);
            return Task.FromResult(ProcedureResult.Ok(
                "O serviço de impressão não está em execução. Ele será reiniciado."));
        }

        IReadOnlyList<PrintJobInfo> jobs;
        try
        {
            jobs = platform.PrintQueue.ReadJobs();
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not UnauthorizedAccessException)
        {
            // Fila tão travada que nem dá para ler: segue pelo caminho de limpeza.
            context.Log($"Não foi possível ler a fila ({ex.GetType().Name}: {ex.Message}). Tratada como travada.");
            context.State.Set(PrintingState.QueueNeedsReset, true);
            if (printer is not null)
                PrintingState.SetTargets(context.State, [printer]);
            return Task.FromResult(ProcedureResult.Ok("A fila de impressão está travada (não foi possível ler os documentos)."));
        }

        if (printer is not null)
            jobs = jobs.Where(j => string.Equals(j.PrinterName, printer, StringComparison.OrdinalIgnoreCase)).ToList();

        var assessment = PrintQueueAnalyzer.Assess(jobs);
        context.Log($"Fila de impressão{(printer is null ? "" : $" ({printer})")}: {assessment.Summary}");

        var stuckPrinters = anyPendingJobIsStuck
            ? jobs.Select(j => j.PrinterName).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : PrintQueueAnalyzer.PrintersWithStuckJobs(jobs);
        if (!anyPendingJobIsStuck && jobs.Count > 0)
        {
            var waiting = PrintQueueAnalyzer.Waiting(jobs, ReadyPrinters(context), platform.Now()).Except(stuckPrinters, StringComparer.OrdinalIgnoreCase).ToList();
            if (waiting.Count > 0)
                context.Log($"Documento parado sem o Windows acusar erro: {string.Join(", ", waiting)}.");
            stuckPrinters = [.. stuckPrinters, .. waiting];
        }

        context.State.Set(PrintingState.QueueNeedsReset, stuckPrinters.Count > 0);
        if (stuckPrinters.Count > 0)
            PrintingState.SetTargets(context.State, stuckPrinters);

        return Task.FromResult(ProcedureResult.Ok(stuckPrinters.Count > 0
            ? $"Fila travada ({jobs.Count(j => stuckPrinters.Contains(j.PrinterName, StringComparer.OrdinalIgnoreCase))} documento(s) parado(s))."
            : assessment.TotalJobs == 0 ? "Fila sem documentos travados." : "Fila funcionando normalmente."));
    }

    private IReadOnlyCollection<string> ReadyPrinters(ProcedureContext context)
    {
        var listing = Task.Run(platform.Printers.List);
        try
        {
            if (!listing.Wait(ListTimeout))
                throw new TimeoutException("o Windows não respondeu");
            return [.. listing.Result
                .Where(p => DocumentPrinterSelector.IsPhysicalDocumentPrinter(p) && !p.IsConnection && !p.IsOffline && !p.IsPaused &&
                            p.Problem is null && p.UsbConnected != false)
                .Select(p => p.Name)];
        }
        catch (Exception ex)
        {
            _ = listing.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            context.Log($"Não foi possível listar as impressoras para conferir os documentos parados ({(ex.InnerException ?? ex).Message}).");
            return [];
        }
    }
}
