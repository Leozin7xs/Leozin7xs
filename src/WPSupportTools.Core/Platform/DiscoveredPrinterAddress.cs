using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WPSupportTools.Core.Platform;

/// <summary>
/// Endereço de impressora em porta "WSD-...", a que o Windows cria ao achar a impressora sozinho na rede. A porta só guarda o
/// identificador da impressora; o endereço fica nas propriedades do dispositivo encontrado (IPP ou WSD). Somente leitura.
/// </summary>
internal static class DiscoveredPrinterAddress
{
    private const string Ports = @"SYSTEM\CurrentControlSet\Control\Print\Monitors\WSD Port\Ports";

    /// <summary>Endereço do aparelho na rede ("192.168.1.247" ou "http://192.168.1.82:631/ipp/print").</summary>
    private static readonly DevPropKey NetworkAddress = new(new Guid("A35996AB-11CF-4935-8B61-A6761081ECDF"), 12);

    /// <summary>DEVPKEY_Device_LocationInfo.</summary>
    private static readonly DevPropKey LocationInfo = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 15);

    public static bool IsDiscoveredPort(string portName) => portName.StartsWith("WSD-", StringComparison.OrdinalIgnoreCase);

    public static string? Of(string portName)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"{Ports}\{portName}");
            if (key?.GetValue("Printer UUID") is not string uuid || !Guid.TryParse(uuid, out var id))
                return null;
            string[] devices = [$@"SWD\IPP\{id:D}", $@"SWD\DAFWSDProvider\urn:uuid:{id:D}"];
            return Best(devices.SelectMany(d => new[] { Read(d, NetworkAddress), Read(d, LocationInfo) }));
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    /// <summary>Prefere IPv4 ou nome; um IPv6 local só serve com o número da placa ("%11").</summary>
    internal static string? Best(IEnumerable<string?> found)
    {
        var hosts = found.Select(HostOf).OfType<string>().ToList();
        return hosts.FirstOrDefault(h => !h.Contains(':')) ?? hosts.FirstOrDefault();
    }

    private static string? HostOf(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var host = text.Trim();
        if (host.IndexOf("://", StringComparison.Ordinal) is var scheme and >= 0)
        {
            host = host[(scheme + 3)..].Split('/')[0];
            host = host.StartsWith('[') ? host[1..].Split(']')[0] : host.Split(':')[0];
        }
        if (IPAddress.TryParse(host, out var ip))
            return ip.AddressFamily == AddressFamily.InterNetworkV6 && ip.IsIPv6LinkLocal && ip.ScopeId == 0 ? null : host;
        return Uri.CheckHostName(host) == UriHostNameType.Dns ? host : null;
    }

    private static string? Read(string device, DevPropKey property)
    {
        const uint includeAbsent = 1;   // CM_LOCATE_DEVNODE_PHANTOM: impressora desligada some da lista, mas o endereço fica
        const uint stringType = 0x12;
        if (CM_Locate_DevNodeW(out var node, device, includeAbsent) != 0)
            return null;
        var buffer = new char[1024];
        var size = (uint)buffer.Length * sizeof(char);
        return CM_Get_DevNode_PropertyW(node, in property, out var type, buffer, ref size, 0) == 0 && type == stringType
            ? new string(buffer, 0, (int)size / sizeof(char)).TrimEnd('\0')
            : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct DevPropKey(Guid category, uint id)
    {
        public readonly Guid Category = category;
        public readonly uint Id = id;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_PropertyW(uint node, in DevPropKey key, out uint type, [Out] char[] buffer, ref uint size, uint flags);
}
