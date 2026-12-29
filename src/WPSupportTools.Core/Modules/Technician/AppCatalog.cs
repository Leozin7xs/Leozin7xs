using System.Text.RegularExpressions;

namespace WPSupportTools.Core.Modules.Technician;

/// <summary>
/// Separa o que está instalado em lixo conhecido (já marcado), o resto (o técnico decide) e o que nunca pode sair:
/// sistema, drivers, impressão, UniLab, leitor biométrico e os programas que a WP instala nas unidades.
/// Na dúvida, um programa fica em "o técnico decide", nunca em lixo.
/// </summary>
public static class AppCatalog
{
    // ---- Apps da Store ----

    /// <summary>Lixo conhecido da Store: nome do pacote e o nome que o técnico reconhece.</summary>
    private static readonly Dictionary<string, string> StoreJunk = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft.549981C3F5F10"] = "Cortana",
        ["Microsoft.BingSearch"] = "Pesquisa do Bing",
        ["Microsoft.BingWeather"] = "Clima (MSN)",
        ["Microsoft.BingNews"] = "Notícias (MSN)",
        ["Microsoft.BingFinance"] = "Dinheiro (MSN)",
        ["Microsoft.BingSports"] = "Esportes (MSN)",
        ["Microsoft.GamingApp"] = "Xbox",
        ["Microsoft.XboxApp"] = "Xbox Console Companion",
        ["Microsoft.Xbox.TCUI"] = "Xbox (componente)",
        ["Microsoft.XboxGameOverlay"] = "Barra de Jogo Xbox (antiga)",
        ["Microsoft.XboxGamingOverlay"] = "Barra de Jogo Xbox",
        ["Microsoft.XboxSpeechToTextOverlay"] = "Xbox (legenda de voz)",
        ["Microsoft.MicrosoftSolitaireCollection"] = "Microsoft Solitaire Collection",
        ["Microsoft.GetHelp"] = "Obter Ajuda",
        ["Microsoft.Getstarted"] = "Dicas",
        ["Microsoft.Messaging"] = "Mensagens",
        ["Microsoft.Microsoft3DViewer"] = "Visualizador 3D",
        ["Microsoft.3DBuilder"] = "3D Builder",
        ["Microsoft.Print3D"] = "Print 3D",
        ["Microsoft.MixedReality.Portal"] = "Portal de Realidade Misturada",
        ["Microsoft.MicrosoftOfficeHub"] = "Office (propaganda do Microsoft 365)",
        ["Microsoft.OneConnect"] = "Planos Móveis",
        ["Microsoft.People"] = "Pessoas",
        ["Microsoft.SkypeApp"] = "Skype",
        ["Microsoft.Wallet"] = "Carteira",
        ["Microsoft.Windows.DevHome"] = "Dev Home",
        ["microsoft.windowscommunicationsapps"] = "Email e Calendário",
        ["Microsoft.WindowsFeedbackHub"] = "Hub de Comentários",
        ["Microsoft.WindowsMaps"] = "Mapas",
        ["Microsoft.YourPhone"] = "Vincular ao Celular",
        ["Microsoft.ZuneMusic"] = "Groove Música / Media Player",
        ["Microsoft.ZuneVideo"] = "Filmes e TV",
        ["Microsoft.Todos"] = "Microsoft To Do",
        ["Microsoft.PowerAutomateDesktop"] = "Power Automate",
        ["Microsoft.Copilot"] = "Copilot",
        ["Microsoft.MicrosoftJournal"] = "Journal",
        ["MicrosoftTeams"] = "Teams (pessoal)",
        ["MicrosoftCorporationII.MicrosoftFamily"] = "Microsoft Family",
        ["Clipchamp.Clipchamp"] = "Clipchamp",
        ["SpotifyAB.SpotifyMusic"] = "Spotify",
        ["5A894077.McAfeeSecurity"] = "McAfee",
        ["7EE7776C.LinkedInforWindows"] = "LinkedIn",
        ["AdobeSystemsIncorporated.AdobePhotoshopExpress"] = "Photoshop Express",
        ["4DF9E0F8.Netflix"] = "Netflix",
        ["AmazonVideo.PrimeVideo"] = "Prime Video",
        ["BytedancePte.Ltd.TikTok"] = "TikTok",
        ["Facebook.Facebook"] = "Facebook",
        ["Facebook.Instagram"] = "Instagram",
        ["Facebook.InstagramBeta"] = "Instagram",
        ["9E2F88E3.Twitter"] = "Twitter",
        ["Flipboard.Flipboard"] = "Flipboard",
        ["PandoraMediaInc.29680B314EFC2"] = "Pandora",
        ["ShazamEntertainmentLtd.Shazam"] = "Shazam",
    };

    /// <summary>Nomes reconhecíveis de apps da Store que não são lixo (vão para "o técnico decide").</summary>
    private static readonly Dictionary<string, string> StoreNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft.OutlookForWindows"] = "Outlook (novo)",
        ["MicrosoftCorporationII.WindowsSubsystemForLinux"] = "Subsistema do Windows para Linux",
        ["Microsoft.MicrosoftPowerBIDesktop"] = "Power BI Desktop",
        ["Microsoft.GamingServices"] = "Serviços de Jogos (Xbox)",
        ["Microsoft.XboxIdentityProvider"] = "Login do Xbox",
        ["5319275A.WhatsAppDesktop"] = "WhatsApp",
        ["MSTeams"] = "Microsoft Teams",
        ["MicrosoftCorporationII.QuickAssist"] = "Assistência Rápida",
    };

    /// <summary>Lixo da Store por pedaço do nome (jogos e propaganda que mudam de nome a cada versão).</summary>
    private static readonly string[] StoreJunkParts =
        ["king.com.", "CandyCrush", "BubbleWitch", "FarmVille", "MarchofEmpires", "Asphalt", "Disney.", "GAMELOFTSA.",
         "HiddenCity", "CookingFever", "CaesarsSlots", "Playtika.", "Roblox"];

    /// <summary>Nunca sai: base do Windows, ferramentas do dia a dia, extensões de mídia e apps de driver/impressora.</summary>
    private static readonly string[] StoreProtectedParts =
        ["Microsoft.WindowsStore", "Microsoft.StorePurchaseApp", "Microsoft.DesktopAppInstaller", "Microsoft.Winget.",
         "Microsoft.Windows.Photos", "Microsoft.WindowsCalculator", "Microsoft.MSPaint", "Microsoft.Paint", "Microsoft.ScreenSketch",
         "Microsoft.WindowsNotepad", "Microsoft.WindowsTerminal", "Microsoft.WindowsCamera", "Microsoft.WindowsSoundRecorder",
         "Microsoft.WindowsAlarms", "Microsoft.MicrosoftStickyNotes", "Microsoft.SecHealthUI", "Microsoft.MicrosoftEdge",
         "Microsoft.LanguageExperiencePack", "ImageExtension", "VideoExtension", "Microsoft.WebMediaExtensions",
         "Microsoft.HEVC", "Microsoft.AV1", "Microsoft.MPEG2", "WinAppRuntime", "WindowsAppRuntime", "Microsoft.UI.Xaml",
         "Microsoft.VCLibs", "Microsoft.NET.", "Microsoft.Services.Store", "Microsoft.Office.", "Microsoft.OfficePushNotification",
         "Microsoft.Windows.", "Microsoft.Wlan", "Microsoft.Ink.", "Microsoft.AAD.", "Microsoft.AccountsControl",
         // drivers, painéis de áudio/vídeo/touchpad e apps de fabricante (HP, Dell, Lenovo...)
         "Realtek", "Intel", "NVIDIA", "AMDRadeon", "AdvancedMicroDevices", "Dolby", "DTSInc.", "Synaptics", "ELANMicro",
         "WavesAudio", "Thunderbolt", "AD2F1837.", "DellInc.", "E046963F.", "AcerIncorporated.", "ASUSTeK", "Positivo",
         // impressoras e leitores
         "PrinterControl", "HPSmart", "Epson", "Brother", "Canon", "Zebra"];

    // ---- Programas ----

    /// <summary>Lixo conhecido entre os programas: antivírus de brinde, jogos e propaganda.</summary>
    private static readonly Regex ProgramJunk = new(
        @"^(McAfee|Norton|Avast|AVG |Avira|WildTangent|ExpressVPN|Booking\.com|Candy Crush|Spotify|Dropbox Promotion|Copilot$|Xbox)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Nunca sai: pedaços do nome.</summary>
    private static readonly string[] ProgramProtectedNames =
        [// base do Windows
         "Visual C++", "Redistributable", ".NET", "Microsoft Edge", "WebView2", "Update Health", "Windows Software Development",
         "MSXML", "Microsoft Update",
         // drivers e utilitários do fabricante
         "Driver", "Chipset", "Firmware", "BIOS", "Bluetooth", "Wireless", "Wi-Fi", "WiFi", "Ethernet", "Audio", "Áudio",
         "Touchpad", "Controller", "Management Engine", "Rapid Storage", "Serial IO", "Thunderbolt", "SupportAssist",
         "Support Assistant", "Vantage", "Command Update",
         // impressão, UniLab e leitor biométrico
         "Unilab", "TSPrint", "ZDesigner", "Zebra", "Seagull", "Printer", "Impressora", "Scanner", "Biometr", "Fingerprint",
         "Nitgen", "Futronic", "DigitalPersona", "Griaule",
         // o que a WP instala nas unidades
         "WP Support Tools", "AnyDesk", "RustDesk", "Google Chrome", "Adobe Acrobat", "Acrobat Reader", "WinRAR", "Flameshot", "Convert Touch",
         "Microsoft Office", "Microsoft 365", "Office 16"];

    /// <summary>Nunca sai: fabricantes de drivers, impressoras e o UniLab.</summary>
    private static readonly string[] ProgramProtectedPublishers =
        ["Intel", "Realtek", "NVIDIA", "Advanced Micro Devices", "AMD", "Synaptics", "ELAN", "Conexant", "IDT", "Qualcomm",
         "MediaTek", "Broadcom", "Dolby", "Waves", "Alps", "Cirrus", "Validity", "Goodix", "Zebra", "Seagull", "UNIWARE",
         "Brother", "Epson", "Canon", "Lexmark", "Kyocera", "Ricoh", "Xerox", "HP Inc", "Hewlett", "Dell", "Lenovo", "Acer",
         "ASUS", "Positivo"];

    private static readonly Regex WindowsUpdate = new(@"^(Update for|Security Update|Hotfix)|\bKB\d{6,}\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static AppGroup Classify(InstalledApp app) => app.Kind == AppKind.Store ? ClassifyStore(app.Id) : ClassifyProgram(app);

    private static AppGroup ClassifyStore(string id)
    {
        // A lista exata vem antes: "Microsoft.Windows.DevHome" é lixo, o resto de "Microsoft.Windows." não.
        if (StoreJunk.ContainsKey(id))
            return AppGroup.Junk;
        if (Contains(id, StoreProtectedParts))
            return AppGroup.Protected;
        if (Contains(id, StoreJunkParts))
            return AppGroup.Junk;
        return AppGroup.Other;
    }

    private static AppGroup ClassifyProgram(InstalledApp app)
    {
        if (WindowsUpdate.IsMatch(app.Name) || Contains(app.Name, ProgramProtectedNames) ||
            app.Publisher is { } publisher && ProgramProtectedPublishers.Any(p => StartsWithWord(publisher, p)))
            return AppGroup.Protected;
        return ProgramJunk.IsMatch(app.Name) ? AppGroup.Junk : AppGroup.Other;
    }

    /// <summary>Nome que o técnico reconhece para um app da Store ("Microsoft.BingWeather" vira "Clima (MSN)").</summary>
    public static string StoreName(string id)
    {
        if (StoreJunk.TryGetValue(id, out var known) || StoreNames.TryGetValue(id, out known))
            return known;

        // "AdobeSystemsIncorporated.AdobeLightroom" -> "Adobe Lightroom"; "5319275A.WhatsAppDesktop" -> "WhatsApp Desktop"
        // (só separa antes de palavra com 4 letras ou mais, para "WhatsApp" não virar "Whats App")
        var name = id[(id.LastIndexOf('.') + 1)..];
        return name.Length == 0 ? id : Regex.Replace(name, @"(?<=[a-z])(?=[A-Z][a-z]{3,})", " ");
    }

    private static bool Contains(string text, IEnumerable<string> parts) =>
        parts.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>"AMD" vale para "AMD Inc." e "Advanced Micro Devices", mas não para "Samdisk".</summary>
    private static bool StartsWithWord(string publisher, string word) =>
        publisher.StartsWith(word, StringComparison.OrdinalIgnoreCase) &&
        (publisher.Length == word.Length || !char.IsLetterOrDigit(publisher[word.Length]));
}
