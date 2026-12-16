using WPSupportTools.Core.Platform;

namespace WPSupportTools.Core.Modules.Printing;

/// <summary>Como está a ligação entre este PC e a impressora.</summary>
public enum PrinterLinkState
{
    /// <summary>Sem como testar (ex.: porta que não mostra o endereço): vale o que o Windows diz.</summary>
    Unknown,

    /// <summary>O aparelho (ou o PC que compartilha) respondeu.</summary>
    Connected,

    /// <summary>O endereço responde, mas não aceita impressão: pode ser outro aparelho no lugar dela.</summary>
    AnswersButDoesNotPrint,

    /// <summary>Porta USB sem aparelho: desligada ou cabo solto.</summary>
    Unplugged,

    /// <summary>Impressora de rede que não respondeu em nenhuma tentativa.</summary>
    NoAnswer,

    /// <summary>O computador que compartilha a impressora não respondeu.</summary>
    SharingComputerOff,

    /// <summary>Este PC está sem rede, e a impressora depende dela.</summary>
    ThisComputerWithoutNetwork,
}

/// <summary>
/// Testa a comunicação com uma impressora. Só lê e abre/fecha uma conexão: nada é impresso nem alterado.
/// </summary>
public static class PrinterLink
{
    /// <summary>RAW/JetDirect, LPR e IPP.</summary>
    internal static readonly int[] PrintPorts = [9100, 515, 631];

    /// <summary>Compartilhamento do Windows.</summary>
    internal static readonly int[] SharingPorts = [445, 139];

    /// <summary>A primeira tentativa pode só acordar uma impressora em economia de energia.</summary>
    private const int Attempts = 2;

    public static bool IsDown(this PrinterLinkState state) => state is PrinterLinkState.Unplugged or PrinterLinkState.NoAnswer
        or PrinterLinkState.SharingComputerOff or PrinterLinkState.ThisComputerWithoutNetwork;

    public static async Task<PrinterLinkState> CheckAsync(InstalledPrinter printer, INetworkProbe? network, CancellationToken cancellationToken)
    {
        if (!printer.IsConnection && printer.UsbConnected is { } linked)
            return linked ? PrinterLinkState.Connected : PrinterLinkState.Unplugged;

        var address = printer.IsConnection ? printer.ServerName!.Trim('\\') : printer.PortAddress ?? printer.DiscoveredAddress;
        if (network is null || string.IsNullOrWhiteSpace(address))
            return PrinterLinkState.Unknown;

        var ports = printer.IsConnection ? SharingPorts : PrintPorts;
        var answers = false;
        for (var attempt = 0; attempt < Attempts && !answers; attempt++)
        {
            var ping = network.PingAsync(address, 2, cancellationToken);
            if (await AnyAsync(ports.Select(port => network.ConnectsAsync(address, port, cancellationToken))))
                return PrinterLinkState.Connected;
            answers = (await ping).Received > 0;
        }

        if (answers)
            return printer.IsConnection ? PrinterLinkState.Unknown : PrinterLinkState.AnswersButDoesNotPrint;
        if (network.ConnectedAdapters().Count == 0)
            return PrinterLinkState.ThisComputerWithoutNetwork;
        // Achada pelo Windows: o endereço pode ter mudado sem atrapalhar. Só vale se o Windows também reclama.
        if (printer.DiscoveredAddress is not null && printer.PortAddress is null && !printer.IsOffline)
            return PrinterLinkState.Unknown;
        return printer.IsConnection ? PrinterLinkState.SharingComputerOff : PrinterLinkState.NoAnswer;
    }

    /// <summary>
    /// Impressoras deste PC que respondem, mas o Windows marca como offline. Compartilhadas por outro PC ficam de fora:
    /// quem decide é o outro PC.
    /// </summary>
    public static async Task<IReadOnlyList<InstalledPrinter>> FindFalseOfflineAsync(PlatformServices platform, CancellationToken cancellationToken)
    {
        var offline = platform.Printers.List().Where(p => p.IsOffline && !p.IsConnection).ToList();
        var states = await Task.WhenAll(offline.Select(p => CheckAsync(p, platform.Network, cancellationToken)));
        return offline.Where((_, i) => states[i] == PrinterLinkState.Connected).ToList();
    }

    /// <summary>Verdadeiro assim que a primeira responder, sem esperar as outras.</summary>
    private static async Task<bool> AnyAsync(IEnumerable<Task<bool>> checks)
    {
        var pending = checks.ToList();
        while (pending.Count > 0)
        {
            var finished = await Task.WhenAny(pending);
            pending.Remove(finished);
            if (await finished)
                return true;
        }
        return false;
    }
}
