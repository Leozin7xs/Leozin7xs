using System.Collections.ObjectModel;
using System.Windows.Input;
using WPSupportTools.App.ViewModels;
using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Modules.Technician;

namespace WPSupportTools.App.Technician;

/// <summary>Uma linha da lista: o programa, se o PC já tem e como foi a instalação.</summary>
public sealed class SetupRow(SetupProgram program, string? installedAs) : ObservableObject
{
    private bool _isChecked = installedAs is null;
    private bool _isInstalled = installedAs is not null;
    private bool _failed;
    private string _result = installedAs is null ? "Falta neste PC" : "Já instalado";

    public SetupProgram Program { get; } = program;
    public string Name => Program.Name;
    public string Detail => Program.Description;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
                CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool IsInstalled
    {
        get => _isInstalled;
        private set
        {
            if (SetProperty(ref _isInstalled, value))
                OnPropertyChanged(nameof(CanCheck));
        }
    }

    public bool CanCheck => !IsInstalled;

    public bool Failed
    {
        get => _failed;
        private set => SetProperty(ref _failed, value);
    }

    public string Result
    {
        get => _result;
        private set => SetProperty(ref _result, value);
    }

    internal void Start()
    {
        Failed = false;
        Result = "Instalando...";
    }

    internal void Show(SetupResult result)
    {
        Result = result.Message;
        Failed = result.Outcome == SetupOutcome.Failed;
        if (Failed)
            return;
        IsInstalled = true;
        IsChecked = false;
    }
}

/// <summary>Instalar programas: a lista da WP, com os que faltam neste PC já marcados.</summary>
public sealed class ProgramSetupViewModel : ObservableObject
{
    private readonly ProgramSetup _setup;
    private bool _stopRequested;
    private bool _isBusy;
    private bool _isInstalling;
    private bool _hasList;
    private string _status = "Clique em \"Ver o que falta\". Precisa de internet.";

    /// <param name="rustDesk">Servidor RustDesk da WP; null = esta versão saiu sem ele (o botão de copiar some).</param>
    /// <param name="copy">Põe um texto na área de transferência.</param>
    public ProgramSetupViewModel(IProgramInstaller installer, IAppLog log, RustDeskServer? rustDesk = null, Action<string>? copy = null)
    {
        CanCopyRustDesk = rustDesk is not null && copy is not null;
        CopyRustDeskCommand = new RelayCommand(() =>
        {
            try
            {
                copy!(rustDesk!.ToClipboardText());
                Status = "Copiado. No RustDesk: Configurações → Rede → Servidor ID/Relay → colar (ícone da prancheta).";
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                Status = "Não deu para copiar agora: outro programa está usando a área de transferência. Tente de novo.";
            }
        }, () => CanCopyRustDesk && !IsBusy);
        _setup = new ProgramSetup(installer, log);
        ReadCommand = new RelayCommand(() => _ = ReadAsync(), () => !IsBusy);
        InstallCommand = new RelayCommand(() => _ = InstallAsync(), () => !IsBusy && Programs.Any(p => p.IsChecked));
        StopCommand = new RelayCommand(Stop, () => IsInstalling && !_stopRequested);
    }

    public ObservableCollection<SetupRow> Programs { get; } = [];

    public ICommand ReadCommand { get; }
    public ICommand InstallCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand CopyRustDeskCommand { get; }

    public bool CanCopyRustDesk { get; }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool IsIdle => !IsBusy;

    /// <summary>Instalando agora: a janela não pode fechar no meio.</summary>
    public bool IsInstalling
    {
        get => _isInstalling;
        private set => SetProperty(ref _isInstalling, value);
    }

    public bool HasList
    {
        get => _hasList;
        private set
        {
            if (SetProperty(ref _hasList, value))
                OnPropertyChanged(nameof(ReadText));
        }
    }

    public string ReadText => HasList ? "Ver de novo" : "Ver o que falta";

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>Para depois do programa atual: cortar um instalador no meio deixaria o programa pela metade.</summary>
    public void Stop()
    {
        if (!IsInstalling)
            return;
        _stopRequested = true;
        Status = "Parando quando este programa terminar...";
        CommandManager.InvalidateRequerySuggested();
    }

    internal async Task ReadAsync()
    {
        if (IsBusy)
            return;
        IsBusy = true;
        Status = "Vendo o que este PC já tem...";
        try
        {
            var programs = await _setup.ReadAsync(CancellationToken.None);
            Programs.Clear();
            foreach (var (program, installedAs) in programs)
                Programs.Add(new SetupRow(program, installedAs));
            HasList = true;
            var missing = Programs.Count(p => !p.IsInstalled);
            Status = missing == 0 ? "Este PC já tem todos os programas da lista." : $"Faltam {missing}, já marcados. Desmarque o que não quiser.";
        }
        catch (Exception ex)
        {
            Status = $"Não foi possível ver os programas instalados: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    internal async Task InstallAsync()
    {
        var rows = Programs.Where(p => p.IsChecked).ToList();
        if (IsBusy || rows.Count == 0)
            return;

        _stopRequested = false;
        IsInstalling = true;
        IsBusy = true;
        var done = 0;
        try
        {
            foreach (var row in rows)
            {
                if (_stopRequested)
                    break;
                done++;
                Status = $"Instalando {done} de {rows.Count}: {row.Name}. Pode levar alguns minutos.";
                row.Start();
                row.Show(await _setup.InstallAsync(row.Program, CancellationToken.None));
            }
            var failed = rows.Count(r => r.Failed);
            var installed = rows.Count(r => r.IsInstalled);
            Status = (_stopRequested && done < rows.Count ? "Parado. " : "") +
                     (failed == 0 ? $"{installed} programa(s) instalado(s)." : $"{installed} instalado(s); {failed} com problema, veja o motivo ao lado.");
        }
        finally
        {
            IsInstalling = false;
            IsBusy = false;
        }
    }
}
