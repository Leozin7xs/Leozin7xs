namespace WPSupportTools.Core.Platform;

/// <summary>Conjunto de acessos ao Windows usados pelos procedimentos. Nos testes, é substituído por versões falsas.</summary>
public sealed record PlatformServices(
    IWindowsServices Services,
    IPrintQueue PrintQueue,
    IProcessLauncher Processes,
    Func<DateTime> Now,
    IPrinterCatalog Printers,
    IPrinterPreferences Preferences,
    IRawPrinter Raw,
    ISpoolFolder SpoolFolder,
    ITSPrintConfig TSPrintConfig,
    IUnilabSetup Unilab,
    IPrinterConnections? Connections = null,
    ILabelPrinterMemory? LabelMemory = null,
    INetworkProbe? Network = null,
    IComputerHealth? Health = null,
    ICleanupFolders? Cleanup = null,
    IPrinterOnline? Online = null)
{
    private static readonly WinSpool WinSpoolApi = new();

    public static PlatformServices Windows { get; } = new(
        new WindowsServices(),
        new WmiPrintQueue(),
        new WindowsProcessLauncher(),
        () => DateTime.Now,
        new WmiPrinterCatalog(),
        WinSpoolApi,
        WinSpoolApi,
        new WindowsSpoolFolder(),
        new TSPrintConfigFile(),
        new WindowsUnilabSetup(),
        new WindowsPrinterConnections(),
        LabelPrinterMemoryFile.Default,
        new WindowsNetworkProbe(),
        new WindowsComputerHealth(),
        new WindowsCleanupFolders(),
        new WindowsPrinterOnline());
}
