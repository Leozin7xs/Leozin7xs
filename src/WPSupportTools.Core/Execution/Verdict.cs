using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Execution;

/// <summary>Textos de uma sequência de diagnóstico, que termina com uma resposta em vez de "correção concluída".</summary>
/// <param name="Area">Área principal (ver <see cref="Finding"/>).</param>
/// <param name="HealthyTitle">Título quando nada de errado foi encontrado.</param>
/// <param name="HealthyMessage">Orientação quando nada de errado foi encontrado.</param>
public sealed record DiagnosisTexts(string Area, string HealthyTitle, string HealthyMessage);

/// <summary>A resposta do diagnóstico: o que houve e o que fazer.</summary>
public sealed record Verdict(FindingLevel Level, string Title, string Message, bool SuggestRestart)
{
    /// <summary>
    /// Null quando a sequência não é de diagnóstico, a não ser que uma correção tenha parado por um motivo que a própria
    /// pessoa resolve (ex.: impressora desligada): aí a resposta é esse motivo, e não "não foi possível concluir".
    /// </summary>
    public static Verdict? From(MaintenanceSequence sequence, SequenceReport report)
    {
        if (sequence.Diagnosis is not { } texts)
            return report.Outcome == SequenceOutcome.Failed && report.Findings.FirstOrDefault(f => f.Level == FindingLevel.Problem) is { } reason
                ? new Verdict(reason.Level, reason.Title, reason.Advice, reason.RestartHelps)
                : null;

        var findings = report.Findings.ToList();

        // Etapa que falhou sem explicar por quê (erro inesperado): a resposta nunca pode parecer "está tudo bem".
        var failed = report.Outcome is SequenceOutcome.Failed or SequenceOutcome.ElevationRequired;
        if (failed && findings.All(f => f.Level != FindingLevel.Problem))
        {
            var detail = report.FailedStepIndex is { } i && i < sequence.Steps.Count && i < report.Results.Count
                ? $"A etapa \"{sequence.Steps[i].DisplayName}\" falhou: {report.Results[i].Message}"
                : report.Message ?? "Ocorreu um erro durante o teste.";
            findings.Add(new Finding(FindingLevel.Problem, texts.Area, "Não foi possível terminar o teste",
                detail + " Chame o suporte."));
        }

        // OrderByDescending é estável: entre problemas do mesmo peso vale a ordem das etapas.
        var issues = findings.Where(f => f.Level != FindingLevel.Info).OrderByDescending(f => f.Level).ToList();
        var info = findings.Where(f => f.Level == FindingLevel.Info).Select(f => f.Advice);

        if (issues.Count == 0)
            return new Verdict(FindingLevel.Info, texts.HealthyTitle, Lines([.. info, texts.HealthyMessage]), false);

        var lines = new List<string>();
        if (texts.Area == Finding.ComputerArea && issues.All(f => f.Area == Finding.NetworkArea))
            lines.Add("O computador está bem: a lentidão deve vir da internet.");
        lines.Add(issues[0].Advice);
        if (issues.Count > 1)
            lines.Add("Também encontrei:");   // só os títulos: a orientação principal vem primeiro
        lines.AddRange(issues.Skip(1).Select(f => $"• {f.Title}"));
        lines.AddRange(info);

        return new Verdict(issues[0].Level, issues[0].Title, Lines(lines), issues.Any(f => f.RestartHelps));
    }

    private static string Lines(IEnumerable<string> lines) =>
        string.Join('\n', lines.Where(l => !string.IsNullOrWhiteSpace(l)));
}
