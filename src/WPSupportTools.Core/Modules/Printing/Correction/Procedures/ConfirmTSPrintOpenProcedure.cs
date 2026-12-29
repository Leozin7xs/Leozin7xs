using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Printing.Correction.Procedures;

/// <summary>
/// Última etapa dos botões de impressora: sem o TSPrint aberto nada do UniLab imprime, então a correção não pode
/// terminar como certa. Confere duas vezes, porque ele pode abrir e fechar em seguida. Somente leitura.
/// </summary>
public sealed class ConfirmTSPrintOpenProcedure(PlatformServices platform) : IProcedure
{
    /// <summary>Quanto esperar entre as duas conferências.</summary>
    internal static TimeSpan SettleDelay { get; set; } = TimeSpan.FromSeconds(3);

    public string Id => "printing.tsprint-open";
    public string DisplayName => "Conferindo se o TSPrint ficou aberto";
    public bool RequiresElevation => false;

    public async Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        var situation = TSPrintSituation.Assess(platform, context);
        if (!situation.Installed)
            return ProcedureResult.NotNeeded("TSPrint não encontrado neste computador.");
        if (situation.IsOpen)
        {
            await Task.Delay(SettleDelay, cancellationToken);
            situation = TSPrintSituation.Assess(platform, context);
        }
        if (situation.IsOpen)
            return ProcedureResult.Ok(situation.UsesLegacy ? "O TSPrint está aberto." : "O UniLab, com o TSPrint, está aberto.");

        var (title, advice) = situation.UsesLegacy
            ? ("O TSPrint não ficou aberto",
               "Sem ele, nada do UniLab imprime. Abra o TSPrint pelo atalho \"Servidor de Impressão\" e teste de novo. " +
               "Se ele fechar sozinho, chame o suporte.")
            : ("O UniLab está fechado",
               "O TSPrint fica dentro do UniLab: com ele fechado, nada imprime. Abra o UniLab pelo atalho da área de trabalho " +
               "e teste de novo.");
        context.State.Findings.Add(new Finding(FindingLevel.Problem, Finding.ComputerArea, title, advice));
        return ProcedureResult.Fail($"{title}.");
    }
}
