using WPSupportTools.Core.Platform;

namespace WPSupportTools.Core.Modules.Printing.Labels;

/// <param name="Candidates">Sem escolha (<paramref name="Printer"/> null) mas com Zebras ligadas que poderiam ser a certa:
/// a etapa testa quais respondem e, se ainda sobrar mais de uma, ajusta todas.</param>
public sealed record LabelPrinterChoice(InstalledPrinter? Printer, ZebraLanguage? Language, string Message)
{
    public IReadOnlyList<InstalledPrinter> Candidates { get; init; } = [];
}

/// <summary>
/// Escolhe a etiquetadora Zebra deste computador, sem adivinhar:
/// <list type="bullet">
///   <item>Nenhuma Zebra instalada → não escolhe.</item>
///   <item>A configurada no TSPrint para etiquetas, se estiver instalada e ativa (ligada e, se for USB, com o
///         aparelho conectado) → sempre essa, não importa quantas outras estejam ligadas.</item>
///   <item>Todas offline → não escolhe e avisa que está desligada/desconectada.</item>
///   <item>Uma só ligada → essa.</item>
///   <item>Mais de uma ligada → a conectada por USB agora (trocar a impressora deixa a antiga instalada, e o
///         Windows cria "(Copiar 1)"...); senão, deixando de fora as de porta USB sem aparelho e as de porta
///         LPT/COM, a única que sobrar,
///         a última que funcionou neste PC, qualquer uma se todas forem o mesmo aparelho (mesmo endereço de rede)
///         ou a padrão do Windows; senão não escolhe.</item>
/// </list>
/// </summary>
public static class LabelPrinterSelector
{
    /// <summary>Instalada deste PC numa porta paralela ou serial (LPT1:, COM3...). Conexões com outro PC não contam.</summary>
    internal static bool OnLegacyPort(InstalledPrinter printer) =>
        !printer.IsConnection &&
        System.Text.RegularExpressions.Regex.IsMatch(printer.PortName.Trim(), @"^(LPT|COM)\d+:?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <param name="tsprintLabelPrinter">Impressora de etiquetas configurada no TSPrint (null se não houver).</param>
    /// <param name="lastWorking">Última etiquetadora que funcionou neste computador (null se não houver).</param>
    public static LabelPrinterChoice Select(
        IReadOnlyList<InstalledPrinter> printers, string? tsprintLabelPrinter = null, string? lastWorking = null)
    {
        var zebras = printers.Where(p => ZebraModel.LanguageOf(p.DriverName) is not null).ToList();
        if (zebras.Count == 0)
            return new LabelPrinterChoice(null, null, "Nenhuma etiquetadora Zebra instalada neste computador.");

        // A do TSPrint é a que o UniLab usa: vale primeiro. Desligada ou numa porta USB sem aparelho (Zebra trocada),
        // segue as regras abaixo e a etapa do TSPrint passa a apontar para a escolhida.
        var fromTSPrint = string.IsNullOrWhiteSpace(tsprintLabelPrinter)
            ? null
            : zebras.FirstOrDefault(p => string.Equals(p.Name.Trim(), tsprintLabelPrinter.Trim(), StringComparison.OrdinalIgnoreCase));
        if (fromTSPrint is { IsOffline: false, UsbConnected: not false })
            return Chosen(fromTSPrint, " (configurada no TSPrint)");

        var online = zebras.Where(p => !p.IsOffline).ToList();
        if (online.Count == 0)
            return new LabelPrinterChoice(null, null,
                "A etiquetadora está desligada ou desconectada. Verifique se ela está ligada e com o cabo conectado.");

        if (online.Count == 1)
            return Chosen(online[0], "");

        var usb = online.Where(p => p.UsbConnected == true).ToList();
        if (usb.Count == 1)
            return Chosen(usb[0], " (conectada por USB)");

        // Várias conectadas por USB: decide entre elas. Nenhuma: fora as de porta USB sem aparelho (antigas) e as
        // instaladas numa porta paralela/serial (LPT1, COM1...), onde não há Zebra nos PCs das unidades.
        var candidates = usb.Count > 1 ? usb : online.Where(p => p.UsbConnected != false && !OnLegacyPort(p)).ToList();
        if (candidates.Count == 0)
            candidates = online;
        if (candidates.Count == 1)
            return Chosen(candidates[0], online.Any(OnLegacyPort) ? " (a outra instalada está numa porta LPT/COM, sem etiquetadora)" : "");

        // A última que funcionou neste PC (a funcionária respondeu "Funcionou").
        var remembered = string.IsNullOrWhiteSpace(lastWorking)
            ? null
            : candidates.FirstOrDefault(p => string.Equals(p.Name.Trim(), lastWorking.Trim(), StringComparison.OrdinalIgnoreCase));
        if (remembered is not null)
            return Chosen(remembered, " (a última que funcionou neste computador)");

        // Todas na mesma porta de rede (mesmo IP): é a mesma Zebra instalada várias vezes; qualquer uma serve.
        var address = candidates[0].PortAddress;
        if (!string.IsNullOrWhiteSpace(address) &&
            candidates.All(p => string.Equals(p.PortAddress, address, StringComparison.OrdinalIgnoreCase)))
        {
            var first = candidates.OrderBy(p => p.Name.Length).ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).First();
            return Chosen(first, $" (as {candidates.Count} instaladas são a mesma etiquetadora, endereço {address})");
        }

        var byDefault = candidates.SingleOrDefault(p => p.IsDefault);
        if (byDefault is not null)
            return Chosen(byDefault, " (padrão do Windows)");

        var names = string.Join(", ", candidates.Select(p => p.Name));
        return new LabelPrinterChoice(null, null, string.IsNullOrWhiteSpace(tsprintLabelPrinter)
            ? $"Há mais de uma etiquetadora ativa neste computador: {names}. " +
              "Não foi possível ver no TSPrint qual é a usada. Chame o técnico."
            : $"Há mais de uma etiquetadora ativa neste computador: {names}. " +
              $"O TSPrint está configurado para \"{tsprintLabelPrinter.Trim()}\", que " +
              $"{(fromTSPrint is null ? "não está instalada" : "está desligada ou desconectada")}. Chame o técnico.")
        {
            Candidates = candidates,
        };
    }

    private static LabelPrinterChoice Chosen(InstalledPrinter printer, string reason) =>
        new(printer, ZebraModel.LanguageOf(printer.DriverName), $"Etiquetadora: {printer.Name}{reason}.");
}
