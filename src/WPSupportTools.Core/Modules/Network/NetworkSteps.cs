using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Network;

/// <summary>
/// Teste da internet, no fim do "Computador lento ou travando": só mede, não altera nada e não precisa de administrador.
/// </summary>
public static class NetworkSteps
{
    internal static IReadOnlyList<IProcedure> All(PlatformServices platform) =>
    [
        new CheckLinkProcedure(platform),
        new CheckGatewayProcedure(platform),
        new CheckInternetProcedure(platform),
        new CheckUnilabServerProcedure(platform),
        new MeasureSpeedProcedure(platform),
    ];
}
