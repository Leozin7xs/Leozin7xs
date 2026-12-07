using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Printing.Labels.Procedures;

/// <summary>
/// Localiza a etiquetadora Zebra e confere se está ligada. Somente leitura.
/// Se o Windows não conseguir listar as impressoras (serviço de impressão travado), a primeira passagem não falha:
/// marca <see cref="LabelState.SpoolerHung"/> para o fluxo reiniciar o serviço e procurar de novo
/// (<paramref name="again"/>). Só a segunda passagem falha.
/// </summary>
public sealed class LocateLabelPrinterProcedure(PlatformServices platform, bool again = false) : IProcedure
{
    /// <summary>Quanto esperar o Windows listar as impressoras (com o spooler travado ele pode não responder nunca).</summary>
    internal static TimeSpan ListTimeout { get; set; } = TimeSpan.FromSeconds(20);

    public const string SpoolerNotRespondingMessage =
        "O serviço de impressão do Windows travou e não respondeu ao listar as impressoras. " +
        "Reinicie o computador e tente de novo. Se continuar, chame o técnico.";

    public string Id => again ? "labels.locate-again" : "labels.locate";
    public string DisplayName => again ? "Localizando a etiquetadora de novo" : "Localizando a etiquetadora";
    public bool RequiresElevation => false;
    public TimeSpan Timeout => ListTimeout + TimeSpan.FromSeconds(10);

    public async Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        IReadOnlyList<InstalledPrinter> printers;
        var listing = Task.Run(platform.Printers.List, CancellationToken.None);
        try
        {
            printers = await listing.WaitAsync(ListTimeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            _ = listing.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            context.Log("O Windows não respondeu ao listar as impressoras.");
            return SpoolerHung(context, SpoolerNotRespondingMessage, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Com a fila travada o Windows às vezes dá erro em vez de demorar (ex.: ManagementException do WMI).
            context.Log($"Erro do Windows ao listar as impressoras: {ex.GetType().Name}: {ex.Message}");
            return SpoolerHung(context,
                "O Windows deu erro ao listar as impressoras: o serviço de impressão parece travado. " +
                "Reinicie o computador e tente de novo. Se continuar, chame o técnico.",
                $"{ex.GetType().Name}: {ex.Message}");
        }

        if (platform.Printers.LastNote is { } note)
            context.Log(note);

        foreach (var zebra in printers.Where(p => ZebraModel.LanguageOf(p.DriverName) is not null))
            context.Log($"Zebra instalada: '{zebra.Name}' (driver {zebra.DriverName}, porta {zebra.PortName}" +
                        $"{(zebra.PortAddress is null ? "" : $" → {zebra.PortAddress}")}, " +
                        $"{(zebra.IsOffline ? "offline" : "online")}{(zebra.IsDefault ? ", padrão" : "")}" +
                        $"{(zebra.UsbConnected switch { true => ", USB conectada", false => ", porta USB sem aparelho", _ => "" })}).");

        var tsprintLabelPrinter = ReadTSPrintLabelPrinter(context);

        var lastWorking = platform.LabelMemory?.LastWorking;
        if (lastWorking is not null)
            context.Log($"Última etiquetadora que funcionou neste computador: '{lastWorking}'.");

        var choice = LabelPrinterSelector.Select(printers, tsprintLabelPrinter, lastWorking);
        if (choice.Printer is null || choice.Language is null)
            return ProcedureResult.Fail(choice.Message);

        context.Log(choice.Message);
        platform.LabelMemory?.Chosen(choice.Printer.Name);
        context.State.SetText(LabelState.PrinterName, choice.Printer.Name);
        context.State.SetText(LabelState.Language, choice.Language.Value.ToString());
        return ProcedureResult.Ok($"{choice.Printer.Name} ({choice.Language.Value.ToString().ToUpperInvariant()}).");
    }

    /// <summary>
    /// Serviço de impressão travado: na primeira passagem segue para o reinício; depois dele, falha com a orientação.
    /// </summary>
    private ProcedureResult SpoolerHung(ProcedureContext context, string failure, string? detail)
    {
        if (again)
            return ProcedureResult.Fail(failure, detail);

        context.State.Set(LabelState.SpoolerHung, true);
        return ProcedureResult.Ok("O serviço de impressão não respondeu. Vou reiniciá-lo e procurar a etiquetadora de novo.");
    }

    /// <summary>
    /// Etiquetadora configurada no TSPrint: no PC com o UniLab novo, a do TSPrint embutido nele (config.json);
    /// senão (ou se ele não tiver), a do TSPrint antigo. Qualquer problema na leitura só é registrado (não é falha).
    /// </summary>
    private string? ReadTSPrintLabelPrinter(ProcedureContext context)
    {
        if (Unilab.UnilabCloud.IsInstalled(platform))
        {
            try
            {
                var cloud = Unilab.UnilabCloud.PrinterOf(platform.Unilab.ReadCloudConfig(), PrintingConstants.TSPrintLabelFolders);
                context.Log(cloud is null
                    ? "TSPrint do UniLab: nenhuma impressora de etiquetas configurada."
                    : $"TSPrint do UniLab: etiquetas vão para '{cloud}'.");
                if (cloud is not null)
                    return cloud;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                context.Log($"TSPrint do UniLab: não foi possível ler a configuração ({ex.Message}).");
            }
        }

        try
        {
            var config = platform.TSPrintConfig.ReadPrinterConfig();
            if (config is null)
            {
                context.Log($"TSPrint: arquivo de impressoras não encontrado ({PrintingConstants.TSPrintPrinterConfigPath}).");
                return null;
            }

            var name = TSPrintLabelPrinter.From(config);
            context.Log(name is null
                ? "TSPrint: nenhuma impressora de etiquetas configurada (ou formato não reconhecido)."
                : $"TSPrint: etiquetas vão para '{name}'.");
            return name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Log($"TSPrint: não foi possível ler o arquivo de impressoras ({ex.Message}).");
            return null;
        }
    }
}
