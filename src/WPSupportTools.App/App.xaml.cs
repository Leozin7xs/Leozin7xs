using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using WPSupportTools.App.Elevation;
using WPSupportTools.App.Service;
using WPSupportTools.App.Technician;
using WPSupportTools.App.Themes;
using WPSupportTools.App.ViewModels;
using WPSupportTools.Core;
using WPSupportTools.Core.Execution;
using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Modules.Technician;
using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Service;
using WPSupportTools.Core.Telemetry;

namespace WPSupportTools.App;

public partial class App : Application
{
    internal const string TechnicianArgument = "--tecnico";

    /// <summary>Ajustes silenciosos das impressoras do usuário, a cada entrada no Windows.</summary>
    internal const string PrinterSettingsArgument = "--ajustes-impressoras";

    /// <summary>Reaberto sozinho depois de se atualizar com ninguém usando: não aparece na frente do trabalho.</summary>
    internal const string MinimizedArgument = "--minimizado";

    private Mutex? _singleInstance;
    private IAppLog? _log;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Modo administrador (iniciado pela própria interface via UAC): sem janela.
        if (WorkerArguments.IsWorkerInvocation(e.Args))
        {
            Shutdown(await ElevatedWorkerHost.RunAsync(e.Args));
            return;
        }

        // Instalação/remoção pelo técnico (iniciada pela própria interface via UAC): sem janela principal.
        if (e.Args is ["--install"] or ["--uninstall"])
        {
            Shutdown(RunInstaller(install: e.Args[0] == "--install"));
            return;
        }

        // Técnico: salva a "configuração modelo" das Zebras deste computador (não altera nada).
        if (e.Args is ["--capturar-modelo"])
        {
            Shutdown(LabelModelCaptureCommand.Run());
            return;
        }

        // A cada entrada no Windows (registrado pela instalação): sem janela e sem administrador.
        if (e.Args is [PrinterSettingsArgument])
        {
            // Logo após entrar, o Windows ainda está carregando as impressoras.
            await Task.Delay(TimeSpan.FromSeconds(30));
            await Task.Run(() => PrinterUserSettings.Apply(PlatformServices.Windows, new FileAppLog()));
            Shutdown();
            return;
        }

        // Área do técnico (iniciada pela própria interface, sempre via UAC; nunca pelo serviço).
        if (e.Args is [TechnicianArgument])
        {
            if (!Environment.IsPrivilegedProcess)
            {
                MessageBox.Show("A área do técnico precisa de permissão de administrador.", AppInfo.Name,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(2);
                return;
            }

            _log = new FileAppLog();
            DispatcherUnhandledException += OnUnhandledException;
            if (TechnicianPassword.FromBuild() is not { } password)
            {
                _log.Write(LogLevel.Warning, "Área do técnico: esta versão saiu sem a senha configurada; não abre.");
                MessageBox.Show("Esta versão saiu sem a senha da Área do técnico, por isso ela não abre.\n\n" +
                                "Configure o segredo WPST_SENHA_TECNICO no GitHub e gere a versão de novo.", AppInfo.Name,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(2);
                return;
            }

            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var login = new TechnicianLoginWindow(password, _log);
            login.ShowDialog();
            if (!login.IsAllowed)
            {
                Shutdown(3);
                return;
            }

            _log.Write(LogLevel.Info, $"Área do técnico aberta ({AppInfo.Name} v{AppInfo.Version}).");
            var technician = new TechnicianWindow(new TechnicianViewModel(_log));
            technician.Closed += (_, _) => Shutdown();
            technician.Show();
            return;
        }

        // Evita duas manutenções simultâneas no mesmo computador.
        _singleInstance = new Mutex(true, @"Local\WPSupportTools.UI", out var isFirstInstance);
        if (!isFirstInstance)
        {
            MessageBox.Show("O WP Support Tools já está aberto.", AppInfo.Name,
                MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(1);
            return;
        }

        _log = new FileAppLog();
        DispatcherUnhandledException += OnUnhandledException;
        new RunLogWriter(_log).ApplicationStarted();

        AppTheme.ApplySaved();

        // Com o serviço instalado, as etapas de administrador não pedem senha; sem ele, usa o UAC.
        var viewModel = new MainViewModel(_log, new LocalSequenceExecutor(new ElevatedRunnerSelector(_log)),
            UsageReporter.CreateDefault(_log), UnitStore.Default);
        var window = new MainWindow(viewModel);
        window.Closed += (_, _) => Shutdown();
        if (e.Args is [MinimizedArgument])
        {
            window.ShowActivated = false;
            window.WindowState = WindowState.Minimized;
        }
        window.Show();
        viewModel.WatchForUpdates();
        _ = Task.Run(() => PrinterUserSettings.Apply(PlatformServices.Windows, _log));
    }

    /// <summary>
    /// O serviço já trocou o programa: abre o novo. Encerra o processo direto, porque ler qualquer outra biblioteca do
    /// arquivo trocado falharia (ver <see cref="Core.Updates.UpdateHandover"/>).
    /// </summary>
    public void OpenUpdatedAndExit(bool minimized)
    {
        _singleInstance?.Dispose();
        _singleInstance = null;
        Process.Start(new ProcessStartInfo(ServiceConstants.InstalledExecutable)
        {
            UseShellExecute = true,
            Arguments = minimized ? MinimizedArgument : "",
        })?.Dispose();
        Environment.Exit(0);
    }

    /// <summary>Fecha esta cópia e abre a instalada em Program Files.</summary>
    public void OpenInstalledAndExit()
    {
        _singleInstance?.Dispose();
        _singleInstance = null;
        Process.Start(new ProcessStartInfo(ServiceConstants.InstalledExecutable) { UseShellExecute = true })?.Dispose();
        Shutdown();
    }

    private static int RunInstaller(bool install)
    {
        var log = new FileAppLog(ServiceConstants.ServiceLogDirectory, "instalacao");
        if (!Environment.IsPrivilegedProcess)
        {
            MessageBox.Show("A instalação precisa de permissão de administrador.", AppInfo.Name,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return 2;
        }

        try
        {
            log.Write(LogLevel.Info, $"{(install ? "Instalação" : "Remoção")} iniciada ({AppInfo.Name} v{AppInfo.Version}).");
            if (install)
                Installer.Install(log);
            else
                Installer.Uninstall(log);
            return 0;
        }
        catch (Exception ex)
        {
            log.Write(LogLevel.Error, $"Falha: {ex.GetType().Name}: {ex.Message}");
            MessageBox.Show($"Não foi possível concluir.\n\n{ex.Message}", AppInfo.Name,
                MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _log?.Write(LogLevel.Error, $"Erro não tratado: {e.Exception.GetType().Name}: {e.Exception.Message}");
        MessageBox.Show("Ocorreu um erro inesperado. Entre em contato com o suporte de TI.", AppInfo.Name,
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
