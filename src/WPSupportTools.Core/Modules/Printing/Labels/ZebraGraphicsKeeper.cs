using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Platform;

namespace WPSupportTools.Core.Modules.Printing.Labels;

/// <summary>
/// Deixa os gráficos de TODAS as Zebras do usuário em "None" (ZPL: Interpolação em Clipart, até o fim; driver antigo:
/// Dithering None), mesmo as que não são a do TSPrint. Roda em silêncio a cada entrada no Windows e ao abrir o app.
/// Só mexe nos gráficos: tamanho, escuridão e o resto ficam com o botão "Problema na etiquetadora".
/// </summary>
public static class ZebraGraphicsKeeper
{
    /// <returns>Impressoras corrigidas agora.</returns>
    public static IReadOnlyList<string> Apply(IPrinterCatalog printers, IPrinterPreferences preferences, IAppLog log)
    {
        var changed = new List<string>();
        foreach (var printer in printers.List().Where(p => ZebraModel.LanguageOf(p.DriverName) is not null))
        {
            try
            {
                var current = preferences.Read(printer.Name);
                if (!ZebraGraphics.IsKnownLayout(current))
                {
                    log.Write(LogLevel.Warning, $"Gráficos da Zebra: '{printer.Name}' ({printer.DriverName}): {ZebraGraphics.Describe(current)}.");
                    continue;
                }
                if (ZebraGraphics.IsGraphicsNone(current))
                    continue;

                preferences.Write(printer.Name, ZebraGraphics.WithGraphicsNone(current));
                var after = preferences.Read(printer.Name);
                if (ZebraGraphics.IsGraphicsNone(after))
                {
                    changed.Add(printer.Name);
                    log.Write(LogLevel.Info, $"Gráficos da Zebra: '{printer.Name}' estava fora do None; corrigido.");
                }
                else
                {
                    log.Write(LogLevel.Warning, $"Gráficos da Zebra: '{printer.Name}' não aceitou o None: {ZebraGraphics.Describe(after)}.");
                }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or ArgumentException or InvalidOperationException)
            {
                // Uma impressora com problema não impede as outras.
                log.Write(LogLevel.Warning, $"Gráficos da Zebra: '{printer.Name}': {ex.Message}");
            }
        }
        return changed;
    }
}
