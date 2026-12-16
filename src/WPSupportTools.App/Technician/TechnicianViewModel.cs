using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using WPSupportTools.App.ViewModels;
using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Modules.Technician;
using WPSupportTools.Core.Platform;

namespace WPSupportTools.App.Technician;

public sealed record DriveChoice(string Path, string Text);

/// <summary>Área do técnico: mapa do disco (só leitura), remover apps e instalar programas.</summary>
public sealed class TechnicianViewModel : ObservableObject
{
    private readonly IAppLog _log;
    private readonly DispatcherTimer _progressTimer;
    private CancellationTokenSource? _cancel;
    private DiskScanner? _scanner;

    private DriveChoice? _selectedDrive;
    private DiskEntry? _folder;
    private IReadOnlyList<DiskEntry> _crumbs = [];
    private IReadOnlyList<DiskEntry> _largestFiles = [];
    private bool _isScanning;
    private string _status = "Escolha o disco e clique em \"Ler o disco\". Nada é apagado.";

    public TechnicianViewModel(IAppLog log, IReadOnlyList<DriveChoice>? drives = null, AppCleanupViewModel? apps = null,
        ProgramSetupViewModel? setup = null)
    {
        _log = log;
        Apps = apps ?? new AppCleanupViewModel(new WindowsAppInventory(), log, question =>
            MessageBox.Show(question, "Remover apps", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) ==
            MessageBoxResult.Yes);
        var rustDesk = RustDeskServer.FromBuild();
        Setup = setup ?? new ProgramSetupViewModel(new WindowsProgramInstaller(rustDesk), log, rustDesk, Clipboard.SetText);
        Drives = drives ?? ReadDrives();
        _selectedDrive = Drives.FirstOrDefault();
        _progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _progressTimer.Tick += (_, _) => ShowProgress();

        ScanCommand = new RelayCommand(() => _ = ScanAsync(), () => !IsScanning && SelectedDrive is not null);
        CancelCommand = new RelayCommand(() => _cancel?.Cancel(), () => IsScanning);
        EnterCommand = new RelayCommand(p => Open((DiskEntry)p!), p => p is DiskEntry { CanEnter: true });
        UpCommand = new RelayCommand(() => Open(Folder!.Parent!), () => Folder?.Parent is not null);
        RevealCommand = new RelayCommand(p => Reveal((DiskEntry)p!), p => p is DiskEntry);
    }

    public IReadOnlyList<DriveChoice> Drives { get; }

    public AppCleanupViewModel Apps { get; }

    public ProgramSetupViewModel Setup { get; }

    public DriveChoice? SelectedDrive
    {
        get => _selectedDrive;
        set => SetProperty(ref _selectedDrive, value);
    }

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (SetProperty(ref _isScanning, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool IsIdle => !IsScanning;

    /// <summary>Andamento da leitura ou o resumo do que foi lido.</summary>
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>Pasta aberta no mapa (null antes da primeira leitura).</summary>
    public DiskEntry? Folder
    {
        get => _folder;
        private set
        {
            if (SetProperty(ref _folder, value))
                OnPropertyChanged(nameof(HasResult));
        }
    }

    public bool HasResult => Folder is not null;

    /// <summary>Do disco até a pasta aberta.</summary>
    public IReadOnlyList<DiskEntry> Crumbs
    {
        get => _crumbs;
        private set => SetProperty(ref _crumbs, value);
    }

    public IReadOnlyList<DiskEntry> LargestFiles
    {
        get => _largestFiles;
        private set => SetProperty(ref _largestFiles, value);
    }

    public ICommand ScanCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand EnterCommand { get; }
    public ICommand UpCommand { get; }
    public ICommand RevealCommand { get; }

    public void Stop()
    {
        _cancel?.Cancel();
        Apps.Stop();
        Setup.Stop();
    }

    internal async Task ScanAsync()
    {
        if (IsScanning || SelectedDrive is not { } drive)
            return;

        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        _scanner = new DiskScanner();
        Folder = null;
        Crumbs = [];
        LargestFiles = [];
        IsScanning = true;
        ShowProgress();
        _progressTimer.Start();
        var watch = Stopwatch.StartNew();

        try
        {
            var result = await _scanner.ScanAsync(drive.Path, cancel.Token);
            _log.Write(LogLevel.Info, $"Mapa do disco {drive.Path}: {ByteSize.Text(result.Root.Size)}, {result.Root.Files} arquivos, " +
                                      $"{result.Unreadable} pasta(s) sem leitura, em {watch.Elapsed.TotalSeconds:0} s.");
            if (result.Root.Size == 0)
            {
                Status = "Não foi possível ler este disco.";
                return;
            }
            LargestFiles = result.LargestFiles;
            Open(result.Root);
            Status = $"{ByteSize.Text(result.Root.Size)} em {result.Root.Files:N0} arquivos. Tamanhos aproximados." +
                     (result.Unreadable > 0 ? $" O Windows não deixou ler {result.Unreadable} pasta(s)." : "");
        }
        catch (Exception ex) when (ex is OperationCanceledException ||
                                   ex is AggregateException a && a.Flatten().InnerExceptions.All(i => i is OperationCanceledException))
        {
            Status = "Leitura cancelada.";
        }
        catch (Exception ex)
        {
            _log.Write(LogLevel.Error, $"Mapa do disco: {ex.GetType().Name}: {ex.Message}");
            Status = "Não foi possível ler este disco.";
        }
        finally
        {
            _progressTimer.Stop();
            _cancel = null;
            _scanner = null;
            IsScanning = false;
        }
    }

    private void ShowProgress()
    {
        if (_scanner is { } scanner)
            Status = $"Lendo... {ByteSize.Text(scanner.BytesSoFar)} em {scanner.FilesSoFar:N0} arquivos.";
    }

    internal void Open(DiskEntry folder)
    {
        Folder = folder;
        var crumbs = new List<DiskEntry>();
        for (var entry = folder; entry is not null; entry = entry.Parent)
            crumbs.Insert(0, entry);
        Crumbs = crumbs;
        CommandManager.InvalidateRequerySuggested();
    }

    private void Reveal(DiskEntry entry)
    {
        try
        {
            var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            // Nomes no Windows não podem ter aspas: o caminho entre aspas não tem como virar outro comando.
            var target = entry.IsGroup || entry.Parent is null ? $"\"{entry.FullPath}\"" : $"/select,\"{entry.FullPath}\"";
            Process.Start(new ProcessStartInfo(explorer, target) { UseShellExecute = false })?.Dispose();
        }
        catch (Exception ex)
        {
            _log.Write(LogLevel.Warning, $"Não foi possível abrir o Explorador: {ex.Message}");
            Status = "Não foi possível abrir o Explorador de Arquivos.";
        }
    }

    private static List<DriveChoice> ReadDrives()
    {
        var drives = new List<DriveChoice>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            try
            {
                if (drive.DriveType == DriveType.Fixed && drive.IsReady)
                {
                    drives.Add(new DriveChoice(drive.Name,
                        $"Disco {drive.Name.TrimEnd('\\')}  {ByteSize.Text(drive.TotalFreeSpace)} livres de {ByteSize.Text(drive.TotalSize)}"));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // disco que saiu no meio da consulta: fica fora da lista
            }
        }
        return drives;
    }
}
