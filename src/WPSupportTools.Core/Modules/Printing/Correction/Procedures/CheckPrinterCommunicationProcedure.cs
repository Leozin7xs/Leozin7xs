using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Printing.Correction.Procedures;

/// <summary>
/// Testa se as impressoras A4 respondem: cabo USB, rede ou o computador que compartilha. Só falha, dizendo onde está o
/// problema, quando nenhuma serve; se há outra funcionando, a etapa do TSPrint decide se troca.
/// </summary>
public sealed class CheckPrinterCommunicationProcedure(PlatformServices platform) : IProcedure
{
    public string Id => "printing.communication";
    public string DisplayName => "Testando a comunicação com a impressora";
    public bool RequiresElevation => false;
    public TimeSpan Timeout => SelectTSPrintDocumentPrinterProcedure.ListTimeout + TimeSpan.FromSeconds(60);

    public async Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        IReadOnlyList<InstalledPrinter> printers;
        var listing = Task.Run(platform.Printers.List, CancellationToken.None);
        try
        {
            printers = await listing.WaitAsync(SelectTSPrintDocumentPrinterProcedure.ListTimeout, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _ = listing.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            context.Log($"Não foi possível listar as impressoras: {ex.GetType().Name}: {ex.Message}");
            return ProcedureResult.NotNeeded("Não deu para ler a lista de impressoras agora.");
        }

        var documents = printers.Where(DocumentPrinterSelector.IsPhysicalDocumentPrinter).ToList();
        if (documents.Count == 0)
            return ProcedureResult.NotNeeded("Nenhuma impressora A4 instalada neste computador.");

        // Em pausa, os documentos esperam sem erro nenhum: a fila parece normal e nada sai.
        var paused = documents.Where(p => p.IsPaused && !p.IsConnection).Select(p => p.Name).ToList();
        context.State.Set(PrintingState.Paused, paused.Count > 0);

        var states = await Task.WhenAll(documents.Select(p => PrinterLink.CheckAsync(p, platform.Network, cancellationToken)));
        var checks = documents.Zip(states).ToList();
        foreach (var (printer, state) in checks)
            context.Log($"Comunicação: '{printer.Name}' ({printer.PortAddress ?? printer.DiscoveredAddress ?? printer.ServerName ?? printer.PortName}): {state}" +
                        $"{(printer.IsOffline ? "; o Windows a marca como offline" : "")}.");

        // Responde em rede, mas não imprime: sem o Windows reclamar, pode ser só uma porta diferente das comuns.
        var down = checks.Where(c => c.Second.IsDown() || c.Second == PrinterLinkState.AnswersButDoesNotPrint && c.First.IsOffline).ToList();
        PrintingState.SetWithoutCommunication(context.State, down.Select(c => c.First.Name));

        if (down.Count == checks.Count)
        {
            var (printer, state) = down.FirstOrDefault(c => c.First.IsDefault, down[0]);
            var finding = Explain(printer, state);
            context.State.Findings.Add(finding);
            return ProcedureResult.Fail($"{finding.Title} ({printer.Name}).");
        }

        var falseOffline = checks.Where(c => c.First.IsOffline && !c.First.IsConnection && c.Second == PrinterLinkState.Connected)
            .Select(c => c.First.Name).ToList();
        context.State.Set(PrintingState.FalseOffline, falseOffline.Count > 0);
        if (paused.Count > 0)
            return ProcedureResult.Ok($"{string.Join(", ", paused)}: a fila está em pausa no Windows.");
        if (falseOffline.Count > 0)
            return ProcedureResult.Ok($"{string.Join(", ", falseOffline)}: responde, mas o Windows a marcou como offline.");

        var answered = checks.Where(c => c.Second == PrinterLinkState.Connected).Select(c => c.First.Name).ToList();
        var silent = down.Count > 0 ? $" Sem resposta: {string.Join(", ", down.Select(c => c.First.Name))}." : "";
        return answered.Count > 0
            ? ProcedureResult.Ok($"Respondeu: {string.Join(", ", answered)}.{silent}")
            : ProcedureResult.NotNeeded($"Não deu para confirmar a ligação; vale o que o Windows informa.{silent}");
    }

    /// <summary>O que houve e o que fazer, em palavras para a funcionária.</summary>
    private static Finding Explain(InstalledPrinter printer, PrinterLinkState state)
    {
        const string support = "Se continuar, chame o suporte: o endereço dela na rede pode ter mudado.";
        var (title, advice) = state switch
        {
            PrinterLinkState.Unplugged =>
                ("A impressora está desligada ou com o cabo solto", "Ligue a impressora, confira o cabo USB e teste de novo."),
            PrinterLinkState.ThisComputerWithoutNetwork =>
                ("Este computador está sem rede", "A impressora precisa da rede. Confira o cabo de rede ou o Wi-Fi e teste de novo."),
            PrinterLinkState.SharingComputerOff =>
                ("O computador que compartilha a impressora não respondeu", "Veja se esse computador está ligado e teste de novo."),
            PrinterLinkState.AnswersButDoesNotPrint =>
                ("A impressora não está aceitando impressão", $"Desligue e ligue a impressora e teste de novo. {support}"),
            _ =>
                ("A impressora não responde na rede", $"Veja se ela está ligada e teste de novo. {support}"),
        };
        return new Finding(FindingLevel.Problem, Finding.ComputerArea, title, $"{advice}\nImpressora: {printer.Name}");
    }
}
