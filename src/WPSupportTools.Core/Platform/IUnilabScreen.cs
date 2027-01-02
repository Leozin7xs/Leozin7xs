using WPSupportTools.Core.Modules.Unilab;

namespace WPSupportTools.Core.Platform;

/// <summary>
/// Usa a tela do UniLab novo que está aberto, como uma pessoa faria. O UniLab só lê o config.json quando abre, mas o que é
/// salvo em Ajustes vale na hora e não recarrega o sistema: assim ninguém perde um cadastro no meio.
/// Roda na sessão de quem está usando o PC. Todos devolvem null se deu certo, ou o motivo (para o log).
/// </summary>
public interface IUnilabScreen
{
    /// <summary>Desliga e liga a impressão (TSPrint). Se já estava desligada, só liga.</summary>
    Task<string?> RestartPrintingAsync(CancellationToken cancellationToken);

    /// <summary>Muda, em Ajustes, a conexão do TSPrint e/ou as pastas informadas, e salva.</summary>
    Task<string?> ApplyAsync(UnilabConnection? connection, IReadOnlyList<UnilabCloud.PrinterRule> rules, CancellationToken cancellationToken);
}

/// <summary>Conexão do TSPrint do UniLab, sempre no padrão da WP.</summary>
public sealed record UnilabConnection(string BaseUrl, string AdminCode, string RdpUser, string Password);
