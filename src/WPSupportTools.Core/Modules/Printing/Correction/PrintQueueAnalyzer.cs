using WPSupportTools.Core.Platform;

namespace WPSupportTools.Core.Modules.Printing.Correction;

public sealed record QueueAssessment(bool IsStuck, int TotalJobs, int JobsWithProblem, string Summary);

/// <summary>
/// Regra para "fila travada": existe ao menos um documento com status de
/// erro, offline, sem papel, bloqueado ou pedindo intervenção.
/// Sem erro, conta o que está claramente parado (<see cref="Waiting"/>): o "excluindo" que não some e o primeiro da fila que
/// não sai com a impressora pronta. Documento demorando há pouco, ou atrás de um que está saindo, não conta.
/// </summary>
public static class PrintQueueAnalyzer
{
    private const PrintJobStatus ProblemFlags =
        PrintJobStatus.Error | PrintJobStatus.Offline | PrintJobStatus.PaperOut |
        PrintJobStatus.Blocked | PrintJobStatus.UserInterventionRequired;

    public static bool HasProblem(PrintJobInfo job) => (job.Status & ProblemFlags) != 0;

    /// <summary>Impressoras com ao menos um documento travado, em ordem alfabética.</summary>
    public static IReadOnlyList<string> PrintersWithStuckJobs(IReadOnlyList<PrintJobInfo> jobs) =>
        jobs.Where(HasProblem).Select(j => j.PrinterName)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static readonly TimeSpan DeletingTooLong = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan WaitingTooLong = TimeSpan.FromMinutes(5);

    /// <summary>"Imprimindo" sem sair página nenhuma: pode ser só um arquivo pesado, então espera mais.</summary>
    private static readonly TimeSpan SilentTooLong = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Já impresso, guardado na fila ("manter documentos impressos") ou saindo dela. "Retido" sozinho não basta: em impressora de
    /// rede, o documento preso no meio do envio fica "Imprimindo, Retido".
    /// </summary>
    public static bool IsFinished(PrintJobStatus status) =>
        (status & (PrintJobStatus.Printed | PrintJobStatus.Complete)) != 0 ||
        status.HasFlag(PrintJobStatus.Retained) && !status.HasFlag(PrintJobStatus.Printing);

    /// <summary>Impressoras com documento parado sem o Windows acusar erro nenhum.</summary>
    /// <param name="ready">Impressoras A4 ligadas, sem pausa nem aviso: se não sai nada nelas, o problema é a fila.</param>
    public static IReadOnlyList<string> Waiting(IReadOnlyList<PrintJobInfo> jobs, IReadOnlyCollection<string> ready, DateTime now)
    {
        bool Older(PrintJobInfo job, TimeSpan limit) => job.SubmittedAt is { } at && now - at >= limit && now - at < TimeSpan.FromDays(30);

        var deleting = jobs.Where(j => j.Status.HasFlag(PrintJobStatus.Deleting) && Older(j, DeletingTooLong));
        var heads = jobs
            .Where(j => !IsFinished(j.Status) && (j.Status & (PrintJobStatus.Deleting | PrintJobStatus.Deleted)) == 0)
            .GroupBy(j => j.PrinterName, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(j => j.JobId ?? uint.MaxValue).ThenBy(j => j.SubmittedAt).First())
            .Where(j => ready.Contains(j.PrinterName, StringComparer.OrdinalIgnoreCase) &&
                        (j.Status & (PrintJobStatus.Paused | PrintJobStatus.Spooling)) == 0 && j.PagesPrinted is null or 0 &&
                        Older(j, j.Status.HasFlag(PrintJobStatus.Printing) ? SilentTooLong : WaitingTooLong));
        return deleting.Concat(heads).Select(j => j.PrinterName).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static QueueAssessment Assess(IReadOnlyList<PrintJobInfo> jobs)
    {
        if (jobs.Count == 0)
            return new QueueAssessment(false, 0, 0, "Fila vazia.");

        var withProblem = jobs.Count(HasProblem);

        var perPrinter = string.Join("; ", jobs
            .GroupBy(j => j.PrinterName)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => $"{g.Key}: {g.Count()} ({string.Join(", ", g.Select(j => j.Status).Distinct())})"));

        var summary = $"{jobs.Count} documento(s) na fila ({perPrinter}); com erro: {withProblem}.";
        return new QueueAssessment(withProblem > 0, jobs.Count, withProblem, summary);
    }
}
