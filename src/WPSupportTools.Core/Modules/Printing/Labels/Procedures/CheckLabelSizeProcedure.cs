using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Printing.Labels.Procedures;

/// <summary>
/// Confere tamanho (50,8 × 25,4 mm), orientação (retrato) e as opções de gráficos (Clipart, impressão direta)
/// nas preferências de impressão. Somente leitura.
/// </summary>
public sealed class CheckLabelSizeProcedure(PlatformServices platform) : IProcedure
{
    public string Id => "labels.check-size";
    public string DisplayName => "Conferindo tamanho e gráficos da etiqueta";
    public bool RequiresElevation => false;

    public Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        var targets = LabelState.Targets(context.State);
        if (targets.Count == 0)
            throw new InvalidOperationException("Etiquetadora não localizada.");

        var wrong = new List<string>();
        var unknown = new List<string>();
        string? lastDescription = null;
        foreach (var (printer, _) in targets)
        {
            var data = platform.Preferences.Read(printer);
            context.Log($"Preferências de '{printer}': {Describe(data)}.");
            if (!ZebraGraphics.IsKnownLayout(data))
                unknown.Add(printer);
            if (!IsStandard(data))
            {
                wrong.Add(printer);
                lastDescription = Describe(data);
            }
        }

        context.State.Set(LabelState.SizeNeedsFix, wrong.Count > 0);

        if (unknown.Count > 0)
            context.State.Findings.Add(new Finding(FindingLevel.Attention, Finding.ComputerArea, "driver da etiquetadora desconhecido pelo app",
                "Avise o suporte: o app não conhece o driver desta etiquetadora e só ajustou o tamanho. A escuridão e os " +
                "gráficos precisam ser conferidos na mão."));

        // Driver que o app não conhece: o tamanho é conferido, mas o técnico precisa pôr os gráficos em "None" na mão.
        var manual = unknown.Count == 0 ? ""
            : $" Gráficos não conferidos em {string.Join(", ", unknown)}: driver que o app não conhece; confira na mão se está em None.";
        return Task.FromResult(ProcedureResult.Ok((wrong.Count == 0
            ? unknown.Count == 0 ? "Tamanho (50,8 × 25,4 mm) e gráficos no padrão." : "Tamanho (50,8 × 25,4 mm) no padrão."
            : targets.Count == 1
                ? $"Fora do padrão: {lastDescription}. Será corrigido."
                : $"Fora do padrão em {string.Join(", ", wrong)}. Será corrigido.") + manual));
    }

    internal static bool IsStandard(byte[] devMode) => IsStandardSize(new DevMode(devMode)) && ZebraGraphics.IsStandard(devMode);

    internal static bool IsStandardSize(DevMode devMode) =>
        Math.Abs(devMode.PaperWidth - LabelConstants.StandardWidth) <= LabelConstants.Tolerance &&
        Math.Abs(devMode.PaperLength - LabelConstants.StandardLength) <= LabelConstants.Tolerance &&
        devMode.Orientation == DevMode.OrientationPortrait;

    internal static string Describe(byte[] devMode) => $"{new DevMode(devMode).Describe()}; {ZebraGraphics.Describe(devMode)}";
}
