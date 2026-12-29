using System.Management;

namespace WPSupportTools.Core.Platform;

/// <summary>Tira o "offline" ou a pausa de uma impressora deste PC. Precisa de administrador.</summary>
public interface IPrinterOnline
{
    /// <returns>false se não havia nada para mudar.</returns>
    bool BringOnline(InstalledPrinter printer);

    /// <summary>Desmarca "Pausar impressão" na janela da fila.</summary>
    /// <returns>false se o Windows não aceitou.</returns>
    bool Resume(InstalledPrinter printer);
}

/// <summary>
/// Primeiro desmarca "Usar impressora offline". Em impressora de rede, se não era isso ou se o offline voltou, desliga o
/// "Status SNMP" da porta: é por ele que o Windows pergunta o estado, e uma impressora que não responde a essa pergunta
/// aparece offline mesmo imprimindo. O efeito colateral é o Windows não avisar mais "sem papel" nessa impressora.
/// </summary>
internal sealed class WindowsPrinterOnline : IPrinterOnline
{
    private readonly HashSet<string> _broughtBack = new(StringComparer.OrdinalIgnoreCase);

    public bool BringOnline(InstalledPrinter printer)
    {
        var cleared = Change("SELECT * FROM Win32_Printer WHERE WorkOffline = TRUE AND Local = TRUE", printer.Name, "WorkOffline");
        var first = _broughtBack.Add(printer.Name);
        if (printer.PortAddress is null || (cleared && first))
            return cleared;
        return Change("SELECT * FROM Win32_TCPIPPrinterPort WHERE SNMPEnabled = TRUE", printer.PortName, "SNMPEnabled") || cleared;
    }

    public bool Resume(InstalledPrinter printer)
    {
        using var searcher = new ManagementObjectSearcher("SELECT * FROM Win32_Printer WHERE Local = TRUE");
        using var found = searcher.Get();
        var resumed = false;
        foreach (var item in found.Cast<ManagementObject>())
        {
            using (item)
            {
                if (string.Equals(item["Name"] as string, printer.Name, StringComparison.OrdinalIgnoreCase))
                    resumed = Convert.ToUInt32(item.InvokeMethod("Resume", null)) == 0;
            }
        }
        return resumed;
    }

    /// <summary>Muda para falso a opção do item com esse nome.</summary>
    private static bool Change(string query, string name, string option)
    {
        using var searcher = new ManagementObjectSearcher(query);
        using var found = searcher.Get();
        var changed = false;
        foreach (var item in found.Cast<ManagementObject>())
        {
            using (item)
            {
                if (!string.Equals(item["Name"] as string, name, StringComparison.OrdinalIgnoreCase))
                    continue;
                item[option] = false;
                item.Put();
                changed = true;
            }
        }
        return changed;
    }
}
