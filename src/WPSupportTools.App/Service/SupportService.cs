using System.ServiceProcess;
using WPSupportTools.Core;
using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Modules.Printing.Watch;
using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Service;
using WPSupportTools.Core.Telemetry;

namespace WPSupportTools.App.Service;

/// <summary>
/// Serviço do Windows "WP Support Tools" (roda como sistema, instalado pelo técnico):
/// <list type="bullet">
///   <item>executa as etapas de administrador pedidas pela interface, sem senha;</item>
///   <item>vigia a impressão e destrava o que der, sem apagar documento (<see cref="PrinterWatchdog"/>);</item>
///   <item>mede a saúde do computador e avisa o painel (<see cref="ComputerCare"/>);</item>
///   <item>avisa o painel qual é a licença do UniLab deste PC e quando foi usada (<see cref="UnilabLicenseReporter"/>);</item>
///   <item>mantém o programa atualizado com a versão aprovada para as unidades.</item>
/// </list>
/// Um único trabalho por vez: atualização nunca acontece no meio de uma manutenção.
/// </summary>
internal sealed class SupportService : ServiceBase
{
    private readonly FileAppLog _log = new(ServiceConstants.ServiceLogDirectory, "servico");
    private readonly SemaphoreSlim _maintenance = new(1, 1);
    private CancellationTokenSource? _cts;
    private Task? _pipeServer;
    private Task? _updater;
    private Task? _watchdog;
    private Task? _care;
    private Task? _license;

    public SupportService()
    {
        ServiceName = ServiceConstants.ServiceName;
        CanStop = true;
        CanShutdown = true;
    }

    protected override void OnStart(string[] args)
    {
        _log.Write(LogLevel.Info, $"Serviço iniciado ({AppInfo.Name} v{AppInfo.Version}).");
        ServiceUpdater.RemoveLeftovers(_log);

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _pipeServer = Task.Run(() => new ServicePipeServer(_log, _maintenance).RunAsync(token), token);
        _updater = Task.Run(() => new ServiceUpdater(_log, _maintenance, SignalReporter.CreateDefault(_log)).RunAsync(token), token);
        _watchdog = Task.Run(() => WatchPrintersAsync(token), token);
        _care = Task.Run(() => ComputerCare.CreateDefault(_log).RunAsync(token), token);
        _license = Task.Run(() => UnilabLicenseReporter.CreateDefault(_log, ServiceConstants.InstallDirectory).RunAsync(token), token);
    }

    /// <summary>Nunca age durante uma manutenção pedida pela unidade nem durante a atualização do programa.</summary>
    private async Task WatchPrintersAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Ao ligar o PC, deixa o Windows terminar de carregar as impressoras.
            await Task.Delay(TimeSpan.FromMinutes(2), cancellationToken);
            if (Installer.IsRunningFromInstallDirectory())
                Installer.RegisterPrinterSettingsAtLogon(_log);
            new WindowsPrinterStability(_log).Apply();
            var watchdog = new PrinterWatchdog(PlatformServices.Windows, _log);
            while (true)
            {
                if (await _maintenance.WaitAsync(0, cancellationToken))
                {
                    try
                    {
                        watchdog.Check();
                    }
                    finally
                    {
                        _maintenance.Release();
                    }
                }
                await Task.Delay(PrinterWatchdog.CheckInterval, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Serviço parando.
        }
        catch (Exception ex)
        {
            _log.Write(LogLevel.Error, $"Vigia da impressão parou: {ex.GetType().Name}: {ex.Message}");
        }
    }

    protected override void OnStop() => StopWork("Serviço parado.");

    protected override void OnShutdown() => StopWork("Serviço parado (desligamento do Windows).");

    private void StopWork(string message)
    {
        _cts?.Cancel();
        try
        {
            Task.WaitAll([_pipeServer ?? Task.CompletedTask, _updater ?? Task.CompletedTask, _watchdog ?? Task.CompletedTask, _care ?? Task.CompletedTask,
                          _license ?? Task.CompletedTask], TimeSpan.FromSeconds(10));
        }
        catch (AggregateException)
        {
            // Tarefas canceladas: esperado.
        }

        _log.Write(LogLevel.Info, message);
    }
}
