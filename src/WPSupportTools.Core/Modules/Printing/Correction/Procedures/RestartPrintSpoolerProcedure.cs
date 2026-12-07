using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Printing.Correction.Procedures;

/// <summary>
/// Reinicia o serviço de impressão (net stop + net start), sem apagar nenhum documento da fila.
/// Usado na etiquetadora quando o Windows não consegue nem listar as impressoras: em vez de mandar a unidade
/// para outro botão, o próprio fluxo reinicia o serviço e procura a etiquetadora de novo.
/// O serviço nunca fica desligado: se parar der certo, iniciar sempre é tentado.
/// </summary>
public sealed class RestartPrintSpoolerProcedure(PlatformServices platform) : IProcedure
{
    public string Id => "printing.restart-spooler";
    public string DisplayName => "Reiniciando o serviço de impressão";
    public bool RequiresElevation => true;
    public TimeSpan Timeout => PrintingConstants.ServiceTimeout * 2 + TimeSpan.FromSeconds(30);

    public async Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        var stop = await new StopPrintSpoolerProcedure(platform).ExecuteAsync(context, cancellationToken);
        context.Log($"Parar o serviço de impressão: {stop.Message}");

        var start = await new StartPrintSpoolerProcedure(platform).ExecuteAsync(context, CancellationToken.None);
        context.Log($"Iniciar o serviço de impressão: {start.Message}");

        if (!stop.IsSuccessful)
            return stop;
        if (!start.IsSuccessful)
            return start;

        await Task.Delay(PrintingConstants.SpoolerSettleDelay, cancellationToken);
        return ProcedureResult.Ok("Serviço de impressão reiniciado.");
    }
}
