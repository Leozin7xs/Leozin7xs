using System.Reflection;
using System.Text.RegularExpressions;
using WPSupportTools.Core.Telemetry;

namespace WPSupportTools.Core.Modules;

/// <summary>
/// Pedido de ajuda pelo WhatsApp: abre a conversa com o suporte e a mensagem já escrita. O app não envia nada: quem
/// aperta "enviar" é a funcionária, no WhatsApp Web dela.
/// </summary>
/// <param name="Problem">O botão que ela usou (ex.: "Impressora A4 não está imprimindo").</param>
/// <param name="Happened">Como terminou a correção automática.</param>
/// <param name="PcCode">Código curto do PC, o mesmo do painel.</param>
/// <param name="RustDeskId">Para o suporte já entrar no PC; null se não tiver. A senha nunca vai.</param>
public sealed partial record SupportRequest(
    UnitInfo? Unit, string Problem, string Happened, string PcCode, string? RustDeskId, string Version, DateTime When)
{
    private const int MaxHappened = 160;   // o endereço inteiro precisa caber no que o Windows aceita (cerca de 2000)

    /// <summary>Número do suporte, injetado pela compilação no GitHub (segredo WPST_WHATSAPP). Null = sem o botão.</summary>
    public static string? NumberFromBuild(Assembly? entry = null) =>
        NormalizeNumber((entry ?? Assembly.GetEntryAssembly())?
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "SupportWhatsApp")?.Value);

    /// <summary>Só números, com o 55 do Brasil. Null se faltar o DDD ou não for um telefone.</summary>
    internal static string? NormalizeNumber(string? typed)
    {
        var digits = string.Concat((typed ?? "").Where(char.IsAsciiDigit));
        return digits.Length switch
        {
            10 or 11 => "55" + digits,
            12 or 13 when digits.StartsWith("55", StringComparison.Ordinal) => digits,
            _ => null,
        };
    }

    public string Message => string.Join('\n', new[]
    {
        "Olá! Preciso de ajuda do suporte.",
        "",
        Unit is null ? null : $"*Unidade:* {Unit.Unit} ({Unit.Laboratory})",
        $"*Problema:* {Problem}",
        $"*WP Support Tools:* {Clean(Happened)}",
        $"*PC:* {PcCode}",
        RustDeskId is null ? null : $"*RustDesk:* {RustDeskId}",
        $"*Quando:* {When:dd/MM} às {When:HH:mm} (versão {Version})",
    }.Where(line => line is not null));

    /// <summary>Direto no WhatsApp Web, que é o que as unidades usam (o wa.me abriria uma página a mais no caminho).</summary>
    public string Link(string number) => $"https://web.whatsapp.com/send?phone={number}&text={Uri.EscapeDataString(Message)}";

    /// <summary>O mesmo pedido, para o programa do WhatsApp (o da Microsoft Store).</summary>
    public string AppLink(string number) => $"whatsapp://send?phone={number}&text={Uri.EscapeDataString(Message)}";

    /// <summary>A mensagem para mostrar na tela, sem os asteriscos que o WhatsApp usa para o negrito.</summary>
    public IEnumerable<(string Label, string Text)> Lines =>
        from line in Message.Split('\n')
        where line.Length > 0
        let match = LabeledLine().Match(line)
        select match.Success ? (match.Groups[1].Value + " ", match.Groups[2].Value) : ("", line);

    /// <summary>Resposta de "rustdesk --get-id". Null se não for um ID (ex.: uma mensagem de erro).</summary>
    public static string? ReadRustDeskId(string output) => RustDeskIdFormat().IsMatch(output.Trim()) ? output.Trim() : null;

    private static string Clean(string text)
    {
        var line = Spaces().Replace(LogRedactor.Redact(text).Replace("*", ""), " ").Trim();
        return line.Length <= MaxHappened ? line : line[..MaxHappened].TrimEnd() + "...";
    }

    [GeneratedRegex(@"^\*(.+?:)\* (.*)$")]
    private static partial Regex LabeledLine();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{6,16}$")]
    private static partial Regex RustDeskIdFormat();
}
