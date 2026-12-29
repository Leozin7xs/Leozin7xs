using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Modules.Technician;
using WPSupportTools.Core.Platform;

namespace WPSupportTools.Core.Tests;

public sealed class TechnicianSetupTests
{
    private static string Encode(string password, int iterations = 100_000)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);
        return $"{iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }

    // ---- Senha ----

    [Fact]
    public void Right_password_enters_and_wrong_one_does_not()
    {
        var password = TechnicianPassword.Parse(Encode("café com Leite 1"))!;
        Assert.False(password.Check("cafe com Leite 1"));
        Assert.False(password.Check(""));
        Assert.Equal(2, password.FailedAttempts);
        Assert.True(password.Check("café com Leite 1"));
        Assert.Equal(0, password.FailedAttempts);
    }

    [Fact]
    public void After_five_errors_even_the_right_password_is_refused()
    {
        var password = TechnicianPassword.Parse(Encode("senha certa 123"))!;
        for (var i = 0; i < TechnicianPassword.MaxAttempts; i++)
            Assert.False(password.Check("errada"));
        Assert.True(password.IsLocked);
        Assert.False(password.Check("senha certa 123"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("senha-em-texto-puro")]
    [InlineData("1000.AAAAAAAAAAAAAAAAAAAAAA==.AAAA")]
    [InlineData("600000.###.###")]
    public void Missing_or_damaged_password_never_leaves_the_area_open(string? encoded) =>
        Assert.Null(TechnicianPassword.Parse(encoded));

    [Fact]
    public void Local_build_has_no_password() =>
        Assert.Null(TechnicianPassword.FromBuild(typeof(TechnicianPassword).Assembly));

    // ---- RustDesk ----

    [Fact]
    public void RustDesk_server_becomes_the_text_rustdesk_imports()
    {
        var json = """{"host":"rd.exemplo.test","relay":"rd.exemplo.test","api":"","key":"CHAVE+/="}""";
        var server = RustDeskServer.Parse(Convert.ToBase64String(Encoding.UTF8.GetBytes(json)))!;

        // Mesmo caminho do RustDesk ao importar: inverte, base64 de URL, JSON.
        var text = server.ToConfigText().ToCharArray();
        Array.Reverse(text);
        var base64 = new string(text).Replace('-', '+').Replace('_', '/');
        var read = JsonDocument.Parse(Convert.FromBase64String(base64.PadRight((base64.Length + 3) / 4 * 4, '='))).RootElement;

        Assert.Equal("rd.exemplo.test", read.GetProperty("host").GetString());
        Assert.Equal("CHAVE+/=", read.GetProperty("key").GetString());
        Assert.DoesNotContain("=", server.ToConfigText());
        Assert.Equal(0, server.ToClipboardText().Length % 4);
        Assert.EndsWith(server.ToConfigText(), server.ToClipboardText());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("não é base64")]
    [InlineData("e30=")]
    public void Damaged_rustdesk_server_is_ignored(string? encoded) => Assert.Null(RustDeskServer.Parse(encoded));

    private static string Release(string url, string digest, string name = "rustdesk-1.5.5-x86_64.msi") => JsonSerializer.Serialize(new
    {
        assets = new object[]
        {
            new { name = "rustdesk-1.5.5-x86_64.exe", browser_download_url = "https://x", digest = "sha256:0", size = 1 },
            new { name, browser_download_url = url, digest, size = 1000 },
        },
    });

    [Fact]
    public void RustDesk_installer_needs_the_official_address_and_the_sha256()
    {
        var sha = new string('a', 64);
        const string url = "https://github.com/rustdesk/rustdesk/releases/download/1.5.5/rustdesk-1.5.5-x86_64.msi";
        Assert.Equal(sha, WindowsProgramInstaller.ReadRustDeskRelease(Release(url, "sha256:" + sha))!.Sha256);
        Assert.Null(WindowsProgramInstaller.ReadRustDeskRelease(Release("https://outro.test/rustdesk.msi", "sha256:" + sha)));
        Assert.Null(WindowsProgramInstaller.ReadRustDeskRelease(Release(url, "")));
        Assert.Null(WindowsProgramInstaller.ReadRustDeskRelease(Release(url, "sha256:" + sha, "rustdesk-1.5.5-aarch64.msi")));
    }

    // ---- Instalar ----

    private static SetupProgram Program(string id) => SetupCatalog.Programs.Single(p => p.Id == id);

    [Fact]
    public async Task List_shows_what_the_pc_already_has()
    {
        var setup = new ProgramSetup(new FakeInstaller { Names = { "WinRAR 7.10 (64-bit)", "Rustdesk Custom", "Google Chrome" } }, new NullLog());

        var list = await setup.ReadAsync(CancellationToken.None);

        Assert.Equal("WinRAR 7.10 (64-bit)", list.Single(p => p.Program.Name == "WinRAR").InstalledAs);
        Assert.NotNull(list.Single(p => p.Program.Name == "Google Chrome").InstalledAs);
        // "Rustdesk Custom" é o suporte do UniLab, não o RustDesk da WP.
        Assert.Null(list.Single(p => p.Program.Id == SetupCatalog.RustDeskId).InstalledAs);
    }

    [Fact]
    public async Task Installs_and_checks_that_it_is_really_there()
    {
        var installer = new FakeInstaller();
        var setup = new ProgramSetup(installer, new NullLog());

        Assert.Equal(SetupOutcome.Installed, (await setup.InstallAsync(Program("AnyDesk.AnyDesk"), CancellationToken.None)).Outcome);
        Assert.Equal(SetupOutcome.AlreadyInstalled, (await setup.InstallAsync(Program("AnyDesk.AnyDesk"), CancellationToken.None)).Outcome);
        Assert.Equal(["AnyDesk.AnyDesk"], installer.Installed);
    }

    [Fact]
    public async Task Installer_that_ends_without_installing_is_a_failure()
    {
        var setup = new ProgramSetup(new FakeInstaller { Silent = true }, new NullLog());
        var result = await setup.InstallAsync(Program("RARLab.WinRAR"), CancellationToken.None);
        Assert.Equal(SetupOutcome.Failed, result.Outcome);
    }

    [Fact]
    public async Task Error_becomes_a_reason_and_the_note_is_shown()
    {
        var failed = await new ProgramSetup(new FakeInstaller { Error = "sem internet" }, new NullLog())
            .InstallAsync(Program("RARLab.WinRAR"), CancellationToken.None);
        Assert.Contains("sem internet", failed.Message);

        var noted = await new ProgramSetup(new FakeInstaller { Note = "Servidor da WP configurado." }, new NullLog())
            .InstallAsync(Program(SetupCatalog.RustDeskId), CancellationToken.None);
        Assert.Equal("Instalado. Servidor da WP configurado.", noted.Message);
    }

    [Fact]
    public async Task Rustdesk_already_there_without_the_server_is_configured_by_the_app()
    {
        var installer = new FakeInstaller { Names = { "RustDesk" }, Pending = "Instalado, mas falta o servidor da WP" };
        var setup = new ProgramSetup(installer, new NullLog());

        var row = (await setup.ReadAsync(CancellationToken.None)).Single(p => p.Program.Id == SetupCatalog.RustDeskId);
        Assert.Equal("RustDesk", row.InstalledAs);
        Assert.NotNull(row.Pending);

        var result = await setup.InstallAsync(row.Program, CancellationToken.None);
        Assert.Equal("Já estava instalado. Servidor da WP configurado.", result.Message);
        Assert.Empty(installer.Installed);
        Assert.Null((await setup.ReadAsync(CancellationToken.None)).Single(p => p.Program.Id == SetupCatalog.RustDeskId).Pending);

        await setup.InstallAsync(row.Program, CancellationToken.None);
        Assert.Equal(1, installer.Finished);   // já configurado: não grava de novo
    }

    [Fact]
    public async Task New_rustdesk_gets_the_server_right_after_installing()
    {
        var installer = new FakeInstaller { Pending = "falta" };
        var result = await new ProgramSetup(installer, new NullLog()).InstallAsync(Program(SetupCatalog.RustDeskId), CancellationToken.None);
        Assert.Equal((SetupOutcome.Installed, "Instalado. Servidor da WP configurado."), (result.Outcome, result.Message));
    }

    [Fact]
    public async Task Server_that_rustdesk_refuses_is_not_reported_as_done()
    {
        var installer = new FakeInstaller { Names = { "RustDesk" }, Pending = "falta", FinishError = "o RustDesk não aceitou" };
        var result = await new ProgramSetup(installer, new NullLog()).InstallAsync(Program(SetupCatalog.RustDeskId), CancellationToken.None);
        Assert.Equal(SetupOutcome.Incomplete, result.Outcome);
        Assert.Contains("não aceitou", result.Message);
    }

    [Theory]
    [InlineData("rd.exemplo.test\r\n", "rd.exemplo.test", true)]
    [InlineData("\r\n", "", true)]
    [InlineData("\r\n", "rd.exemplo.test", false)]
    [InlineData("rd.exemplo.test.outro.test", "rd.exemplo.test", false)]
    [InlineData("Installation and administrative privileges required!", "rd.exemplo.test", false)]
    public void Rustdesk_answer_must_be_exactly_the_expected_value(string output, string expected, bool same) =>
        Assert.Equal(same, WindowsProgramInstaller.IsOptionValue(output, expected));

    // ---- Convert Touch e Office ----

    [Fact]
    public void Convert_touch_uses_the_newest_64_bit_msi_of_the_page()
    {
        const string site = "https://touch.convertcompany.com.br/files/convert-touch-";
        var html = $"""<a href="{site}3.2.3_ia32.exe">x</a><a href="{site}3.9.0_x64.msi">x</a><a href="{site}3.10.1_x64.msi">x</a><a href="{site}3.10.1_x64.exe">x</a>""";
        Assert.Equal(site + "3.10.1_x64.msi", ConvertTouchInstaller.NewestMsi(html));
        Assert.Null(ConvertTouchInstaller.NewestMsi("""<a href="https://outro.test/files/convert-touch-9.0.0_x64.msi">x</a>"""));
    }

    [Fact]
    public void Office_is_only_for_who_marks_it_and_never_replaces_one_already_there()
    {
        var office = SetupCatalog.Programs.Single(p => p.Source == ProgramSource.MicrosoftOffice);
        Assert.False(office.StartsChecked);
        Assert.All(SetupCatalog.Programs.Where(p => p != office), p => Assert.True(p.StartsChecked));
        foreach (var name in new[] { "Microsoft Office Professional Plus 2016 - pt-br", "Microsoft Office Home and Business 2021 - pt-br", "Microsoft 365 - pt-br" })
            Assert.NotNull(SetupCatalog.InstalledNameOf(office, [name]));
        Assert.Null(SetupCatalog.InstalledNameOf(office, ["Microsoft Edge", "Microsoft OneDrive"]));
    }

    [Fact]
    public void Office_configuration_is_the_portuguese_edition_support_uses()
    {
        var add = System.Xml.Linq.XDocument.Parse(OfficeSetup.Configuration).Root!.Element("Add")!;
        Assert.Equal("ProPlusRetail", add.Element("Product")!.Attribute("ID")!.Value);
        Assert.Equal("pt-br", add.Element("Product")!.Element("Language")!.Attribute("ID")!.Value);
        Assert.StartsWith("https://officecdn.microsoft.com/", OfficeSetup.Url);
    }

    [Fact]
    public async Task Only_programs_of_the_list_can_be_installed() =>
        await Assert.ThrowsAsync<ArgumentException>(() => new ProgramSetup(new FakeInstaller(), new NullLog())
            .InstallAsync(new SetupProgram("Outro.Programa", "Outro", "", ["Outro"]), CancellationToken.None));

    private sealed class FakeInstaller : IProgramInstaller
    {
        public List<string> Names { get; } = [];
        public List<string> Installed { get; } = [];
        public bool Silent { get; init; }
        public string? Error { get; init; }
        public string? Note { get; init; }
        public string? Pending { get; set; }
        public string? FinishError { get; init; }
        public int Finished { get; private set; }

        public Task<string?> PendingSetupAsync(SetupProgram program, CancellationToken cancellationToken) =>
            Task.FromResult(program.Id == SetupCatalog.RustDeskId ? Pending : null);

        public Task<string> FinishSetupAsync(SetupProgram program, CancellationToken cancellationToken)
        {
            if (FinishError is not null)
                throw new InvalidOperationException(FinishError);
            Finished++;
            Pending = null;
            return Task.FromResult("Servidor da WP configurado.");
        }

        public Task<IReadOnlyList<string>> InstalledNamesAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<string>>(Names.ToList());

        public Task<string?> InstallAsync(SetupProgram program, CancellationToken cancellationToken)
        {
            if (Error is not null)
                throw new InvalidOperationException(Error);
            Installed.Add(program.Id);
            if (!Silent)
                Names.Add(program.InstalledNames[0]);
            return Task.FromResult(Note);
        }
    }

    private sealed class NullLog : IAppLog
    {
        public string LogDirectory => "";
        public void Write(LogLevel level, string message) { }
    }
}
