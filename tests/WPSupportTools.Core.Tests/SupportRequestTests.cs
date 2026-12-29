using WPSupportTools.Core.Modules;
using WPSupportTools.Core.Telemetry;

namespace WPSupportTools.Core.Tests;

/// <summary>"Chamar suporte": a conversa do WhatsApp já aberta com a mensagem pronta.</summary>
public sealed class SupportRequestTests
{
    private static readonly SupportRequest Full = new(
        new UnitInfo("Widal", "Menino Deus"), "Problema na etiquetadora: Não sai nada", "a correção rodou, mas não resolveu",
        "3F9A1C", "123456789", "0.9.4", new DateTime(2026, 12, 28, 14, 5, 0));

    [Fact]
    public void Message_has_what_support_needs_to_start() =>
        Assert.Equal("""
            Olá! Preciso de ajuda do suporte.

            *Unidade:* Menino Deus (Widal)
            *Problema:* Problema na etiquetadora: Não sai nada
            *WP Support Tools:* a correção rodou, mas não resolveu
            *PC:* 3F9A1C
            *RustDesk:* 123456789
            *Quando:* 28/12 às 14:05 (versão 0.9.4)
            """.ReplaceLineEndings("\n"), Full.Message);

    [Fact]
    public void Unknown_data_is_left_out()
    {
        var message = (Full with { Unit = null, RustDeskId = null }).Message;
        Assert.DoesNotContain("Unidade", message);
        Assert.DoesNotContain("RustDesk", message);
        Assert.Contains("*PC:* 3F9A1C", message);
    }

    [Fact]
    public void License_and_users_never_go_and_formatting_is_not_broken()
    {
        var message = (Full with { Happened = "falhou *aqui*\r\ncom @01451fulano21 em C:\\Users\\maria\\x" }).Message;
        Assert.DoesNotContain("fulano", message);
        Assert.DoesNotContain("maria", message);
        Assert.Contains("falhou aqui com [licença]", message);
    }

    [Fact]
    public void Link_opens_the_conversation_in_whatsapp_web()
    {
        var link = Full.Link("5551999998888");
        Assert.StartsWith("https://web.whatsapp.com/send?phone=5551999998888&text=Ol%C3%A1%21%20Preciso", link);
        Assert.Contains("%0A", link);
        Assert.Equal(Full.Message, Uri.UnescapeDataString(link[(link.IndexOf("text=", StringComparison.Ordinal) + 5)..]));
    }

    [Fact]
    public void Open_whatsapp_program_gets_the_same_conversation_and_text() =>
        Assert.Equal(Full.Link("5551999998888").Replace("https://web.whatsapp.com/", "whatsapp://"), Full.AppLink("5551999998888"));

    [Fact]
    public void Screen_shows_the_message_without_the_bold_marks()
    {
        var lines = Full.Lines.ToList();
        Assert.Equal(("", "Olá! Preciso de ajuda do suporte."), lines[0]);
        Assert.Equal(("Unidade: ", "Menino Deus (Widal)"), lines[1]);
        Assert.Equal(7, lines.Count);
        Assert.DoesNotContain(lines, l => (l.Label + l.Text).Contains('*'));
    }

    [Fact]
    public void Even_a_huge_error_fits_in_the_address_windows_accepts() =>
        Assert.True((Full with { Unit = new UnitInfo("Santa Helena", new string('ã', 60)), Happened = new string('é', 5000) }).Link("5551999998888").Length < 2000);

    [Theory]
    [InlineData("5551999998888", "5551999998888")]
    [InlineData("+55 (51) 99999-8888", "5551999998888")]
    [InlineData("51 99999-8888", "5551999998888")]
    [InlineData("5133334444", "555133334444")]
    [InlineData("99998888", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Number_is_normalized_or_ignored(string? typed, string? expected) => Assert.Equal(expected, SupportRequest.NormalizeNumber(typed));

    [Theory]
    [InlineData("123456789\r\n", "123456789")]
    [InlineData("", null)]
    [InlineData("Installation and administrative privileges required!", null)]
    public void Only_a_real_rustdesk_id_is_used(string output, string? expected) => Assert.Equal(expected, SupportRequest.ReadRustDeskId(output));
}
