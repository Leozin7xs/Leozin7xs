using System.Diagnostics;
using System.Management;
using Microsoft.Win32;
using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Modules.Printing.Labels;

namespace WPSupportTools.Core.Platform;

/// <summary>Impressora USB conectada que o Windows deixou marcada como "Usar impressora offline".</summary>
public interface IPrinterOnline
{
    /// <returns>Nomes das que voltaram para online agora.</returns>
    IReadOnlyList<string> FixFalseOffline();
}

/// <summary>
/// Ajustes do Windows que deixam a comunicação com a impressora estável. Feitos pelo serviço (conta de sistema).
/// Cada um só vale quando o PC tem o caso (impressora USB, impressora compartilhada), e o log diz o que mudou.
/// </summary>
public sealed class WindowsPrinterStability(IAppLog log) : IPrinterOnline
{
    // powercfg: "Configurações USB" → "Configuração da suspensão seletiva USB".
    private const string UsbSettings = "2a737441-1930-4402-8d77-b2bebba308a3";
    private const string UsbSelectiveSuspend = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";

    private static readonly string[] PrinterUsbServices = ["usbhub", "usbhub3", "usbprint"];

    private readonly HashSet<string> _offlineBefore = new(StringComparer.OrdinalIgnoreCase);

    public void Apply()
    {
        Try("economia de energia do USB", () =>
        {
            if (WmiPrinterCatalog.UsbPorts().Count == 0)
                return;
            PowerCfg("/setacvalueindex", "scheme_current", UsbSettings, UsbSelectiveSuspend, "0");
            PowerCfg("/setactive", "scheme_current");
            var changed = KeepUsbAwake();
            if (changed > 0)
                log.Write(LogLevel.Info, $"Estabilidade: o Windows não desliga mais {changed} porta(s) USB para economizar energia.");
        });
        Try("suspensão do PC com impressora compartilhada", () =>
        {
            if (!SharesPrinter())
                return;
            PowerCfg("/change", "standby-timeout-ac", "0");
            log.Write(LogLevel.Info, "Estabilidade: este PC compartilha impressora; ligado na tomada, ele não dorme mais sozinho.");
        });
    }

    /// <summary>Desmarca "O computador pode desligar o dispositivo para economizar energia" nos hubs e impressoras USB.</summary>
    private static int KeepUsbAwake()
    {
        var changed = 0;
        using var searcher = new ManagementObjectSearcher(new ManagementScope(@"root\wmi"), new ObjectQuery("SELECT * FROM MSPower_DeviceEnable"));
        using var found = searcher.Get();
        foreach (var item in found.Cast<ManagementObject>())
        {
            using (item)
            {
                if (item["Enable"] is not true || item["InstanceName"] is not string instance || !IsPrinterUsb(instance))
                    continue;
                item["Enable"] = false;
                item.Put();
                changed++;
            }
        }
        return changed;
    }

    /// <summary>"USB\ROOT_HUB30\4&amp;...&amp;0_0" → serviço do aparelho no registro.</summary>
    private static bool IsPrinterUsb(string instanceName)
    {
        if (!instanceName.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase))
            return false;
        var end = instanceName.LastIndexOf('_');
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{(end > 0 ? instanceName[..end] : instanceName)}");
        return key?.GetValue("Service") is string service && PrinterUsbServices.Contains(service, StringComparer.OrdinalIgnoreCase);
    }

    private static bool SharesPrinter()
    {
        using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_Printer WHERE Shared = TRUE AND Local = TRUE");
        using var found = searcher.Get();
        return found.Count > 0;
    }

    /// <summary>
    /// Só impressoras deste PC, em porta USB com o aparelho conectado, e só na segunda conferência seguida: ao religar,
    /// o próprio Windows costuma tirar o "offline" em segundos.
    /// </summary>
    public IReadOnlyList<string> FixFalseOffline()
    {
        var ports = WmiPrinterCatalog.UsbPorts();
        var now = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fixedPrinters = new List<string>();
        using var searcher = new ManagementObjectSearcher("SELECT * FROM Win32_Printer WHERE WorkOffline = TRUE AND Local = TRUE");
        using var found = searcher.Get();
        foreach (var item in found.Cast<ManagementObject>())
        {
            using (item)
            {
                if (item["Name"] is not string name || item["PortName"] is not string port || !ports.TryGetValue(port, out var linked) || !linked)
                    continue;
                if (!_offlineBefore.Contains(name))
                {
                    now.Add(name);
                    continue;
                }
                item["WorkOffline"] = false;
                item.Put();
                fixedPrinters.Add(name);
            }
        }
        _offlineBefore.Clear();
        _offlineBefore.UnionWith(now);
        return fixedPrinters;
    }

    private static void PowerCfg(params string[] arguments)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("powercfg não abriu");
        if (!process.WaitForExit(30_000) || process.ExitCode != 0)
            throw new InvalidOperationException($"powercfg {arguments[0]} falhou");
    }

    private void Try(string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is ManagementException or InvalidOperationException or System.ComponentModel.Win32Exception or
                                       UnauthorizedAccessException or System.Runtime.InteropServices.COMException or System.Security.SecurityException)
        {
            log.Write(LogLevel.Warning, $"Estabilidade: não deu para ajustar {what}: {ex.Message}");
        }
    }
}

/// <summary>Ajustes do usuário do Windows (sem administrador): a cada entrada no Windows e ao abrir o app.</summary>
public static class PrinterUserSettings
{
    private const string WindowsKey = @"Software\Microsoft\Windows NT\CurrentVersion\Windows";

    public static void Apply(PlatformServices platform, IAppLog log)
    {
        try
        {
            KeepDefaultPrinter(log);
            ZebraGraphicsKeeper.Apply(platform.Printers, platform.Preferences, log);
        }
        catch (Exception ex) when (ex is ManagementException or InvalidOperationException or System.ComponentModel.Win32Exception or
                                       UnauthorizedAccessException or System.Runtime.InteropServices.COMException or System.Security.SecurityException or IOException)
        {
            log.Write(LogLevel.Warning, $"Ajustes das impressoras: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Desliga "Permitir que o Windows gerencie minha impressora padrão": ligada, a padrão vira a última usada, e o app
    /// escolhe a A4 pela padrão. Não troca qual é a padrão agora.
    /// </summary>
    private static void KeepDefaultPrinter(IAppLog log)
    {
        using var key = Registry.CurrentUser.OpenSubKey(WindowsKey, writable: true);
        if (key is null || key.GetValue("LegacyDefaultPrinterMode") is 1)
            return;
        key.SetValue("LegacyDefaultPrinterMode", 1, RegistryValueKind.DWord);
        log.Write(LogLevel.Info, "A impressora padrão não muda mais sozinha (o Windows trocava pela última usada).");
    }
}
