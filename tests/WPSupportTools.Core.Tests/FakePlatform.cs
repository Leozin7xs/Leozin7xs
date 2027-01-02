using WPSupportTools.Core.Platform;

namespace WPSupportTools.Core.Tests;

/// <summary>Windows "de mentira" para testar as regras sem tocar no computador.</summary>
internal sealed class FakePlatform : IDisposable
{
    public FakeServices Services { get; } = new();
    public FakePrintQueue Queue { get; } = new();
    public List<PrintJobInfo> Jobs => Queue.Jobs;
    public FakeProcesses Processes { get; } = new();
    public DateTime Now { get; set; } = new(2026, 10, 20, 10, 0, 0);
    public List<InstalledPrinter> Printers { get; } = [];
    public FakePreferences Preferences { get; } = new();
    public FakeRawPrinter Raw { get; } = new();
    public string SpoolFolder { get; } = Path.Combine(Path.GetTempPath(), "wpst-spool-" + Guid.NewGuid().ToString("N"));
    public string? ConfiguredSpoolFolder { get; set; }
    public List<string> RegistryPrinters { get; } = [];

    /// <summary>Simula o Windows: ao religar o spooler, a fila passa a refletir os arquivos que sobraram na pasta.</summary>
    public bool QueueFollowsSpoolFolder { get; set; }

    public FakePlatform()
    {
        Unilab.Processes = Processes;
        Connections = new FakeConnections(this);
        Directory.CreateDirectory(SpoolFolder);
        ConfiguredSpoolFolder = SpoolFolder;
        Modules.Printing.PrintingConstants.SpoolerSettleDelay = TimeSpan.Zero;
        Modules.Printing.Correction.Procedures.ClearSpoolFilesProcedure.LockedFileGracePeriod = TimeSpan.Zero;
        Modules.Printing.Correction.Procedures.ReconnectSharedPrinterProcedure.RetryDelay = TimeSpan.Zero;
        Modules.Printing.Correction.Procedures.ConfirmTSPrintOpenProcedure.SettleDelay = TimeSpan.Zero;
        Modules.Printing.Correction.Procedures.ConfirmTSPrintOpenProcedure.ConnectWait = TimeSpan.Zero;
        Services.OnStart = () =>
        {
            Queue.Unreadable = false;
            Queue.ReloadAfterRestart();
            if (Queue.CancelledJobsLiveInSpoolFiles)
                Jobs.RemoveAll(j => j.JobId is { } id && !File.Exists(SpoolPath($"FP{id:00000}.SHD")));
            if (QueueFollowsSpoolFolder)
                RebuildQueueFromSpoolFolder();
        };
    }

    /// <summary>Conteúdo do print_doc_cnf.data do TSPrint (null = arquivo não existe).</summary>
    public string? TSPrintPrinterConfig { get; set; }

    public PlatformServices Build() =>
        new(Services, Queue, Processes, () => Now, new FakeCatalog(this), Preferences, Raw, new FakeSpool(this),
            new FakeTSPrintConfig(this), Unilab, Connections.AsService(), LabelMemory);

    public FakeUnilab Unilab { get; } = new();

    /// <summary>Memória da última etiquetadora que funcionou (em memória).</summary>
    public FakeLabelMemory LabelMemory { get; } = new();

    internal sealed class FakeLabelMemory : ILabelPrinterMemory
    {
        public string? Pending { get; private set; }
        public string? LastWorking { get; set; }
        public void Chosen(string printerName) => Pending = printerName;
        public void Confirm() { if (Pending is not null) LastWorking = Pending; }
    }

    public FakeConnections Connections { get; private set; } = null!;

    /// <summary>Conteúdo do geral_cnf.data do TSPrint (null = não existe).</summary>
    public string? TSPrintGeneralConfig { get; set; }

    /// <summary>Quantas vezes o arquivo geral do TSPrint foi gravado.</summary>
    public int TSPrintGeneralWrites { get; private set; }

    /// <summary>Usuário encontrado no Unilab do PC (sem "@"), ou null.</summary>
    public string? UnilabUser { get; set; }

    /// <summary>Quantas vezes o arquivo de impressoras do TSPrint foi gravado.</summary>
    public int TSPrintConfigWrites { get; private set; }

    /// <summary>Simula o arquivo do TSPrint sem permissão de gravação.</summary>
    public bool TSPrintConfigReadOnly { get; set; }

    private sealed class FakeTSPrintConfig(FakePlatform owner) : ITSPrintConfig
    {
        public string? ReadPrinterConfig() => owner.TSPrintPrinterConfig;

        public void WritePrinterConfig(string content)
        {
            if (owner.TSPrintConfigReadOnly)
                throw new UnauthorizedAccessException("Acesso negado.");
            // O TSPrint aberto regravaria o arquivo antigo: o app precisa fechá-lo antes.
            if (owner.Processes.TSPrintRunning)
                throw new InvalidOperationException("Gravou com o TSPrint aberto.");
            owner.TSPrintConfigWrites++;
            owner.TSPrintPrinterConfig = content;
        }

        public string? ReadGeneralConfig() => owner.TSPrintGeneralConfig;

        public void WriteGeneralConfig(string content)
        {
            if (owner.TSPrintConfigReadOnly)
                throw new UnauthorizedAccessException("Acesso negado.");
            if (owner.Processes.TSPrintRunning)
                throw new InvalidOperationException("Gravou com o TSPrint aberto.");
            owner.TSPrintGeneralWrites++;
            owner.TSPrintGeneralConfig = content;
        }

        public string? ReadUnilabUser() => owner.UnilabUser;
    }

    /// <summary>Cria um documento na pasta da fila (.SHD com o nome da impressora + .SPL).</summary>
    public void AddSpoolJob(string printer, int number)
    {
        var shd = new List<byte>(new byte[] { 0x4B, 0x49, 0, 0, 0x10, 0, 0, 0 });
        shd.AddRange(System.Text.Encoding.Unicode.GetBytes("usuario\0" + printer + "\0" + "documento.pdf\0"));
        File.WriteAllBytes(SpoolPath($"{number:00000}.SHD"), [.. shd]);
        File.WriteAllText(SpoolPath($"{number:00000}.SPL"), "conteudo");
        if (!RegistryPrinters.Contains(printer))
            RegistryPrinters.Add(printer);
    }

    /// <summary>
    /// Documento como o Windows 10 grava (FPnnnnn.SHD/.SPL), com os nomes de impressora dados dentro do .SHD.
    /// Mais de um nome = o app não consegue saber de qual impressora é (caso do documento vindo do TSPrint).
    /// </summary>
    public void AddSpoolFile(uint jobId, params string[] printerNamesInside)
    {
        var shd = new List<byte>(new byte[] { 0x4B, 0x49, 0, 0, 0x10, 0, 0, 0 });
        foreach (var name in printerNamesInside)
            shd.AddRange(System.Text.Encoding.Unicode.GetBytes(name + "\0"));
        File.WriteAllBytes(SpoolPath($"FP{jobId:00000}.SHD"), [.. shd]);
        File.WriteAllText(SpoolPath($"FP{jobId:00000}.SPL"), "conteudo");
        foreach (var name in printerNamesInside.Where(n => !RegistryPrinters.Contains(n)))
            RegistryPrinters.Add(name);
    }

    public string SpoolPath(string name) => Path.Combine(SpoolFolder, name);

    public string[] SpoolFiles() => Directory.GetFiles(SpoolFolder).Select(Path.GetFileName).Order().ToArray()!;

    private void RebuildQueueFromSpoolFolder()
    {
        Jobs.Clear();
        foreach (var shd in Directory.GetFiles(SpoolFolder, "*.SHD"))
        {
            var printer = Modules.Printing.Correction.SpoolFileAttribution.PrinterOf(File.ReadAllBytes(shd), RegistryPrinters);
            if (printer is not null)
                Jobs.Add(new PrintJobInfo(printer, PrintJobStatus.Error, Now));
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(SpoolFolder))
            Directory.Delete(SpoolFolder, recursive: true);
    }

    private sealed class FakeSpool(FakePlatform owner) : ISpoolFolder
    {
        public string StandardPath => owner.SpoolFolder;
        public string? ConfiguredPath() => owner.ConfiguredSpoolFolder;
        public IReadOnlyList<string> InstalledPrinterNames() => owner.RegistryPrinters;
    }

    /// <summary>Simula o Windows travado ao listar impressoras (spooler sem resposta).</summary>
    public ManualResetEventSlim? PrinterListBlocksUntil { get; set; }

    /// <summary>Simula o Windows travado ao listar impressoras até o serviço de impressão ser reiniciado.</summary>
    public bool PrinterListHangsUntilSpoolerRestart { get; set; }

    private sealed class FakeCatalog(FakePlatform owner) : IPrinterCatalog
    {
        public IReadOnlyList<InstalledPrinter> List()
        {
            if (owner.PrinterListHangsUntilSpoolerRestart)
            {
                var until = DateTime.UtcNow.AddSeconds(30);
                while (!owner.Services.Calls.Contains("start Spooler") && DateTime.UtcNow < until)
                    Thread.Sleep(20);
            }
            owner.PrinterListBlocksUntil?.Wait();
            return owner.Printers;
        }
    }
}

internal sealed class FakePreferences : IPrinterPreferences
{
    public Dictionary<string, byte[]> DevModes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Writes { get; } = [];
    public bool DriverIgnoresSize { get; set; }

    public byte[] Read(string printerName) => DevModes[printerName];

    public void Write(string printerName, byte[] devMode)
    {
        Writes.Add(printerName);
        if (!DriverIgnoresSize)
            DevModes[printerName] = devMode;
    }

    /// <summary>DEVMODE mínimo: cabeçalho público de 220 bytes + 16 bytes "privados" do driver.</summary>
    public static byte[] NewDevMode(string device, short width, short length, short orientation = 1)
    {
        var data = new byte[220 + 16];
        System.Text.Encoding.Unicode.GetBytes(device).CopyTo(data, 0);
        BitConverter.GetBytes((ushort)220).CopyTo(data, 68);
        BitConverter.GetBytes((ushort)16).CopyTo(data, 70);
        BitConverter.GetBytes(orientation).CopyTo(data, 76);
        BitConverter.GetBytes((short)256).CopyTo(data, 78);
        BitConverter.GetBytes(length).CopyTo(data, 80);
        BitConverter.GetBytes(width).CopyTo(data, 82);
        for (var i = 220; i < data.Length; i++)
            data[i] = (byte)(0xA0 + i - 220);   // parte privada: deve ser preservada
        return data;
    }
    /// <summary>DEVMODE no layout do ZDesigner ZPL (NiceLabel): bloco privado de 13482 bytes com a assinatura no fim.</summary>
    public static byte[] NewZebraDevMode(string device, short width, short length, uint interpolation, uint transfer = 0,
        uint graphicsType = 2, uint printMode = 1, uint darkness = 866)
    {
        var data = new byte[220 + 13482];
        NewDevMode(device, width, length).AsSpan(0, 220).CopyTo(data);
        BitConverter.GetBytes((ushort)13482).CopyTo(data, 70);
        System.Text.Encoding.ASCII.GetBytes("NICELbl64").CopyTo(data, data.Length - 9);
        BitConverter.GetBytes(interpolation).CopyTo(data, 1888);
        BitConverter.GetBytes(transfer).CopyTo(data, 2136);
        BitConverter.GetBytes(graphicsType).CopyTo(data, 1872);
        BitConverter.GetBytes(printMode).CopyTo(data, 1836);
        BitConverter.GetBytes(darkness).CopyTo(data, 3006);
        data[3000] = 0x5A;   // outro dado do driver: deve ser preservado
        return data;
    }
}

internal sealed class FakeRawPrinter : IRawPrinter
{
    public List<(string Printer, string Document, string Text)> Sent { get; } = [];

    /// <summary>Chamado a cada envio (ex.: deixar o documento parado na fila de uma Zebra sem aparelho).</summary>
    public Action<string>? OnSend { get; set; }

    public void Send(string printerName, string documentName, byte[] data)
    {
        Sent.Add((printerName, documentName, System.Text.Encoding.ASCII.GetString(data)));
        OnSend?.Invoke(printerName);
    }
}

internal sealed class FakePrintQueue : IPrintQueue
{
    public List<PrintJobInfo> Jobs { get; } = [];
    public HashSet<string> InstalledPrinters { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Cancelled { get; } = [];

    /// <summary>Simula documento que continua travado mesmo após cancelar e reiniciar.</summary>
    public bool JobsSurviveCancel { get; set; }

    /// <summary>Simula documento preso em "excluindo" que volta quando o spooler reinicia.</summary>
    public bool CancelledJobsReturnOnRestart { get; set; }

    /// <summary>
    /// Simula o caso da Assis Brasil: o documento cancelado fica "Excluindo, Imprimindo" e só some quando o
    /// arquivo dele (FPnnnnn.SHD) sai da pasta da fila e o serviço é reiniciado.
    /// </summary>
    public bool CancelledJobsLiveInSpoolFiles { get; set; }

    /// <summary>Cancelar não tem efeito até o serviço ser reiniciado este número de vezes.</summary>
    public int CancelIgnoredUntilRestarts { get; set; }

    public int Restarts { get; private set; }

    private readonly List<PrintJobInfo> _pendingDeletion = [];

    public void ReloadAfterRestart()
    {
        Restarts++;
        Jobs.AddRange(_pendingDeletion);
        _pendingDeletion.Clear();
    }

    /// <summary>Simula a fila "bugada": nem dá para ler nem cancelar os documentos.</summary>
    public bool Unreadable { get; set; }

    public IReadOnlyList<PrintJobInfo> ReadJobs() =>
        Unreadable ? throw new InvalidOperationException("Tempo esgotado ao consultar a fila.") : Jobs.ToList();

    public bool CancelAllJobs(string printerName)
    {
        if (Unreadable)
            throw new InvalidOperationException("Tempo esgotado ao consultar a fila.");
        if (!InstalledPrinters.Contains(printerName))
            return false;

        Cancelled.Add(printerName);
        if (JobsSurviveCancel || Restarts < CancelIgnoredUntilRestarts)
            return true;

        if (CancelledJobsLiveInSpoolFiles)
        {
            for (var i = 0; i < Jobs.Count; i++)
                if (string.Equals(Jobs[i].PrinterName, printerName, StringComparison.OrdinalIgnoreCase) && Jobs[i].JobId is not null)
                    Jobs[i] = Jobs[i] with { Status = PrintJobStatus.Deleting | PrintJobStatus.Printing | PrintJobStatus.Retained };
            return true;
        }

        var removed = Jobs.Where(j => string.Equals(j.PrinterName, printerName, StringComparison.OrdinalIgnoreCase)).ToList();
        Jobs.RemoveAll(removed.Contains);
        if (CancelledJobsReturnOnRestart && Cancelled.Count == 1)
            _pendingDeletion.AddRange(removed);
        return true;
    }
}

internal sealed class FakeServices : IWindowsServices
{
    public ServiceInfo? Spooler { get; set; } = Running();
    /// <summary>Serviço do WP Support Tools (null = não instalado).</summary>
    public ServiceInfo? SupportService { get; set; }
    public List<string> Calls { get; } = [];
    public bool TimeOut { get; set; }
    public Action? OnStart { get; set; }

    public static ServiceInfo Running() => new("Spooler", "Spooler de Impressão", ServiceState.Running, false, []);

    public ServiceInfo? Find(string serviceName) =>
        string.Equals(serviceName, "Spooler", StringComparison.OrdinalIgnoreCase) ? Spooler
        : serviceName == Service.ServiceConstants.ServiceName ? SupportService : null;

    public void Stop(string serviceName, TimeSpan timeout)
    {
        Calls.Add("stop " + serviceName);
        if (TimeOut)
            throw new TimeoutException();
        Spooler = Spooler! with { State = ServiceState.Stopped };
    }

    public void Start(string serviceName, TimeSpan timeout)
    {
        Calls.Add("start " + serviceName);
        if (TimeOut)
            throw new TimeoutException();
        Spooler = Spooler! with { State = ServiceState.Running };
        OnStart?.Invoke();
    }
}

internal sealed class FakeProcesses : IProcessLauncher
{
    public const int TSPrintId = 1234, UnilabCloudId = 2000, LegacyUnilabId = 3000;

    public bool TSPrintRunning { get; set; } = true;
    public bool UnilabCloudRunning { get; set; }
    public bool LegacyUnilabRunning { get; set; }
    public bool OpensSuccessfully { get; set; } = true;
    public HashSet<string> ExistingFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Started { get; } = [];

    /// <summary>Parâmetros de cada abertura, na mesma ordem de <see cref="Started"/>.</summary>
    public List<string?> StartArguments { get; } = [];

    public IReadOnlyList<RunningProcess> FindInCurrentSession(string processName)
    {
        var found = new List<RunningProcess>();
        if (processName == "TSPrint" && TSPrintRunning)
            found.Add(new RunningProcess(TSPrintId, "TSPrint", "10.6.0.23", @"C:\Rede_Unilab\TSPrint\TSPrint.exe"));
        if (processName == "Unilab" && UnilabCloudRunning)
            found.Add(new RunningProcess(UnilabCloudId, "Unilab", "0.1.58", Core.Modules.Unilab.UnilabCloud.Executable));
        if (processName == "Unilab" && LegacyUnilabRunning)
            found.Add(new RunningProcess(LegacyUnilabId, "Unilab", "1.0", Core.Modules.Unilab.UnilabCloud.LegacyExecutable));
        return found;
    }

    public bool FileExists(string path) => ExistingFiles.Contains(path);

    public void Start(string executablePath, string? arguments = null)
    {
        Started.Add(executablePath);
        StartArguments.Add(arguments);
        if (string.Equals(executablePath, Core.Modules.Unilab.UnilabCloud.Executable, StringComparison.OrdinalIgnoreCase))
            UnilabCloudRunning = OpensSuccessfully;
        else
            TSPrintRunning = OpensSuccessfully;
    }

    public bool ClosesSuccessfully { get; set; } = true;
    public List<int> Closed { get; } = [];

    public bool Close(int processId, TimeSpan timeout)
    {
        Closed.Add(processId);
        if (!ClosesSuccessfully)
            return false;
        switch (processId)
        {
            case TSPrintId: TSPrintRunning = false; break;
            case UnilabCloudId: UnilabCloudRunning = false; break;
            case LegacyUnilabId: LegacyUnilabRunning = false; break;
        }
        return true;
    }
}

/// <summary>Site da Uniware, instalador e UniLab novo "de mentira".</summary>
internal sealed class FakeUnilab : IUnilabSetup
{
    public bool Is64BitWindows { get; set; } = true;
    public string Page { get; set; } =
        """<a href="UniSenha.exe">UniSenha.exe</a><a href="Unilab-0.1.58-win.exe">x</a><a href="Unilab-0.1.58-win-x64.exe">x</a>""";
    public bool Offline { get; set; }
    public long? AnnouncedSize { get; set; } = 108_367_491;
    public ExecutableInfo Downloaded { get; set; } = new(108_367_491, "UNIWARE", "Unilab", "0.1.58");
    public string? Installed { get; set; }
    public bool InstallerWorks { get; set; } = true;
    public List<Uri> Downloads { get; } = [];
    public List<string> InstallerRuns { get; } = [];
    public List<string> FoldersCreated { get; } = [];
    public List<string> FoldersDeleted { get; } = [];
    public string? CloudConfig { get; set; }
    public int CloudWrites { get; private set; }

    /// <summary>main.log do UniLab novo. Null = não existe.</summary>
    public string? CloudLog { get; set; }
    public string? ReadCloudLog() => CloudLog;
    public List<string> LegacyStartup { get; } = ["Servidor de Impressão.lnk"];
    public List<string> LegacyDesktop { get; } = ["Unilab.lnk"];
    public FakeProcesses? Processes { get; set; }

    /// <summary>Lista de atualização da Uniware (latest.yml). Null = fora do ar.</summary>
    public string? Feed { get; set; }

    public Task<string> GetPageAsync(Uri page, CancellationToken cancellationToken) =>
        !Offline && (page == WPSupportTools.Core.Modules.Unilab.UnilabRelease.Feed ? Feed : Page) is { } text
            ? Task.FromResult(text)
            : throw new HttpRequestException("sem internet");

    public Task<long?> GetSizeAsync(Uri file, CancellationToken cancellationToken) => Task.FromResult(AnnouncedSize);

    public Task DownloadAsync(Uri file, string destination, Action<long> progress, CancellationToken cancellationToken)
    {
        Downloads.Add(file);
        progress(Downloaded.Length / 2);
        progress(Downloaded.Length);
        return Task.CompletedTask;
    }

    public ExecutableInfo Inspect(string path) => Downloaded;

    public string? InstalledVersion() => Installed;

    public Task<int?> RunInstallerAsync(string path, string arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        InstallerRuns.Add($"{Path.GetFileName(path)} {arguments}");
        if (InstallerWorks)
            Installed = Downloaded.ProductVersion;
        return Task.FromResult<int?>(0);
    }

    public string CreatePrivateDownloadFolder()
    {
        var folder = @"C:\ProgramData\WPSupportTools\Downloads\" + FoldersCreated.Count;
        FoldersCreated.Add(folder);
        return folder;
    }

    public void DeleteFolder(string path) => FoldersDeleted.Add(path);

    public string? ReadCloudConfig() => CloudConfig;

    public void WriteCloudConfig(string content)
    {
        if (Processes?.UnilabCloudRunning == true)
            throw new InvalidOperationException("Gravou com o UniLab aberto.");
        CloudWrites++;
        CloudConfig = content;
    }

    public IReadOnlyList<string> DisableLegacyStartup()
    {
        var moved = LegacyStartup.ToList();
        LegacyStartup.Clear();
        return moved;
    }

    public IReadOnlyList<string> RemoveLegacyUnilabShortcuts()
    {
        var moved = LegacyDesktop.ToList();
        LegacyDesktop.Clear();
        return moved;
    }
}

/// <summary>Conexões com impressoras compartilhadas por outro computador.</summary>
internal sealed class FakeConnections(FakePlatform owner)
{
    /// <summary>Compartilhamentos que respondem, no formato "servidor|compartilhamento".</summary>
    public HashSet<string> Reachable { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Calls { get; } = [];
    public bool AddFails { get; set; }

    /// <summary>Ao reconectar, a fila local daquela impressora some (o que o técnico consegue fazendo à mão).</summary>
    public bool ReconnectClearsQueue { get; set; } = true;

    public Platform.IPrinterConnections AsService() => new Service(this);

    private sealed class Service(FakeConnections c) : Platform.IPrinterConnections
    {
        public bool IsShared(string server, string shareName, string connectionName) =>
            c.Reachable.Contains($"{server}|{shareName}");

        public void Remove(string connectionName)
        {
            c.Calls.Add("remove " + connectionName);
            var printer = c.Owner.Printers.First(p => p.Name == connectionName);
            c.Owner.Printers.Remove(printer);
            c.Removed[connectionName] = printer;
            if (c.ReconnectClearsQueue)
                c.Owner.Jobs.RemoveAll(j => j.PrinterName == connectionName);
        }

        public void Add(string connectionName)
        {
            c.Calls.Add("add " + connectionName);
            if (c.AddFails)
                throw new System.ComponentModel.Win32Exception(1801, "Nome de impressora inválido.");
            c.Owner.Printers.Add(c.Removed[connectionName] with { IsDefault = false });
        }

        public void SetDefault(string printerName) => c.Calls.Add("default " + printerName);
    }

    internal FakePlatform Owner => owner;
    internal Dictionary<string, InstalledPrinter> Removed { get; } = new();
}
