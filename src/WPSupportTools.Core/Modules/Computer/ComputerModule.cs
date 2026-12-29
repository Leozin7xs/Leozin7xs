using WPSupportTools.Core.Execution;
using WPSupportTools.Core.Modules.Network;
using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Computer;

/// <summary>
/// Botão "Computador lento ou travando": procura a causa, limpa os temporários e testa a internet.
/// Não remove programas, não fecha nada e não reinicia sozinho.
/// </summary>
public static class ComputerModule
{
    public const string SlowId = "computer.slow";

    public static SupportModule Definition { get; } = new(
        Id: "computer",
        DisplayName: "Computador",
        Actions:
        [
            new SupportAction(
                Title: "Computador lento ou travando",
                Description: "Limpa o computador e testa a internet. Use também se a internet estiver ruim.",
                Kind: SupportActionKind.Diagnostico,
                SequenceId: SlowId,
                IconGlyph: "",
                ResolvedText: "Melhorou",
                NotResolvedText: "Continua lento, chamar o suporte"),
        ]);

    public static MaintenanceSequence CreateSlow() => CreateSlow(PlatformServices.Windows);

    internal static MaintenanceSequence CreateSlow(PlatformServices platform) => new(
        SlowId, "Vendo por que o computador está lento…",
        [
            new CheckUptimeProcedure(platform),
            new CheckMemoryProcedure(platform),
            new CheckLoadProcedure(platform),
            new CleanUserTempProcedure(platform),
            new CleanWindowsTempProcedure(platform),
            new CheckDiskProcedure(platform),   // depois da limpeza: conta o espaço que sobrou
            .. NetworkSteps.All(platform),
        ])
    {
        Diagnosis = new DiagnosisTexts(Finding.ComputerArea, "Não achei nada de errado neste computador",
            "Se continuar lento, chame o suporte."),
    };
}
