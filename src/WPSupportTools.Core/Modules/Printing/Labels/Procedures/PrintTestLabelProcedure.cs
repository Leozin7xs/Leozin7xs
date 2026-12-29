using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Printing.Labels.Procedures;

/// <summary>
/// Imprime uma etiqueta de teste enviada direto à impressora e confere se ela saiu da fila do Windows. Não usa a página
/// de teste do Windows, que sai em branco com as configurações padrão da WP (Dithering None / Clipart).
/// Sair da fila quer dizer que a Zebra recebeu, não que imprimiu (sem etiqueta, ela pode guardar na memória): por isso a
/// tela ainda pergunta à funcionária.
/// </summary>
public sealed class PrintTestLabelProcedure(PlatformServices platform) : IProcedure
{
    /// <summary>Quanto esperar a Zebra receber (a calibração, logo antes, ocupa ela por alguns segundos).</summary>
    internal static TimeSpan DeliveryWait { get; set; } = TimeSpan.FromSeconds(20);
    internal static TimeSpan CheckInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    public string Id => "labels.test-label";
    public string DisplayName => "Imprimindo etiqueta de teste";
    public bool RequiresElevation => false;
    public TimeSpan Timeout => DeliveryWait + TimeSpan.FromSeconds(60);

    public async Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        var targets = LabelState.Targets(context.State);
        if (targets.Count == 0)
            throw new InvalidOperationException("Etiquetadora não localizada.");

        foreach (var (printer, language) in targets)
        {
            platform.Raw.Send(printer, "WP Support Tools - etiqueta de teste", ZebraModel.TestLabel(language));
            context.Log($"Etiqueta de teste ({language}) enviada para '{printer}'.");
        }

        var waiting = await WaitDeliveryAsync(context, targets.Select(t => t.Name).ToList(), cancellationToken);
        if (waiting.Count < targets.Count)
            return ProcedureResult.Ok((targets.Count == 1
                                          ? "A etiquetadora recebeu a etiqueta de teste."
                                          : $"Etiqueta de teste recebida por {targets.Count - waiting.Count} de {targets.Count} etiquetadoras.") +
                                      (waiting.Count > 0 ? $" Parada na fila: {string.Join(", ", waiting)}." : ""));

        var title = ProblemOf(waiting) is { } problem ? $"A etiquetadora está {problem}" : "A etiqueta de teste não saiu";
        context.State.Findings.Add(new Finding(FindingLevel.Problem, Finding.ComputerArea, title,
            "Veja se tem etiqueta no rolo, se a tampa está bem fechada e se a luz está verde. Se precisar, desligue e ligue a " +
            $"etiquetadora. Depois, teste de novo.\nEtiquetadora: {string.Join(", ", waiting)}"));
        return ProcedureResult.Fail($"{title}: ela ficou parada na fila do Windows.");
    }

    /// <summary>As que ainda têm documento parado no fim da espera. Sem conseguir ler a fila, não acusa nenhuma.</summary>
    private async Task<IReadOnlyList<string>> WaitDeliveryAsync(
        ProcedureContext context, IReadOnlyList<string> printers, CancellationToken cancellationToken)
    {
        const PrintJobStatus done = PrintJobStatus.Printed | PrintJobStatus.Complete | PrintJobStatus.Retained;
        var deadline = DateTime.UtcNow + DeliveryWait;
        while (true)
        {
            List<string> waiting;
            try
            {
                var jobs = platform.PrintQueue.ReadJobs().Where(j => (j.Status & done) == 0).ToList();
                waiting = printers.Where(p => jobs.Any(j => string.Equals(j.PrinterName, p, StringComparison.OrdinalIgnoreCase))).ToList();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                context.Log($"Não foi possível conferir se a etiqueta saiu da fila ({ex.GetType().Name}: {ex.Message}).");
                return [];
            }

            if (waiting.Count == 0 || DateTime.UtcNow >= deadline)
            {
                if (waiting.Count > 0)
                    context.Log($"Etiqueta de teste ainda na fila depois de {DeliveryWait.TotalSeconds:0} s: {string.Join(", ", waiting)}.");
                return waiting;
            }
            await Task.Delay(CheckInterval, cancellationToken);
        }
    }

    /// <summary>O que o Windows diz da etiquetadora, se disser (muitos drivers da Zebra não avisam).</summary>
    private string? ProblemOf(IReadOnlyList<string> names)
    {
        try
        {
            var problem = platform.Printers.List().FirstOrDefault(p => p.Problem is not null && names.Contains(p.Name))?.Problem;
            return problem == "sem papel" ? "sem etiqueta" : problem;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }
}
