using WPSupportTools.Core.Modules.Unilab;
using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Printing.Correction.Procedures;

/// <summary>
/// Última etapa dos botões de impressora: sem o TSPrint aberto nada do UniLab imprime, então a correção não pode
/// terminar como certa. Confere duas vezes, porque ele pode abrir e fechar em seguida. No UniLab novo, confere também se a
/// impressão está ligada e conectada lá dentro (<see cref="UnilabTSPrintLog"/>). Somente leitura.
/// </summary>
public sealed class ConfirmTSPrintOpenProcedure(PlatformServices platform) : IProcedure
{
    /// <summary>Quanto esperar entre as duas conferências.</summary>
    internal static TimeSpan SettleDelay { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>O UniLab que acabou de abrir leva alguns segundos para conectar.</summary>
    internal static TimeSpan ConnectWait { get; set; } = TimeSpan.FromSeconds(12);

    public string Id => "printing.tsprint-open";
    public string DisplayName => "Conferindo se o TSPrint ficou aberto";
    public bool RequiresElevation => false;
    public TimeSpan Timeout => SettleDelay + ConnectWait + TimeSpan.FromSeconds(30);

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
        if (situation is { IsOpen: true, UsesLegacy: false, CloudOpen: true })
            return await InsideUnilabAsync(context, cancellationToken);
        if (situation.IsOpen)
            return ProcedureResult.Ok(situation.UsesLegacy ? "O TSPrint está aberto." : "O UniLab, com o TSPrint, está aberto.");

        var (title, advice) = situation.UsesLegacy
            ? ("O TSPrint não ficou aberto",
               "Sem ele, nada do UniLab imprime. Abra o TSPrint pelo atalho \"Servidor de Impressão\" e teste de novo. " +
               "Se ele fechar sozinho, chame o suporte.")
            : ("O UniLab está fechado",
               "O TSPrint fica dentro do UniLab: com ele fechado, nada imprime. Abra o UniLab pelo atalho da área de trabalho " +
               "e teste de novo.");
        return Problem(context, title, advice);
    }

    private async Task<ProcedureResult> InsideUnilabAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + ConnectWait;
        var state = ReadState(context);
        while (state is not (UnilabTSPrintState.Working or UnilabTSPrintState.DocumentsFailing) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(1000, cancellationToken);
            state = ReadState(context);
        }
        context.Log($"TSPrint do UniLab, pelo registro dele: {state}.");

        switch (state)
        {
            case UnilabTSPrintState.Stopped:
                return Problem(context, "A impressão está desligada dentro do UniLab",
                    "Salve o que estiver fazendo, feche o UniLab e abra de novo pelo atalho da área de trabalho: ele liga a impressão " +
                    "sozinho. Depois, tente imprimir. Se desligar outra vez, chame o suporte.");
            case UnilabTSPrintState.NoConnection:
                return Problem(context, "O UniLab não está conseguindo falar com o servidor de impressão",
                    "Veja se a internet está funcionando. Ele tenta de novo sozinho. Se não voltar em alguns minutos, chame o suporte.");
            case UnilabTSPrintState.DocumentsFailing:
                // Só um aviso: o que esta correção acabou de arrumar pode ser o motivo, e o UniLab tenta de novo em até 1 minuto.
                context.State.Findings.Add(new Finding(FindingLevel.Attention, Finding.ComputerArea, "O UniLab recebeu um documento e não conseguiu imprimir",
                    "Há poucos minutos o UniLab recebeu um documento e não conseguiu imprimir. Ele tenta de novo sozinho: espere 1 minuto antes de mandar outra vez."));
                return ProcedureResult.Ok("O UniLab está aberto e conectado, mas um documento falhou há poucos minutos.");
            case UnilabTSPrintState.Working:
                return ProcedureResult.Ok("O UniLab está aberto, com a impressão ligada e conectada.");
            default:
                return ProcedureResult.Ok("O UniLab, com o TSPrint, está aberto.");
        }
    }

    private UnilabTSPrintState ReadState(ProcedureContext context)
    {
        try
        {
            return UnilabTSPrintLog.Read(platform.Unilab.ReadCloudLog(), platform.Now());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Log($"Registro do UniLab: não foi possível ler ({ex.Message}).");
            return UnilabTSPrintState.Unknown;
        }
    }

    private static ProcedureResult Problem(ProcedureContext context, string title, string advice)
    {
        context.State.Findings.Add(new Finding(FindingLevel.Problem, Finding.ComputerArea, title, advice));
        return ProcedureResult.Fail($"{title}.");
    }
}
