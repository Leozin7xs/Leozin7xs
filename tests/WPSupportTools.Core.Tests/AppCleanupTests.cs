using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Modules.Technician;
using WPSupportTools.Core.Platform;

namespace WPSupportTools.Core.Tests;

/// <summary>Remover apps (Área do técnico). Nomes reais lidos de PCs com Windows 10.</summary>
public sealed class AppCleanupTests
{
    private static InstalledApp Store(string id) => new(AppKind.Store, id, AppCatalog.StoreName(id), null);

    private static InstalledApp Program(string name, string? publisher = null, bool silent = true) =>
        new(AppKind.Program, name, name, publisher)
        {
            Uninstallers = [new Uninstaller($@"Registry64\SOFTWARE\x\{name}", silent ? "{00000000-0000-0000-0000-000000000000}" : null,
                null, silent ? null : @"""C:\Program Files\X\uninstall.exe""")],
        };

    [Theory]
    [InlineData("Microsoft.XboxApp")]
    [InlineData("Microsoft.GamingApp")]
    [InlineData("Microsoft.BingWeather")]
    [InlineData("Microsoft.MicrosoftSolitaireCollection")]
    [InlineData("Microsoft.Windows.DevHome")]
    [InlineData("SpotifyAB.SpotifyMusic")]
    [InlineData("king.com.CandyCrushSaga")]
    [InlineData("5A894077.McAfeeSecurity")]
    [InlineData("Clipchamp.Clipchamp")]
    public void Known_store_junk_comes_checked(string id) => Assert.Equal(AppGroup.Junk, AppCatalog.Classify(Store(id)));

    [Theory]
    [InlineData("Microsoft.WindowsStore")]
    [InlineData("Microsoft.DesktopAppInstaller")]   // winget: a instalação de programas precisa dele
    [InlineData("Microsoft.Windows.Photos")]
    [InlineData("Microsoft.WindowsCalculator")]
    [InlineData("Microsoft.ScreenSketch")]
    [InlineData("Microsoft.HEIFImageExtension")]
    [InlineData("Microsoft.Office.OneNote")]
    [InlineData("AD2F1837.HPPrinterControl")]
    [InlineData("RealtekSemiconductorCorp.RealtekAudioControl")]
    [InlineData("AppUp.IntelGraphicsExperience")]
    public void System_driver_and_printer_store_apps_never_show(string id) =>
        Assert.Equal(AppGroup.Protected, AppCatalog.Classify(Store(id)));

    [Theory]
    [InlineData("5319275A.WhatsAppDesktop")]
    [InlineData("Microsoft.OutlookForWindows")]
    [InlineData("Microsoft.XboxIdentityProvider")]
    public void Unknown_store_apps_are_for_the_technician(string id) => Assert.Equal(AppGroup.Other, AppCatalog.Classify(Store(id)));

    [Theory]
    [InlineData("McAfee LiveSafe", "McAfee, LLC")]
    [InlineData("Norton Security", "NortonLifeLock Inc")]
    [InlineData("Avast Free Antivirus", "Avast Software")]
    [InlineData("WildTangent Games", "WildTangent")]
    [InlineData("Copilot", "Microsoft Corporation")]
    [InlineData("ExpressVPN", "ExpressVPN")]
    public void Bundled_antivirus_and_junk_programs_come_checked(string name, string publisher) =>
        Assert.Equal(AppGroup.Junk, AppCatalog.Classify(Program(name, publisher)));

    [Theory]
    [InlineData("Unilab 0.1.59", "UNIWARE")]
    [InlineData("Rustdesk Custom", null)]
    [InlineData("RustDesk", "Purslane Tech Pte. Ltd.")]
    [InlineData("AnyDesk", "AnyDesk Software GmbH")]
    [InlineData("Google Chrome", "Google LLC")]
    [InlineData("Adobe Acrobat (64-bit)", "Adobe")]
    [InlineData("WinRAR 7.01 (64-bit)", "win.rar GmbH")]
    [InlineData("Flameshot", "flameshot-org")]
    [InlineData("Microsoft Office Professional Plus 2016 - pt-br", "Microsoft Corporation")]
    [InlineData("WP Support Tools", "Grupo WP")]
    [InlineData("Realtek USB Ethernet Controller All-In-One Windows Driver", "Realtek")]
    [InlineData("Microsoft Visual C++ 2013 Redistributable (x86) - 12.0.40664", "Microsoft Corporation")]
    [InlineData("Update for x64-based Windows Systems (KB5001716)", "Microsoft Corporation")]
    [InlineData("Windows Driver Package - Zebra Technologies (ZDesigner) Printer", "Zebra Technologies")]
    [InlineData("Intel(R) Graphics Command Center", "Intel Corporation")]
    [InlineData("MFL-Pro Suite", "Brother Industries, Ltd.")]
    [InlineData("Dell SupportAssist", "Dell Inc.")]
    [InlineData("Leitor Nitgen Hamster", "NITGEN")]
    public void Wp_programs_drivers_and_printing_never_show(string name, string? publisher) =>
        Assert.Equal(AppGroup.Protected, AppCatalog.Classify(Program(name, publisher)));

    [Theory]
    [InlineData("TeamViewer", "TeamViewer")]
    [InlineData("Microsoft OneDrive", "Microsoft Corporation")]
    [InlineData("Questor_Quick_Support", "Questor Sistemas SA")]
    [InlineData("Kaspersky Endpoint Security", "AO Kaspersky Lab")]   // pode ser o antivírus pago da empresa
    [InlineData("Samdisk", "Samdisk Ltd")]                                // "AMD" só vale como palavra inteira
    public void Unknown_programs_are_for_the_technician(string name, string publisher) =>
        Assert.Equal(AppGroup.Other, AppCatalog.Classify(Program(name, publisher)));

    [Theory]
    [InlineData("Microsoft.BingWeather", "Clima (MSN)")]
    [InlineData("5319275A.WhatsAppDesktop", "WhatsApp")]
    [InlineData("Microsoft.OutlookForWindows", "Outlook (novo)")]
    [InlineData("Microsoft.ZoomCompanion", "Zoom Companion")]
    [InlineData("AdobeSystemsIncorporated.AdobeLightroom", "Adobe Lightroom")]
    public void Store_apps_get_a_name_the_technician_recognizes(string id, string name) =>
        Assert.Equal(name, AppCatalog.StoreName(id));

    [Theory]
    [InlineData(@"""C:\Program Files\McAfee\MSC\mcuihost.exe"" /body:misp /id:uninstall", @"C:\Program Files\McAfee\MSC\mcuihost.exe", "/body:misp /id:uninstall")]
    [InlineData(@"C:\Program Files\WinRAR\uninstall.exe", @"C:\Program Files\WinRAR\uninstall.exe", "")]
    [InlineData(@"C:\Program Files (x86)\Norton\Setup.exe /X /ARP", @"C:\Program Files (x86)\Norton\Setup.exe", "/X /ARP")]
    [InlineData(@"rundll32.exe dfshim.dll,ShArpMaintain app", "rundll32.exe", "dfshim.dll,ShArpMaintain app")]
    public void Uninstall_command_is_split_even_without_quotes(string command, string file, string arguments) =>
        Assert.Equal((file, arguments), UninstallCommand.Split(command));

    [Fact]
    public void Msi_programs_are_removed_without_a_window()
    {
        const string code = "{23170F69-40C1-2702-2301-000001000000}";
        var byKey = UninstallCommand.From("k", code, windowsInstaller: true, null, $"MsiExec.exe /I{code}");
        var byCommand = UninstallCommand.From("k", "Programa", windowsInstaller: false, null, $"MsiExec.exe /X{code}");
        var window = UninstallCommand.From("k", "Programa", windowsInstaller: false, null, @"""C:\X\unins000.exe""");
        var quiet = UninstallCommand.From("k", "Programa", windowsInstaller: false, @"""C:\X\unins000.exe"" /SILENT", @"""C:\X\unins000.exe""");

        Assert.Equal(code, byKey.MsiCode);
        Assert.Equal(code, byCommand.MsiCode);
        Assert.False(window.IsSilent);
        Assert.True(quiet.IsSilent);
    }

    [Fact]
    public async Task List_comes_in_groups_and_protected_ones_are_only_counted()
    {
        var inventory = new FakeInventory(Store("Microsoft.XboxApp"), Store("Microsoft.WindowsStore"), Program("Unilab 0.1.59", "UNIWARE"),
            Program("TeamViewer"), Program("McAfee LiveSafe"), Program("AnyDesk"));

        var list = await new AppCleanup(inventory, new NullLog()).ReadAsync(default);

        Assert.Equal(["McAfee LiveSafe", "Xbox Console Companion"], list.Junk.Select(a => a.Name));
        Assert.All(list.Junk, a => Assert.NotEqual(AppGroup.Protected, AppCatalog.Classify(a)));
        Assert.Equal(["TeamViewer"], list.Other.Select(a => a.Name));
        Assert.Equal(3, list.ProtectedCount);
    }

    [Fact]
    public async Task Removed_app_is_checked_again_afterwards()
    {
        var xbox = Store("Microsoft.XboxApp");
        var inventory = new FakeInventory(xbox);

        var result = await new AppCleanup(inventory, new NullLog()).RemoveAsync(xbox, default);

        Assert.Equal(RemovalOutcome.Removed, result.Outcome);
        Assert.Equal([xbox], inventory.Removed);
    }

    [Fact]
    public async Task Uninstaller_window_left_open_says_to_finish_it()
    {
        var mcafee = Program("McAfee LiveSafe", silent: false);
        var inventory = new FakeInventory(mcafee) { KeepInstalled = true };

        var result = await new AppCleanup(inventory, new NullLog()).RemoveAsync(mcafee, default);

        Assert.Equal(RemovalOutcome.StillInstalled, result.Outcome);
        Assert.Contains("termine nela", result.Message);
    }

    [Fact]
    public async Task Failed_uninstaller_gives_the_reason()
    {
        var norton = Program("Norton Security");
        var inventory = new FakeInventory(norton) { Error = "o desinstalador terminou com o código 1603" };

        var result = await new AppCleanup(inventory, new NullLog()).RemoveAsync(norton, default);

        Assert.Equal(RemovalOutcome.Failed, result.Outcome);
        Assert.Contains("1603", result.Message);
    }

    [Fact]
    public async Task Protected_program_is_never_removed_even_if_asked()
    {
        var unilab = Program("Unilab 0.1.59", "UNIWARE");
        var inventory = new FakeInventory(unilab);

        var result = await new AppCleanup(inventory, new NullLog()).RemoveAsync(unilab, default);

        Assert.Equal(RemovalOutcome.Failed, result.Outcome);
        Assert.Empty(inventory.Removed);
    }

    private sealed class FakeInventory(params InstalledApp[] apps) : IAppInventory
    {
        public List<InstalledApp> Removed { get; } = [];
        public bool KeepInstalled { get; init; }
        public string? Error { get; init; }

        public Task<IReadOnlyList<InstalledApp>> ReadAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<InstalledApp>>(apps.Except(Removed).ToList());

        public Task RemoveAsync(InstalledApp app, CancellationToken cancellationToken)
        {
            if (Error is not null)
                throw new InvalidOperationException(Error);
            if (!KeepInstalled)
                Removed.Add(app);
            return Task.CompletedTask;
        }

        public Task<bool> IsInstalledAsync(InstalledApp app, CancellationToken cancellationToken) =>
            Task.FromResult(!Removed.Contains(app));
    }

    private sealed class NullLog : IAppLog
    {
        public string LogDirectory => "";

        public void Write(LogLevel level, string message)
        {
        }
    }
}
