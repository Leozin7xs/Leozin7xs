using System.Management;
using Microsoft.Win32;

namespace WPSupportTools.Core.Platform;

internal sealed class WmiPrinterCatalog : IPrinterCatalog
{
    private const ushort StatusOffline = 7;
    private const ushort ErrorOffline = 9;
    private const ushort StatusPaused = 8;

    /// <summary>Win32_Printer.DetectedErrorState. Avisos (pouco papel, pouco toner) não contam.</summary>
    internal static string? ProblemOf(ushort detectedErrorState) => detectedErrorState switch
    {
        4 => "sem papel",
        6 => "sem tinta/toner",
        7 => "com a tampa aberta",
        8 => "com papel atolado",
        10 => "pedindo manutenção",
        11 => "com a bandeja de saída cheia",
        _ => null,
    };

    public string? LastNote { get; private set; }

    /// <summary>Pelo WMI; se ele der erro, direto pelo serviço de impressão (EnumPrinters).</summary>
    public IReadOnlyList<InstalledPrinter> List() =>
        ReadList().Select(p => !p.IsConnection && DiscoveredPrinterAddress.IsDiscoveredPort(p.PortName)
            ? p with { DiscoveredAddress = DiscoveredPrinterAddress.Of(p.PortName) }
            : p).ToList();

    private IReadOnlyList<InstalledPrinter> ReadList()
    {
        LastNote = null;
        try
        {
            return ListViaWmi();
        }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            var printers = SpoolerPrinterList.List(UsbPorts(), PortAddresses());
            LastNote = $"O WMI deu erro ao listar as impressoras ({ex.GetType().Name}: {ex.Message.Trim()}); " +
                       "lista lida direto do serviço de impressão.";
            return printers;
        }
    }

    private IReadOnlyList<InstalledPrinter> ListViaWmi()
    {
        using var searcher = new ManagementObjectSearcher(
            new ManagementScope(@"root\cimv2"),
            new ObjectQuery("SELECT Name, DriverName, PortName, WorkOffline, PrinterStatus, ExtendedPrinterStatus, DetectedErrorState, Default, Network, ServerName, ShareName FROM Win32_Printer"),
            new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(15), ReturnImmediately = true, Rewindable = false });
        using var collection = searcher.Get();

        var usbPorts = UsbPorts();
        var portAddresses = PortAddresses();
        var printers = new List<InstalledPrinter>();
        foreach (var item in collection.Cast<ManagementObject>())
        {
            using (item)
            {
                var error = item["DetectedErrorState"] is ushort d ? d : (ushort)0;
                var offline = item["WorkOffline"] is true ||
                              item["PrinterStatus"] is ushort s && s == StatusOffline ||
                              item["ExtendedPrinterStatus"] is ushort e && e == StatusOffline ||
                              error == ErrorOffline;

                // Conexão com impressora de outro PC: a porta (ex.: USB001) é a do outro PC, não deste.
                var name = item["Name"] as string ?? "";
                var port = item["PortName"] as string ?? "";
                var remote = item["Network"] is true || name.StartsWith(@"\\", StringComparison.Ordinal);
                printers.Add(new InstalledPrinter(
                    name,
                    item["DriverName"] as string ?? "",
                    port,
                    offline,
                    item["Default"] is true,
                    ProblemOf(error),
                    !remote && usbPorts.TryGetValue(port, out var linked) ? linked : null,
                    item["Network"] is true ? item["ServerName"] as string : null,
                    item["Network"] is true ? item["ShareName"] as string : null,
                    !remote && portAddresses.TryGetValue(port, out var address) ? address : null,
                    item["ExtendedPrinterStatus"] is ushort x && x == StatusPaused));
            }
        }

        return printers;
    }

    /// <summary>GUID_DEVINTERFACE_USBPRINT: uma entrada por porta USB de impressora que já existiu neste PC.</summary>
    private const string UsbPrintInterfaces =
        @"SYSTEM\CurrentControlSet\Control\DeviceClasses\{28d78fad-5a12-11d1-ae5b-0000f803a8c2}";

    /// <summary>
    /// Portas USB de impressora (USB001...) → aparelho conectado agora? ("Control\Linked" = 1).
    /// Uma impressora trocada deixa a porta antiga sem aparelho. Falha na leitura: vazio (sem como saber).
    /// </summary>
    internal static Dictionary<string, bool> UsbPorts()
    {
        var ports = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var interfaces = Registry.LocalMachine.OpenSubKey(UsbPrintInterfaces);
            if (interfaces is null)
                return ports;
            foreach (var name in interfaces.GetSubKeyNames())
            {
                using var parameters = interfaces.OpenSubKey($@"{name}\#\Device Parameters");
                using var control = interfaces.OpenSubKey($@"{name}\#\Control");
                if (parameters?.GetValue("Base Name") is not string baseName || parameters.GetValue("Port Number") is not int number)
                    continue;
                var port = $"{baseName}{number:000}";
                var linked = control?.GetValue("Linked") is int l && l != 0;
                ports[port] = (ports.TryGetValue(port, out var already) && already) || linked;
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            ports.Clear();
        }
        return ports;
    }

    /// <summary>Monitores de porta do Windows (TCP/IP padrão e os do fabricante, ex.: portas "LAN_..." da Zebra).</summary>
    private const string PortMonitors = @"SYSTEM\CurrentControlSet\Control\Print\Monitors";

    private static readonly string[] AddressValues = ["HostName", "IPAddress", "Address", "HostAddress", "IP"];

    /// <summary>
    /// Porta de rede → endereço do aparelho (IP ou nome), lido das portas de cada monitor. Falha na leitura: vazio.
    /// </summary>
    internal static Dictionary<string, string> PortAddresses()
    {
        var addresses = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var monitors = Registry.LocalMachine.OpenSubKey(PortMonitors);
            if (monitors is null)
                return addresses;
            foreach (var monitor in monitors.GetSubKeyNames())
            {
                using var ports = monitors.OpenSubKey($@"{monitor}\Ports");
                if (ports is null)
                    continue;
                foreach (var port in ports.GetSubKeyNames())
                {
                    using var key = ports.OpenSubKey(port);
                    var address = AddressValues.Select(v => (key?.GetValue(v) as string)?.Trim())
                        .FirstOrDefault(a => !string.IsNullOrEmpty(a) && a != "0.0.0.0");
                    if (address is not null)
                        addresses.TryAdd(port, address);
                }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            addresses.Clear();
        }
        return addresses;
    }
}
