namespace WPSupportTools.Core.Platform;

/// <summary>Impressora instalada no Windows (somente o necessário para identificá-la).</summary>
/// <param name="Problem">O que o Windows diz que precisa de atenção na impressora (ex.: "sem papel"), ou null.</param>
/// <param name="UsbConnected">Porta USB: true com o aparelho conectado, false com a porta sem aparelho
/// (impressora trocada, cabo solto ou desligada); null fora de porta USB ou sem como saber.</param>
/// <param name="ServerName">Impressora compartilhada por outro computador: o computador (ex.: "\\192.168.0.107"); null se for deste PC.</param>
/// <param name="ShareName">Nome do compartilhamento no outro computador.</param>
/// <param name="IsPaused">Fila em pausa ("Pausar impressão").</param>
/// <param name="PortAddress">Porta de rede: o IP/nome do aparelho (ex.: "192.168.0.50"); null fora de porta de rede
/// ou sem como saber. Duas impressoras com o mesmo endereço são o mesmo aparelho instalado duas vezes.</param>
/// <param name="DiscoveredAddress">Porta "WSD-...": o último endereço em que o Windows achou a impressora. Pode estar
/// velho sem atrapalhar a impressão, porque o Windows a procura de novo sozinho.</param>
public sealed record InstalledPrinter(
    string Name, string DriverName, string PortName, bool IsOffline, bool IsDefault, string? Problem = null,
    bool? UsbConnected = null, string? ServerName = null, string? ShareName = null, string? PortAddress = null,
    bool IsPaused = false, string? DiscoveredAddress = null)
{
    /// <summary>Conexão com impressora compartilhada por outro computador (\\servidor\impressora).</summary>
    public bool IsConnection => !string.IsNullOrEmpty(ServerName) && Name.StartsWith(@"\\", StringComparison.Ordinal);
}

/// <summary>Impressoras instaladas (somente leitura).</summary>
public interface IPrinterCatalog
{
    IReadOnlyList<InstalledPrinter> List();

    /// <summary>Observação da última listagem para o log (ex.: o WMI falhou e a lista veio do spooler), ou null.</summary>
    string? LastNote => null;
}

/// <summary>
/// Preferências de impressão do usuário atual para uma impressora (as mesmas da tela
/// "Preferências de impressão"), no formato DEVMODE do Windows. Não exige administrador.
/// </summary>
public interface IPrinterPreferences
{
    byte[] Read(string printerName);

    /// <summary>Grava; o próprio driver valida e completa os dados antes de gravar.</summary>
    void Write(string printerName, byte[] devMode);
}

/// <summary>Envia comandos diretamente à impressora (RAW), pela fila do Windows.</summary>
public interface IRawPrinter
{
    void Send(string printerName, string documentName, byte[] data);
}
