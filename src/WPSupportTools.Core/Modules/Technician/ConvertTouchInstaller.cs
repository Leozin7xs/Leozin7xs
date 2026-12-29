using System.Text.RegularExpressions;

namespace WPSupportTools.Core.Modules.Technician;

/// <summary>
/// Convert Touch (telefone do Convert Voice IP): o endereço do instalador vem da página de download da Convert. O site
/// não publica o SHA-256; o arquivo só é aceito com a assinatura digital válida da Convert.
/// </summary>
public static partial class ConvertTouchInstaller
{
    /// <summary>Endereço curto da Convert para a página de download.</summary>
    public const string Page = "https://touch.convertcompany.com.br/l";

    /// <summary>A versão mais nova do .msi de 64 bits na página. Null se não houver.</summary>
    public static string? NewestMsi(string html) => MsiAddress().Matches(html)
        .MaxBy(m => Version.TryParse(m.Groups["version"].Value, out var version) ? version : new Version(0, 0))?.Value;

    [GeneratedRegex(@"https://touch\.convertcompany\.com\.br/files/convert-touch-(?<version>\d+(?:\.\d+){1,3})_x64\.msi")]
    private static partial Regex MsiAddress();
}
