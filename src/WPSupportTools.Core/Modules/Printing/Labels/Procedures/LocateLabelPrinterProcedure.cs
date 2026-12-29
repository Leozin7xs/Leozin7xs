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
    public TimeSpan Timeout => ListTimeout + ProbeWait + TimeSpan.FromSeconds(30);

    /// <summary>Quanto esperar as filas entregarem o comando de teste, quando há várias Zebras possíveis.</summary>
    internal static TimeSpan ProbeWait { get; set; } = TimeSpan.FromSeconds(8);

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

        printers = await WithoutFalseOfflineAsync(context, printers, cancellationToken);
        var choice = LabelPrinterSelector.Select(printers, tsprintLabelPrinter, lastWorking);
        if (choice.Printer is null && choice.Candidates.Count > 1)
            return await SeveralAsync(context, choice, tsprintLabelPrinter, cancellationToken);
        if (choice.Printer is null || choice.Language is null)
            return ProcedureResult.Fail(choice.Message);

        context.Log(choice.Message);
        platform.LabelMemory?.Chosen(choice.Printer.Name);
        SetTargets(context, choice.Printer, []);
        return ProcedureResult.Ok($"{choice.Printer.Name} ({choice.Language.Value.ToString().ToUpperInvariant()}).");
    }

    /// <summary>
    /// Várias Zebras e nenhuma regra decide: manda para cada uma um comando que não imprime e vê quais filas
    /// entregam (o aparelho está conectado). Uma só → é ela. Mais de uma, ou nenhuma (fila parada, aparelho
    /// desligado...) → ajusta todas; o TSPrint fica com a dele, a padrão do Windows ou a primeira.
    /// </summary>
    private async Task<ProcedureResult> SeveralAsync(
        ProcedureContext context, LabelPrinterChoice choice, string? tsprintLabelPrinter, CancellationToken cancellationToken)
    {
        context.Log(choice.Message);
        var candidates = choice.Candidates;
        var responding = await ProbeAsync(context, candidates, cancellationToken);

        if (responding.Count == 1)
        {
            var only = responding[0];
            context.Log($"Etiquetadora: {only.Name} (a única que respondeu).");
            platform.LabelMemory?.Chosen(only.Name);
            SetTargets(context, only, []);
            return ProcedureResult.Ok($"{only.Name} ({LanguageText(only)}), a única que respondeu.");
        }

        var pool = responding.Count > 1 ? responding : candidates;
        var main = pool.FirstOrDefault(p => !string.IsNullOrWhiteSpace(tsprintLabelPrinter) &&
                                            string.Equals(p.Name.Trim(), tsprintLabelPrinter.Trim(), StringComparison.OrdinalIgnoreCase))
                   ?? pool.FirstOrDefault(p => p.IsDefault)
                   ?? pool.OrderBy(p => p.UsbConnected == false).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).First();
        var others = pool.Where(p => p != main).ToList();

        context.Log($"Etiquetadoras ajustadas: {string.Join(", ", pool.Select(p => p.Name))} (o TSPrint fica com '{main.Name}').");
        SetTargets(context, main, others);
        return ProcedureResult.Ok(
            $"{pool.Count} etiquetadoras {(responding.Count > 1 ? "responderam" : "possíveis, nenhuma respondeu")}: " +
            $"{string.Join(", ", pool.Select(p => p.Name))}. Todas serão ajustadas.");
    }

    private static void SetTargets(ProcedureContext context, InstalledPrinter main, IReadOnlyList<InstalledPrinter> others)
    {
        context.State.SetText(LabelState.PrinterName, main.Name);
        context.State.SetText(LabelState.Language, ZebraModel.LanguageOf(main.DriverName)!.Value.ToString());
        context.State.SetText(LabelState.OtherPrinters,
            string.Join("\n", others.Select(p => $"{p.Name}\t{ZebraModel.LanguageOf(p.DriverName)}")));

        var paused = others.Prepend(main).Where(p => p.IsPaused && !p.IsConnection).Select(p => p.Name).ToList();
        if (paused.Count > 0)
            context.Log($"Fila em pausa no Windows: {string.Join(", ", paused)}.");
        context.State.Set(PrintingState.Paused, paused.Count > 0);
    }

    /// <summary>
    /// Zebra que responde, mas o Windows marca como offline, conta como ligada; uma etapa adiante volta ela para online.
    /// </summary>
    private async Task<IReadOnlyList<InstalledPrinter>> WithoutFalseOfflineAsync(
        ProcedureContext context, IReadOnlyList<InstalledPrinter> printers, CancellationToken cancellationToken)
    {
        if (platform.Online is null || !printers.Any(p => p.IsOffline && ZebraModel.LanguageOf(p.DriverName) is not null))
            return printers;
        var answering = (await PrinterLink.FindFalseOfflineAsync(platform, cancellationToken))
            .Where(p => ZebraModel.LanguageOf(p.DriverName) is not null).Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        context.State.Set(PrintingState.FalseOffline, answering.Count > 0);
        if (answering.Count == 0)
            return printers;
        context.Log($"Responde, mas o Windows marca como offline: {string.Join(", ", answering)}.");
        return printers.Select(p => answering.Contains(p.Name) ? p with { IsOffline = false } : p).ToList();
    }

    private static string LanguageText(InstalledPrinter printer) =>
        ZebraModel.LanguageOf(printer.DriverName)!.Value.ToString().ToUpperInvariant();

    /// <summary>As que entregaram o comando de teste (fila vazia depois de enviar).</summary>
    private async Task<List<InstalledPrinter>> ProbeAsync(
        ProcedureContext context, IReadOnlyList<InstalledPrinter> candidates, CancellationToken cancellationToken)
    {
        var sent = new List<InstalledPrinter>();
        foreach (var printer in candidates)
        {
            try
            {
                platform.Raw.Send(printer.Name, "WP Support Tools - teste de conexão",
                    ZebraModel.ProbeCommand(ZebraModel.LanguageOf(printer.DriverName)!.Value));
                sent.Add(printer);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                context.Log($"'{printer.Name}': não aceitou o comando de teste ({ex.Message}).");
            }
        }

        var deadline = DateTime.UtcNow + ProbeWait;
        var responding = new List<InstalledPrinter>();
        while (true)
        {
            IReadOnlyList<PrintJobInfo> jobs;
            try
            {
                jobs = platform.PrintQueue.ReadJobs();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                context.Log($"Não foi possível ler as filas para ver qual etiquetadora respondeu ({ex.Message}).");
                return [];
            }

            responding = sent.Where(p => !jobs.Any(j => string.Equals(j.PrinterName, p.Name, StringComparison.OrdinalIgnoreCase))).ToList();
            if (responding.Count == sent.Count || DateTime.UtcNow >= deadline)
                break;
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
        }

        foreach (var printer in sent)
            context.Log($"'{printer.Name}': {(responding.Contains(printer) ? "respondeu" : "não respondeu (documento parado na fila)")}.");
        return responding;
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
