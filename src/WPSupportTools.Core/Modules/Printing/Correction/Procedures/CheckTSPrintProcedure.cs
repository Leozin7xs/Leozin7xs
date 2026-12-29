using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Printing.Correction.Procedures;

/// <summary>
/// Verifica se o TSPrint que a unidade usa está aberto na sessão do usuário (ver <see cref="TSPrintSituation"/>).
/// Somente leitura.
/// </summary>
/// <remarks>
/// Limitação atual: confirma que o programa está aberto, mas ainda não lê o estado interno
/// ("Em Execução" / "Parado") exibido na tela do TSPrint.
/// </remarks>
public sealed class CheckTSPrintProcedure(PlatformServices platform) : IProcedure
{
    public string Id => "printing.check-tsprint";
    public string DisplayName => "Verificando o TSPrint";
    public bool RequiresElevation => false;

    public Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        var situation = TSPrintSituation.Assess(platform, context);
        context.State.Set(PrintingState.TSPrintRunning, situation.IsOpen);
        var name = situation.UsesLegacy ? "TSPrint" : "UniLab (com o TSPrint)";
        return Task.FromResult(ProcedureResult.Ok(situation.IsOpen ? $"O {name} está aberto." : $"O {name} não está aberto."));
    }
}
