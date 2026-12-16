using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Printing.Correction.Procedures;

/// <summary>
/// Impressora que responde, mas o Windows marcou como offline: volta para online. Confere de novo quais são, em vez de
/// receber nomes da interface.
/// </summary>
public sealed class BringPrinterOnlineProcedure(PlatformServices platform) : IProcedure
{
    internal static TimeSpan RefreshDelay { get; set; } = TimeSpan.FromSeconds(1);
    private const int Refreshes = 5;

    public string Id => "printing.bring-online";
    public string DisplayName => "Voltando a impressora para online";
    public bool RequiresElevation => true;
    public TimeSpan Timeout => TimeSpan.FromSeconds(90);

    public async Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        if (platform.Online is not { } online)
            return ProcedureResult.NotNeeded("Não necessário.");

        var pending = await PrinterLink.FindFalseOfflineAsync(platform, cancellationToken);
        if (pending.Count == 0)
            return ProcedureResult.Ok("O Windows já voltou a impressora para online.");
        var names = pending.Select(p => p.Name).ToList();

        // Na segunda vez, o ajuste em impressora de rede vai além (ver WindowsPrinterOnline).
        for (var attempt = 0; attempt < 2; attempt++)
        {
            foreach (var printer in pending)
                context.Log($"'{printer.Name}': {(online.BringOnline(printer) ? "voltada para online" : "nada para ajustar")}.");
            for (var i = 0; i < Refreshes; i++)
            {
                await Task.Delay(RefreshDelay, cancellationToken);
                pending = platform.Printers.List().Where(p => p.IsOffline && names.Contains(p.Name)).ToList();
                if (pending.Count == 0)
                    return ProcedureResult.Ok($"{string.Join(", ", names)}: de volta para online.");
            }
        }

        // Com outra impressora funcionando, a etapa do TSPrint ainda pode resolver.
        var left = string.Join(", ", pending.Select(p => p.Name));
        return platform.Printers.List().Any(p => DocumentPrinterSelector.IsPhysicalDocumentPrinter(p) && !p.IsOffline && p.Problem is null)
            ? ProcedureResult.Ok($"{left}: o Windows ainda a mostra como offline.")
            : ProcedureResult.Fail($"A impressora {left} responde, mas o Windows continua mostrando como offline. " +
                                   "Reinicie o computador e tente de novo. Se continuar, chame o suporte.");
    }
}
