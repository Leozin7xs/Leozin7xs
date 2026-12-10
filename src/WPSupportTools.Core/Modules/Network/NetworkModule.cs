using WPSupportTools.Core.Execution;
using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Network;

/// <summary>Botão "Testar a internet": só mede, não altera nada e não precisa de administrador.</summary>
public static class NetworkModule
{
    public const string TestId = "network.test";

    public static SupportModule Definition { get; } = new(
        Id: "network",
        DisplayName: "Internet",
        Actions:
        [
            new SupportAction(
                Title: "Testar a internet",
                Description: "Mede a internet neste computador e mostra onde está o problema.",
                Kind: SupportActionKind.Diagnostico,
                SequenceId: TestId,
                IconGlyph: "",
                ResolvedText: "Tudo certo",
                NotResolvedText: "Continua com problema — chamar suporte"),
        ]);

    public static MaintenanceSequence CreateTest() => CreateTest(PlatformServices.Windows);

    internal static MaintenanceSequence CreateTest(PlatformServices platform) => new(
        TestId, "Testando a internet…", Steps(platform))
    {
        Diagnosis = new DiagnosisTexts(Finding.NetworkArea, "A internet está funcionando bem",
            "Se algum site ou programa continua com problema, chame o suporte."),
    };

    /// <summary>Etapas de rede, também usadas no fim do "Computador lento ou travando".</summary>
    internal static IReadOnlyList<IProcedure> Steps(PlatformServices platform) =>
    [
        new CheckLinkProcedure(platform),
        new CheckGatewayProcedure(platform),
        new CheckInternetProcedure(platform),
        new CheckUnilabServerProcedure(platform),
        new MeasureSpeedProcedure(platform),
    ];
}
