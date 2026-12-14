using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Printing.Labels.Procedures;

/// <summary>Calibra a etiquetadora (mesmo efeito do botão "Calibrate" do driver).</summary>
public sealed class CalibrateLabelPrinterProcedure(PlatformServices platform) : IProcedure
{
    public string Id => "labels.calibrate";
    public string DisplayName => "Calibrando a etiquetadora";
    public bool RequiresElevation => false;

    public Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        var targets = LabelState.Targets(context.State);
        if (targets.Count == 0)
            throw new InvalidOperationException("Etiquetadora não localizada.");

        foreach (var (printer, language) in targets)
        {
            platform.Raw.Send(printer, "WP Support Tools - calibração", ZebraModel.CalibrationCommand(language));
            context.Log($"Comando de calibração ({language}) enviado para '{printer}'.");
        }
        return Task.FromResult(ProcedureResult.Ok(targets.Count == 1
            ? "Calibração enviada. A etiquetadora vai avançar algumas etiquetas."
            : $"Calibração enviada para as {targets.Count} etiquetadoras."));
    }
}
