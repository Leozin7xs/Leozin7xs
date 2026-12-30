using WPSupportTools.Core.Modules;

namespace WPSupportTools.Core.Tests;

/// <summary>Os códigos e as identificações de janela são os que o Chrome e o Edge deram num Windows de verdade.</summary>
public sealed class WhatsAppPlacesTests : IDisposable
{
    private const string Common = "hnpfjngllnobngcgfapefoaidbinmjnm";
    private const string Other = "ajggkonkdajcllkddocegbklkhbboofi";
    private static readonly DateTime Today = new(2026, 12, 30, 9, 0, 0, DateTimeKind.Utc);
    private readonly string _root = Directory.CreateTempSubdirectory("wpst-whats").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Write(DateTime when, params string[] path)
    {
        var file = Path.Combine([_root, .. path]);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "");
        File.SetLastWriteTimeUtc(file, when);
    }

    private void Used(string browser, string profile, DateTime when) =>
        Write(when, [.. browser.Split('/'), "User Data", profile, "IndexedDB", "https_web.whatsapp.com_0.indexeddb.leveldb", "000003.log"]);

    private void Installed(string browser, string profile, string id, string icon = "WhatsApp Web.ico") =>
        Write(Today, [.. browser.Split('/'), "User Data", profile, "Web Applications", "_crx_" + id, icon]);

    [Fact]
    public void The_one_used_last_comes_first()
    {
        Used("Google/Chrome", "Default", Today.AddDays(-40));
        Used("Google/Chrome", "Profile 1", Today);
        Installed("Google/Chrome", "Profile 1", Other, "WhatsApp.ico");
        Installed("Google/Chrome", "Profile 1", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "Agenda.ico");
        Used("Microsoft/Edge", "Default", Today.AddDays(-1));
        Write(Today, "Google", "Chrome", "User Data", "Profile 2", "Preferences");   // perfil sem WhatsApp

        Assert.Equal([
            new("chrome.exe", "Profile 1", Other, Today),
            new("msedge.exe", "Default", null, Today.AddDays(-1)),
            new("chrome.exe", "Default", null, Today.AddDays(-40)),
        ], WhatsAppPlaces.InBrowsers(_root));
    }

    [Fact]
    public void Nothing_installed_is_nothing()
    {
        Assert.Empty(WhatsAppPlaces.InBrowsers(_root));
        Assert.Null(WhatsAppPlaces.StoreLastUse(_root));
        Assert.Null(WhatsAppPlaces.FirefoxLastUse(_root));
    }

    [Fact]
    public void Store_program_and_firefox()
    {
        Write(Today, "Packages", "5319275A.WhatsAppDesktop_cv1g1gvanyjgm", "LocalState", "a", "b", "x.db");
        Write(Today.AddDays(-2), "Mozilla", "Firefox", "Profiles", "abc.default", "storage", "default", "https+++web.whatsapp.com", "idb", "x.sqlite");
        Assert.Equal(Today, WhatsAppPlaces.StoreLastUse(_root));
        Assert.Equal(Today.AddDays(-2), WhatsAppPlaces.FirefoxLastUse(_root));
    }

    [Theory]
    [InlineData("chrome.exe", "Chrome._crx_hnpfjngllnfapefoaidbinmjnm", "Default", Common)]
    [InlineData("chrome.exe", "Chrome._crx_hnpfjaidbinmjnm.UserData.Profile1", "Profile 1", Common)]
    [InlineData("chrome.exe", "Chrome._crx_ajggkkhbboofi.UserData.Profile1", "Profile 1", Other)]
    [InlineData("CHROME.EXE", "Chrome._crx_" + Common, "Default", Common)]
    [InlineData("msedge.exe", "web.whatsapp.com-4DFCD4DE_910631y4v73xw!App", "Default", Common)]
    public void Finds_the_installation_of_a_window(string browser, string window, string profile, string id)
    {
        WhatsAppPlace[] places =
        [
            new("chrome.exe", "Profile 2", null, Today), new("chrome.exe", "Profile 2", Common, Today), new("chrome.exe", "Profile 1", Other, Today),
            new("chrome.exe", "Profile 1", Common, Today), new("chrome.exe", "Default", Other, Today), new("chrome.exe", "Default", Common, null),
            new("msedge.exe", "Default", Common, Today),
        ];
        var found = WhatsAppPlaces.OfWindow(places, browser, window);
        Assert.Equal((profile, id), (found!.Profile, found.InstalledId));
    }

    [Fact]
    public void A_window_of_a_browser_without_installations_has_no_answer() =>
        Assert.Null(WhatsAppPlaces.OfWindow([new("chrome.exe", "Default", null, Today)], "chrome.exe", "Chrome._crx_" + Common));
}
