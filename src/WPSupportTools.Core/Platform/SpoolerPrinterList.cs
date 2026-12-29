using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace WPSupportTools.Core.Platform;

/// <summary>
/// Impressoras instaladas lidas direto do serviço de impressão (EnumPrinters, PRINTER_INFO_2): as deste PC e as
/// conexões com impressoras compartilhadas por outro computador. Usado quando o WMI do Windows dá erro ao listar
/// (acontece em alguns PCs mesmo com a fila funcionando).
/// </summary>
internal static class SpoolerPrinterList
{
    private const uint EnumLocal = 0x00000002;
    private const uint EnumConnections = 0x00000004;

    private const uint AttributeNetwork = 0x00000010;
    private const uint AttributeWorkOffline = 0x00000400;

    private const uint StatusPaused = 0x00000001;
    private const uint StatusPaperJam = 0x00000008;
    private const uint StatusPaperOut = 0x00000010;
    private const uint StatusOffline = 0x00000080;
    private const uint StatusOutputBinFull = 0x00000800;
    private const uint StatusNoToner = 0x00040000;
    private const uint StatusUserIntervention = 0x00100000;
    private const uint StatusDoorOpen = 0x00400000;

    internal static string? ProblemOf(uint status) =>
        (status & StatusPaperOut) != 0 ? "sem papel" :
        (status & StatusNoToner) != 0 ? "sem tinta/toner" :
        (status & StatusDoorOpen) != 0 ? "com a tampa aberta" :
        (status & StatusPaperJam) != 0 ? "com papel atolado" :
        (status & StatusUserIntervention) != 0 ? "pedindo manutenção" :
        (status & StatusOutputBinFull) != 0 ? "com a bandeja de saída cheia" :
        null;

    public static IReadOnlyList<InstalledPrinter> List(
        IReadOnlyDictionary<string, bool> usbPorts, IReadOnlyDictionary<string, string> portAddresses)
    {
        const uint flags = EnumLocal | EnumConnections;
        EnumPrinters(flags, null, 2, IntPtr.Zero, 0, out var needed, out _);
        if (needed == 0)
        {
            var error = Marshal.GetLastWin32Error();
            return error is 0 or 122 ? [] : throw new Win32Exception(error);   // 122 = buffer pequeno (esperado)
        }

        var buffer = Marshal.AllocHGlobal((int)needed);
        try
        {
            if (!EnumPrinters(flags, null, 2, buffer, needed, out _, out var count))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            var defaultPrinter = DefaultPrinter();
            var size = Marshal.SizeOf<PrinterInfo2>();
            var printers = new List<InstalledPrinter>();
            for (var i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<PrinterInfo2>(buffer + i * size);
                var name = info.PrinterName ?? "";
                var port = info.PortName ?? "";
                var network = (info.Attributes & AttributeNetwork) != 0 || name.StartsWith(@"\\", StringComparison.Ordinal);
                printers.Add(new InstalledPrinter(
                    name,
                    info.DriverName ?? "",
                    port,
                    (info.Attributes & AttributeWorkOffline) != 0 || (info.Status & StatusOffline) != 0,
                    string.Equals(name, defaultPrinter, StringComparison.OrdinalIgnoreCase),
                    ProblemOf(info.Status),
                    !network && usbPorts.TryGetValue(port, out var linked) ? linked : null,
                    network ? info.ServerName : null,
                    network ? info.ShareName : null,
                    !network && portAddresses.TryGetValue(port, out var address) ? address : null,
                    (info.Status & StatusPaused) != 0));
            }
            return printers;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string? DefaultPrinter()
    {
        var size = 0;
        GetDefaultPrinter(null, ref size);
        if (size <= 0)
            return null;
        var name = new StringBuilder(size);
        return GetDefaultPrinter(name, ref size) ? name.ToString() : null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PrinterInfo2
    {
        public string? ServerName;
        public string? PrinterName;
        public string? ShareName;
        public string? PortName;
        public string? DriverName;
        public string? Comment;
        public string? Location;
        public IntPtr DevMode;
        public string? SepFile;
        public string? PrintProcessor;
        public string? Datatype;
        public string? Parameters;
        public IntPtr SecurityDescriptor;
        public uint Attributes;
        public uint Priority;
        public uint DefaultPriority;
        public uint StartTime;
        public uint UntilTime;
        public uint Status;
        public uint Jobs;
        public uint AveragePpm;
    }

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumPrinters(uint flags, string? name, uint level, IntPtr buffer, uint size, out uint needed, out uint returned);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetDefaultPrinter(StringBuilder? buffer, ref int size);
}
