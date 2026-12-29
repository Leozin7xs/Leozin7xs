using WPSupportTools.Core.Modules.Technician;
using WPSupportTools.Core.Platform;

namespace WPSupportTools.Core.Tests;

/// <summary>Instalar direto do site oficial, com os endereços e códigos do catálogo público da Microsoft (winget-pkgs).</summary>
public sealed class OfficialInstallerTests
{
    private const string A = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string B = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

    // Trechos dos arquivos reais de 28/12/2026 (códigos trocados).
    private const string Chrome = $$"""
        # Created with YamlCreate.ps1
        PackageIdentifier: Google.Chrome
        InstallerType: wix
        Scope: machine
        Protocols:
        - http
        AppsAndFeaturesEntries:
        - UpgradeCode: '{C1DFDF69-5945-32F2-A35E-EE94C99C7CF4}'
        Installers:
        - Architecture: x86
          InstallerUrl: https://dl.google.com/dl/chrome/install/googlechromestandaloneenterprise.msi
          InstallerSha256: {{A}}
        - Architecture: x64
          InstallerUrl: https://dl.google.com/dl/chrome/install/googlechromestandaloneenterprise64.msi
          InstallerSha256: {{B}}
          ProductCode: '{3BB9EA8C-8ED1-32BE-B987-81824D84FA03}'
        ManifestType: installer
        """;

    private const string AnyDesk = $$"""
        InstallerType: exe
        Scope: machine
        InstallerSwitches:
          Silent: --install "C:\Program Files (x86)\AnyDesk" --silent
          Interactive: --install "C:\Program Files (x86)\AnyDesk"
          Custom: --update-auto --create-desktop-icon --create-shortcuts
        ProductCode: AnyDesk
        Installers:
        - Architecture: x86
          InstallerUrl: https://download.anydesk.com/AnyDesk.exe
          InstallerSha256: {{A}}
        """;

    private const string WinRar = $$"""
        InstallerType: exe
        InstallerSwitches:
          Silent: -s1
        FileExtensions:
        - "001"
        Installers:
        - InstallerLocale: az-Latn
          Architecture: x64
          InstallerUrl: https://www.rarlab.com/rar/winrar-x64-730az.exe
          InstallerSha256: {{A}}
        - InstallerLocale: en
          Architecture: x64
          InstallerUrl: https://www.rarlab.com/rar/winrar-x64-730.exe
          InstallerSha256: {{A}}
        - InstallerLocale: pt-BR
          Architecture: x64
          InstallerUrl: https://www.rarlab.com/rar/winrar-x64-730br.exe
          InstallerSha256: {{B}}
        """;

    [Fact]
    public void Msi_uses_the_64_bit_installer_without_window()
    {
        var chrome = OfficialInstaller.Read(Chrome)!;
        Assert.Equal("https://dl.google.com/dl/chrome/install/googlechromestandaloneenterprise64.msi", chrome.Url);
        Assert.Equal((B, true, ""), (chrome.Sha256, chrome.IsMsi, chrome.Arguments));
    }

    [Fact]
    public void Exe_uses_the_silent_switches_of_the_maker_and_32_bit_when_there_is_no_other()
    {
        var anyDesk = OfficialInstaller.Read(AnyDesk)!;
        Assert.False(anyDesk.IsMsi);
        Assert.Equal("""--install "C:\Program Files (x86)\AnyDesk" --silent --update-auto --create-desktop-icon --create-shortcuts""", anyDesk.Arguments);
    }

    [Fact]
    public void Prefers_portuguese_then_english()
    {
        Assert.EndsWith("730br.exe", OfficialInstaller.Read(WinRar)!.Url);
        Assert.EndsWith("730.exe", OfficialInstaller.Read(WinRar.Replace("pt-BR", "hu"))!.Url);
    }

    [Fact]
    public void Switches_of_the_installer_itself_win_and_quotes_are_removed()
    {
        var text = AnyDesk + "\n  InstallerSwitches:\n    Silent: '/x ''a'''\n    Custom: \"/y\"\n  InstallerType: 'nullsoft'";
        Assert.Equal("/x 'a' /y", OfficialInstaller.Read(text)!.Arguments);
    }

    [Fact]
    public void Windows_line_breaks_are_fine() => Assert.Equal(B, OfficialInstaller.Read(Chrome.ReplaceLineEndings("\r\n"))!.Sha256);

    [Theory]
    [InlineData("https://", "http://")]
    [InlineData(A, "123")]
    [InlineData("Architecture: x86", "Architecture: arm64")]
    [InlineData("InstallerType: exe", "InstallerType: zip")]
    [InlineData("InstallerType: exe", "InstallerType: msix")]
    [InlineData("  Silent: --install", "  Outro: --install")]   // abriria uma janela escondida e ficaria esperando
    public void Incomplete_or_unsafe_entry_is_refused(string from, string to) => Assert.Null(OfficialInstaller.Read(AnyDesk.Replace(from, to)));

    [Fact]
    public void Newest_version_is_by_number_and_ignores_beta_and_files()
    {
        const string list = """
            [{"name":"7.9.0","type":"dir"},{"name":"7.30.0","type":"dir"},{"name":"7.13.0","type":"dir"},
             {"name":"Beta","type":"dir"},{"name":"99.0.0","type":"file"}]
            """;
        Assert.Equal("7.30.0", OfficialInstaller.NewestVersion(list));
        Assert.Equal("26.003.22210", OfficialInstaller.NewestVersion("""[{"name":"26.002.22031","type":"dir"},{"name":"26.003.22210","type":"dir"}]"""));
        Assert.Null(OfficialInstaller.NewestVersion("[]"));
    }

    [Fact]
    public void Address_in_the_catalog_follows_the_program_id()
    {
        Assert.Equal("manifests/a/Adobe/Acrobat/Reader/64-bit", OfficialInstaller.FolderOf("Adobe.Acrobat.Reader.64-bit"));
        Assert.Equal("https://raw.githubusercontent.com/microsoft/winget-pkgs/master/manifests/r/RARLab/WinRAR/7.30.0/RARLab.WinRAR.installer.yaml",
            OfficialInstaller.ManifestUrl("RARLab.WinRAR", "7.30.0"));
    }

    // ---- Site oficial primeiro, winget de reserva ----

    [Fact]
    public async Task Winget_is_not_needed_when_the_official_site_works() =>
        Assert.Null(await WindowsProgramInstaller.FirstThatWorksAsync(
            () => Task.FromResult<string?>(null), () => throw new InvalidOperationException("não devia chamar"), CancellationToken.None));

    [Fact]
    public async Task Winget_is_the_reserve() =>
        Assert.Equal("Reinicie", await WindowsProgramInstaller.FirstThatWorksAsync(
            () => throw new HttpRequestException("site fora"), () => Task.FromResult<string?>("Reinicie"), CancellationToken.None));

    [Fact]
    public async Task When_both_fail_the_two_reasons_are_shown()
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => WindowsProgramInstaller.FirstThatWorksAsync(
            () => throw new HttpRequestException("site fora"), () => throw new InvalidOperationException("sem winget"), CancellationToken.None));
        Assert.Contains("site fora", error.Message);
        Assert.Contains("sem winget", error.Message);
    }

    [Fact]
    public async Task Cancelling_does_not_start_the_reserve()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => WindowsProgramInstaller.FirstThatWorksAsync(
            () => throw new OperationCanceledException(stop.Token), () => throw new InvalidOperationException("não devia chamar"), stop.Token));
    }

    // ---- Instalação de verdade ----

    /// <summary>Só roda no GitHub, no Windows descartável do workflow "Testar instaladores".</summary>
    [Theory]
    [InlineData("AnyDesk.AnyDesk")]
    [InlineData("Google.Chrome")]
    [InlineData("Adobe.Acrobat.Reader.64-bit")]
    [InlineData("RARLab.WinRAR")]
    [InlineData("Flameshot.Flameshot")]
    public async Task Really_installs_from_the_official_site(string id)
    {
        if (Environment.GetEnvironmentVariable("WPST_INSTALAR_DE_VERDADE") != "sim")
            return;
        var program = SetupCatalog.Programs.Single(p => p.Id == id);
        var installer = new WindowsProgramInstaller(null);
        await installer.InstallFromOfficialSiteAsync(program, CancellationToken.None);
        Assert.NotNull(SetupCatalog.InstalledNameOf(program, await installer.InstalledNamesAsync(CancellationToken.None)));
    }

    /// <summary>Convert Touch e Office: cada um num Windows só para ele (WPST_INSTALAR_SO = o código do programa).</summary>
    [Fact]
    public async Task Really_installs_the_ones_with_their_own_installer()
    {
        if (SetupCatalog.Programs.SingleOrDefault(p => p.Id == Environment.GetEnvironmentVariable("WPST_INSTALAR_SO")) is not { } program)
            return;
        var installer = new WindowsProgramInstaller(null);
        Assert.Null(SetupCatalog.InstalledNameOf(program, await installer.InstalledNamesAsync(CancellationToken.None)));
        await installer.InstallAsync(program, CancellationToken.None);
        Assert.NotNull(SetupCatalog.InstalledNameOf(program, await installer.InstalledNamesAsync(CancellationToken.None)));
    }
}
