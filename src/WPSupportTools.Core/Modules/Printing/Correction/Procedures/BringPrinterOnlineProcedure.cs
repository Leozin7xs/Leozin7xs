using WPSupportTools.Core.Modules.Printing.Labels;
using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Printing.Correction.Procedures;

/// <summary>
/// Quando é o próprio Windows que segura a impressão: tira a fila da pausa e volta para online a impressora que responde
/// mas está marcada como offline. Confere de novo quais são, em vez de receber nomes da interface.
/// </summary>
/// <param name="zebras">Verdadeiro no botão da etiquetadora: só mexe nas Zebras. Falso: a pausa só sai das impressoras A4.</param>
public sealed class BringPrinterOnlineProcedure(PlatformServices platform, bool zebras = false) : IProcedure
{
    internal static TimeSpan RefreshDelay { get; set; } = TimeSpan.FromSeconds(1);
    private const int Refreshes = 5;

    public string Id => "printing.bring-online";
    public string DisplayName => "Liberando a impressora no Windows";
    public bool RequiresElevation => true;
    public TimeSpan Timeout => TimeSpan.FromSeconds(90);

    public async Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        if (platform.Online is not { } online)
            return ProcedureResult.NotNeeded("Não necessário.");

        var paused = platform.Printers.List().Where(p => p.IsPaused && !p.IsConnection &&
            (zebras ? IsZebra(p) : DocumentPrinterSelector.IsPhysicalDocumentPrinter(p))).ToList();
        var offline = (await PrinterLink.FindFalseOfflineAsync(platform, cancellationToken)).Where(p => !zebras || IsZebra(p)).ToList();
        var pending = paused.UnionBy(offline, p => p.Name).ToList();
        if (pending.Count == 0)
            return ProcedureResult.Ok("O Windows já liberou a impressora.");
        var names = pending.Select(p => p.Name).ToList();

        // Na segunda vez, o ajuste em impressora de rede vai além (ver WindowsPrinterOnline).
        for (var attempt = 0; attempt < 2; attempt++)
        {
            foreach (var printer in pending)
            {
                if (printer.IsPaused)
                    context.Log($"'{printer.Name}': {(online.Resume(printer) ? "tirada da pausa" : "o Windows não aceitou tirar da pausa")}.");
                if (offline.Any(p => p.Name == printer.Name))
                    context.Log($"'{printer.Name}': {(online.BringOnline(printer) ? "voltada para online" : "nada para ajustar")}.");
            }
            for (var i = 0; i < Refreshes; i++)
            {
                await Task.Delay(RefreshDelay, cancellationToken);
                pending = platform.Printers.List().Where(p => names.Contains(p.Name) &&
                    (p.IsPaused && paused.Any(x => x.Name == p.Name) || p.IsOffline && offline.Any(x => x.Name == p.Name))).ToList();
                if (pending.Count == 0)
                    return ProcedureResult.Ok(Done(paused, offline));
            }
        }

        // Com outra impressora funcionando, a etapa do TSPrint ainda pode resolver.
        var left = string.Join(", ", pending.Select(p => p.Name));
        var state = pending.Any(p => p.IsPaused) ? "em pausa" : "como offline";
        return !zebras && platform.Printers.List().Any(p =>
                DocumentPrinterSelector.IsPhysicalDocumentPrinter(p) && !p.IsOffline && !p.IsPaused && p.Problem is null)
            ? ProcedureResult.Ok($"{left}: o Windows ainda a mostra {state}.")
            : ProcedureResult.Fail($"A impressora {left} responde, mas o Windows continua mostrando {state}. " +
                                   "Reinicie o computador e tente de novo. Se continuar, chame o suporte.");
    }

    private static bool IsZebra(InstalledPrinter printer) => ZebraModel.LanguageOf(printer.DriverName) is not null;

    private static string Done(IReadOnlyList<InstalledPrinter> paused, IReadOnlyList<InstalledPrinter> offline) =>
        string.Join(" ", new[]
        {
            paused.Count > 0 ? $"{string.Join(", ", paused.Select(p => p.Name))}: tirada da pausa." : "",
            offline.Count > 0 ? $"{string.Join(", ", offline.Select(p => p.Name))}: de volta para online." : "",
        }.Where(t => t.Length > 0));
}
