using WPSupportTools.Core.Modules.Unilab;
using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Printing;

/// <summary>
/// O TSPrint que esta unidade usa está aberto? Com um só no PC (o antigo ou o de dentro do UniLab novo), é ele. Com os
/// dois, serve o que estiver aberto, menos quando a unidade trabalha no UniLab antigo: aí precisa ser o TSPrint antigo,
/// a não ser que o do UniLab novo já puxe as impressões do mesmo usuário (os dois juntos imprimiriam em dobro).
/// </summary>
/// <param name="Installed">Há algum TSPrint neste computador.</param>
/// <param name="UsesLegacy">O que falta abrir é o antigo (o app abre); senão, o UniLab novo (o app só avisa).</param>
/// <param name="CloudOpen">O UniLab novo está aberto.</param>
internal sealed record TSPrintSituation(bool Installed, bool IsOpen, bool UsesLegacy, bool CloudOpen = false)
{
    public static TSPrintSituation Assess(PlatformServices platform, ProcedureContext context)
    {
        var legacyOpen = platform.Processes.FindInCurrentSession(PrintingConstants.TSPrintProcessName).Count > 0;
        var hasLegacy = legacyOpen || BothTSPrints.HasLegacy(platform, context) ||
                        PrintingConstants.TSPrintExecutablePath is { } path && platform.Processes.FileExists(path);
        if (!UnilabCloud.IsInstalled(platform))
        {
            context.Log($"TSPrint: {(legacyOpen ? "aberto" : hasLegacy ? "fechado" : "não encontrado neste computador")}.");
            return new TSPrintSituation(hasLegacy, legacyOpen, UsesLegacy: true);
        }

        var unilab = platform.Processes.FindInCurrentSession(UnilabCloud.ProcessName);
        // Sem acesso ao caminho do executável não dá para separar o novo do antigo: conta como o novo.
        var cloudOpen = unilab.Any(p => p.Path is null || ConfigureUnilabProcedure.IsCloud(p.Path));
        var oldUnilabOpen = unilab.Any(p => p.Path is not null && !ConfigureUnilabProcedure.IsCloud(p.Path));
        var license = ReadLicense(platform, context);

        var usesLegacy = hasLegacy && (license is null || oldUnilabOpen && !(cloudOpen && SameUser(platform, context, license)));
        var open = usesLegacy ? legacyOpen : cloudOpen || legacyOpen;
        context.Log($"TSPrint: UniLab novo {(cloudOpen ? "aberto" : "fechado")}{(license is null ? " (sem licença)" : "")}, " +
                    $"UniLab antigo {(oldUnilabOpen ? "aberto" : "fechado")}, " +
                    $"TSPrint antigo {(legacyOpen ? "aberto" : hasLegacy ? "fechado" : "não existe")}; " +
                    $"a unidade usa o {(usesLegacy ? "antigo" : "do UniLab novo")}.");
        return new TSPrintSituation(true, open, usesLegacy, cloudOpen);
    }

    private static string? ReadLicense(PlatformServices platform, ProcedureContext context)
    {
        try
        {
            return UnilabCloud.LicenseOf(platform.Unilab.ReadCloudConfig());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Log($"UniLab novo: não foi possível ler a configuração ({ex.Message}).");
            return null;
        }
    }

    private static bool SameUser(PlatformServices platform, ProcedureContext context, string license)
    {
        try
        {
            return string.Equals(TSPrintServerSettings.ConfiguredRdpUser(platform.TSPrintConfig.ReadGeneralConfig()),
                UnilabCloud.RdpUser(license), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            context.Log($"TSPrint antigo: não foi possível ler o usuário ({ex.Message}).");
            return true;   // na dúvida, não arrisca imprimir em dobro
        }
    }
}
