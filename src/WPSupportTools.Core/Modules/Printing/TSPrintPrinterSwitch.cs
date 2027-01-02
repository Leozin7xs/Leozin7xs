using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Printing;

/// <summary>
/// Altera a configuração do TSPrint com segurança: fecha o TSPrint (para ele não regravar o arquivo antigo),
/// grava e reabre o TSPrint se ele estava aberto.
/// </summary>
internal sealed class TSPrintPrinterSwitch(
    PlatformServices platform,
    string? executablePath,
    string processName = PrintingConstants.TSPrintProcessName,
    Func<RunningProcess, bool>? isTarget = null,
    string appName = "TSPrint")
{
    /// <summary>Para o UniLab novo: o TSPrint é embutido nele, então quem fecha e reabre é o UniLab.</summary>
    public static TSPrintPrinterSwitch ForUnilabCloud(PlatformServices platform) =>
        new(platform, Unilab.UnilabCloud.Executable, Unilab.UnilabCloud.ProcessName,
            p => Unilab.ConfigureUnilabProcedure.IsCloud(p.Path), "UniLab");

    private IReadOnlyList<RunningProcess> Running() =>
        platform.Processes.FindInCurrentSession(processName).Where(p => isTarget?.Invoke(p) ?? true).ToList();

    public static TimeSpan MaxDuration =>
        PrintingConstants.TSPrintCloseTimeout + PrintingConstants.TSPrintStartTimeout + TimeSpan.FromSeconds(10);

    /// <summary>Troca a impressora no arquivo de impressoras. <paramref name="what"/>: "as etiquetas", "os documentos A4".</summary>
    public Task<ProcedureResult> ApplyAsync(
        ProcedureContext context, string updatedConfig, string what, string printer, CancellationToken cancellationToken) =>
        ApplyAsync(context, () => platform.TSPrintConfig.WritePrinterConfig(updatedConfig),
            $"TSPrint: {what} agora vão para {printer}", cancellationToken);

    /// <summary>
    /// A pasta já está na impressora certa, mas com "Baixar" ou "Imprimir" em "Não": o TSPrint ignora os documentos dela, sem
    /// erro nenhum. Liga os dois. Null = já estavam ligados.
    /// </summary>
    public async Task<ProcedureResult?> TurnFolderOnAsync(ProcedureContext context, string config, bool cloud, string cloudFolder,
        IReadOnlyCollection<string> folders, string printer, string what, CancellationToken cancellationToken)
    {
        // Com os dois TSPrint no PC, só o que a unidade usa: os dois ligados imprimiriam em dobro.
        if (TSPrintSituation.Assess(platform, context).UsesLegacy == cloud)
            return null;

        string? updated;
        if (cloud)
        {
            // A pasta pode ter outro dos nomes aceitos ("etiqueta"): mexe na que existe.
            var folder = folders.FirstOrDefault(f => Unilab.UnilabCloud.PrinterOf(config, [f]) is not null) ?? cloudFolder;
            updated = Unilab.UnilabCloud.Apply(config, null, null, [new(folder, printer, Print: true)]) is { Changes.Count: > 0 } result ? result.Json : null;
        }
        else
        {
            updated = TSPrintFolderPrinter.WithPrintingOn(config, folders);
        }
        if (updated is null)
            return null;

        context.Log($"TSPrint{(cloud ? " do UniLab" : "")}: a pasta d{what} estava com \"Baixar\" ou \"Imprimir\" em \"Não\"; ligando.");
        var done = $"TSPrint: a impressão d{what} estava desligada na configuração e foi ligada";
        return cloud
            ? await ForUnilabCloud(platform).ApplyAsync(context, () => platform.Unilab.WriteCloudConfig(updated), done, cancellationToken)
            : await ApplyAsync(context, () => platform.TSPrintConfig.WritePrinterConfig(updated), done, cancellationToken);
    }

    /// <param name="write">Grava a configuração (com o TSPrint fechado).</param>
    /// <param name="done">Mensagem de sucesso, sem ponto final.</param>
    public async Task<ProcedureResult> ApplyAsync(
        ProcedureContext context, Action write, string done, CancellationToken cancellationToken)
    {
        var running = Running();
        foreach (var process in running)
        {
            if (!platform.Processes.Close(process.Id, PrintingConstants.TSPrintCloseTimeout))
                return ProcedureResult.Fail(
                    $"Não foi possível fechar o {appName} para alterar a configuração. Feche o {appName} e tente de novo.");
        }
        if (running.Count > 0)
            context.Log($"{appName}: fechado para gravar a configuração.");

        try
        {
            write();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (running.Count > 0)
                await ReopenAsync(cancellationToken);
            return ProcedureResult.Fail("Não foi possível gravar a configuração do TSPrint. Nada foi alterado.", ex.Message);
        }
        context.Log("TSPrint: configuração gravada (cópia da anterior em %LOCALAPPDATA%\\WPSupportTools\\Backups).");

        if (running.Count == 0)
        {
            context.State.Set(PrintingState.TSPrintRunning, false);
            return ProcedureResult.Ok($"{done}.");
        }

        var reopened = await ReopenAsync(cancellationToken);
        context.State.Set(PrintingState.TSPrintRunning, reopened);
        return reopened
            ? ProcedureResult.Ok($"{done}. {appName} reaberto.")
            : ProcedureResult.Fail($"{done}, mas o {appName} não reabriu. Abra o {appName} manualmente.");
    }

    private async Task<bool> ReopenAsync(CancellationToken cancellationToken)
    {
        if (executablePath is null || !platform.Processes.FileExists(executablePath))
            return false;

        // O TSPrint do UniLab novo é o próprio UniLab: abre sem parâmetro.
        platform.Processes.Start(executablePath,
            string.Equals(executablePath, Unilab.UnilabCloud.Executable, StringComparison.OrdinalIgnoreCase)
                ? null
                : PrintingConstants.TSPrintStartArguments);

        var deadline = platform.Now() + PrintingConstants.TSPrintStartTimeout;
        while (platform.Now() < deadline)
        {
            if (Running().Count > 0)
                return true;

            await Task.Delay(500, cancellationToken);
        }
        return false;
    }
}
