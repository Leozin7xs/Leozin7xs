using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Printing;

/// <summary>
/// Alguns PCs têm os dois TSPrint: o de dentro do UniLab novo e o antigo (fora dele), usado com o UniLab antigo.
/// As etapas que configuram o TSPrint arrumam os dois quando os dois existem; com um só, só esse.
/// </summary>
internal static class BothTSPrints
{
    /// <summary>O TSPrint antigo está instalado (tem o arquivo de configuração dele)?</summary>
    public static bool HasLegacy(PlatformServices platform, ProcedureContext context)
    {
        try
        {
            return platform.TSPrintConfig.ReadGeneralConfig() is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Log($"TSPrint antigo: não foi possível ler a configuração ({ex.Message}); conferindo mesmo assim.");
            return true;
        }
    }

    public static async Task<ProcedureResult> RunAsync(
        PlatformServices platform,
        ProcedureContext context,
        Func<CancellationToken, Task<ProcedureResult>> cloud,
        Func<CancellationToken, Task<ProcedureResult>> legacy,
        CancellationToken cancellationToken)
    {
        if (!Unilab.UnilabCloud.IsInstalled(platform))
            return await legacy(cancellationToken);

        var cloudResult = await cloud(cancellationToken);
        if (!HasLegacy(platform, context))
            return cloudResult;

        context.Log("Este PC também tem o TSPrint antigo: conferindo ele também.");
        var legacyResult = await legacy(cancellationToken);
        return Combine(cloudResult, legacyResult);
    }

    /// <summary>Junta os dois resultados: falha se algum falhou; a mensagem diz o que houve em cada um.</summary>
    internal static ProcedureResult Combine(ProcedureResult cloud, ProcedureResult legacy)
    {
        var outcome =
            cloud.Outcome is ProcedureOutcome.Failure or ProcedureOutcome.ElevationRequired ? cloud.Outcome
            : legacy.Outcome is ProcedureOutcome.Failure or ProcedureOutcome.ElevationRequired ? legacy.Outcome
            : cloud.Outcome == ProcedureOutcome.Success || legacy.Outcome == ProcedureOutcome.Success ? ProcedureOutcome.Success
            : cloud.Outcome;

        var detail = string.Join(" | ", new[] { cloud.ErrorDetail, legacy.ErrorDetail }.Where(d => !string.IsNullOrEmpty(d)));
        return new ProcedureResult(outcome,
            $"UniLab novo: {cloud.Message} TSPrint antigo: {legacy.Message}",
            detail.Length == 0 ? null : detail);
    }
}
