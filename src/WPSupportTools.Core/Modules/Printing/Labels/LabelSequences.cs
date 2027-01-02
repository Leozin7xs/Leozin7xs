using WPSupportTools.Core.Modules.Printing.Correction;
using WPSupportTools.Core.Modules.Printing.Correction.Procedures;
using WPSupportTools.Core.Modules.Printing.Labels.Procedures;
using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Printing.Labels;

/// <summary>Sequências do botão "Problema na etiquetadora".</summary>
public static class LabelSequences
{
    public const string NotPrintingId = "labels.not-printing";
    public const string MisconfiguredId = "labels.misconfigured";

    public static MaintenanceSequence CreateNotPrinting() => CreateNotPrinting(PlatformServices.Windows);

    public static MaintenanceSequence CreateMisconfigured() => CreateMisconfigured(PlatformServices.Windows);

    /// <summary>
    /// "Não sai nada": localizar a Zebra (avisa se estiver desligada), ver a fila dela;
    /// se travada → cancelar, reiniciar spooler, conferir; garantir que o TSPrint imprime etiquetas nessa Zebra;
    /// TSPrint aberto.
    /// No fim, etiqueta de teste: se ela sai mas a do UniLab não, o problema está no TSPrint/UniLab.
    /// </summary>
    internal static MaintenanceSequence CreateNotPrinting(PlatformServices platform) => new(
        NotPrintingId,
        "Verificando a etiquetadora…",
        [
            new LocateLabelPrinterProcedure(platform),
            // Windows sem conseguir listar as impressoras: reinicia o serviço aqui mesmo e procura de novo.
            new ConditionalProcedure(new RestartPrintSpoolerProcedure(platform), LabelState.OnlyIfSpoolerHung),
            new ConditionalProcedure(new LocateLabelPrinterProcedure(platform, again: true), LabelState.OnlyIfSpoolerHung),
            .. ClearQueue(platform),
            new ConfigureTSPrintServerProcedure(platform),
            new SelectTSPrintLabelPrinterProcedure(platform),
            new CheckTSPrintProcedure(platform),
            new ConditionalProcedure(new StartTSPrintProcedure(platform), PrintingFixSequence.OnlyIfTSPrintClosed),
            // Só agora, com a fila já limpa: antes disso, soltaria as etiquetas antigas que estavam esperando.
            new ConditionalProcedure(new BringPrinterOnlineProcedure(platform, zebras: true), PrintingState.OnlyIfHeldByWindows),
            new PrintTestLabelProcedure(platform),
            new ConfirmTSPrintOpenProcedure(platform),
        ],
        transferableStateKeys: [PrintingState.TargetPrinters]);

    /// <summary>
    /// "Sai desconfigurada": localizar a Zebra, destravar a fila dela, conferir/corrigir tamanho e orientação,
    /// calibrar, garantir que o TSPrint imprime etiquetas nessa Zebra e imprimir etiqueta de teste.
    /// </summary>
    internal static MaintenanceSequence CreateMisconfigured(PlatformServices platform) => new(
        MisconfiguredId,
        "Ajustando a etiquetadora…",
        [
            new LocateLabelPrinterProcedure(platform),
            new ConditionalProcedure(new RestartPrintSpoolerProcedure(platform), LabelState.OnlyIfSpoolerHung),
            new ConditionalProcedure(new LocateLabelPrinterProcedure(platform, again: true), LabelState.OnlyIfSpoolerHung),
            // Fila parada: a calibração e a etiqueta de teste ficariam esperando atrás do documento travado.
            .. ClearQueue(platform),
            new CheckLabelSizeProcedure(platform),
            new ConditionalProcedure(new FixLabelSizeProcedure(platform),
                s => s.IsSet(LabelState.SizeNeedsFix) ? null : "Não necessário: o tamanho já está no padrão."),
            new ConditionalProcedure(new BringPrinterOnlineProcedure(platform, zebras: true), PrintingState.OnlyIfHeldByWindows),
            new CalibrateLabelPrinterProcedure(platform),
            new ConfigureTSPrintServerProcedure(platform),
            new SelectTSPrintLabelPrinterProcedure(platform),
            new CheckTSPrintProcedure(platform),
            new ConditionalProcedure(new StartTSPrintProcedure(platform, optional: true), PrintingFixSequence.OnlyIfTSPrintClosed),
            new PrintTestLabelProcedure(platform),
            new ConfirmTSPrintOpenProcedure(platform),
        ],
        transferableStateKeys: [PrintingState.TargetPrinters]);

    /// <summary>Na etiquetadora, qualquer documento parado conta: a etiqueta sai em segundos.</summary>
    private static IProcedure[] ClearQueue(PlatformServices platform) =>
    [
        new CheckPrintQueueProcedure(platform, LabelPrinter, anyPendingJobIsStuck: true),
        new ConditionalProcedure(new CancelStuckJobsProcedure(platform), PrintingFixSequence.OnlyIfQueueStuck),
        new ConditionalProcedure(new StopPrintSpoolerProcedure(platform), PrintingFixSequence.OnlyIfQueueStuck),
        new ConditionalProcedure(new ClearSpoolFilesProcedure(platform), PrintingFixSequence.OnlyIfQueueStuck),
        new ConditionalProcedure(new StartPrintSpoolerProcedure(platform), PrintingFixSequence.OnlyIfQueueStuck),
        new ConditionalProcedure(new CancelStuckJobsProcedure(platform, afterRestart: true), PrintingFixSequence.OnlyIfQueueStuck),
        // Compartilhada por outro computador e a fila não limpou: exclui e conecta de novo, como o técnico.
        new ConditionalProcedure(new ReconnectSharedPrinterProcedure(platform), PrintingFixSequence.OnlyIfQueueStuck),
        new ConditionalProcedure(new RecheckPrintQueueProcedure(platform), PrintingFixSequence.OnlyIfQueueStuck),
    ];

    private static string? LabelPrinter(RunState state) => state.GetText(LabelState.PrinterName);
}
