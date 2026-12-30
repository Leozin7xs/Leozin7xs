using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using WPSupportTools.Core.Modules;

namespace WPSupportTools.App.Support;

/// <summary>
/// Leva a mensagem para o WhatsApp que a pessoa usa, em vez de abrir outro. Reconhece as três formas de usar: o programa da
/// Microsoft Store, o "instalado" pelo navegador e a aba do Chrome ou do Edge.
/// Só lê a barra do navegador (abas e endereço); nunca lê conversas nem envia nada.
/// </summary>
internal static partial class WhatsAppWindow
{
    private const string BrowserWindowClass = "Chrome_WidgetWin_1";   // Chrome, Edge e os outros feitos do Chromium
    private static readonly string[] StoreProcesses = ["WhatsApp", "WhatsApp.Root"];

    /// <summary>PC de unidade é lento, e um WhatsApp cheio de conversas demora: desistir cedo abriria um segundo.</summary>
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan OpenAgainWithin = TimeSpan.FromSeconds(30);

    /// <param name="webLink">https://web.whatsapp.com/send?...</param>
    /// <param name="appLink">whatsapp://send?... (o mesmo pedido, para o programa da Store)</param>
    /// <returns>Onde a mensagem foi parar, para o log; null = não dá para saber onde a pessoa usa: abre no navegador padrão.</returns>
    public static string? TryOpen(string webLink, string appLink)
    {
        var windows = OpenWindows();
        var store = StoreProcesses.SelectMany(Process.GetProcessesByName).Select(p => (uint)p.Id).ToHashSet();
        bool IsStore(Window w) => store.Contains(w.ProcessId) || (store.Count > 0 && w is { Class: "ApplicationFrameWindow", Title: "WhatsApp" });
        bool IsBrowser(Window w) => w.Class == BrowserWindowClass && !IsInstalledSite(w) && !IsStore(w);

        // Com mais de um aberto, vale o que está na frente dos outros: é o que a pessoa está usando.
        foreach (var window in windows)
        {
            if (IsStore(window))
                return OpenInStoreApp(appLink);
            if (IsInstalledFromBrowser(window))
                return OpenInInstalledApp(window, webLink);
            if (IsBrowser(window) && IsWhatsAppTitle(window.Title) && OpenInTab(window, webLink) is { } used)   // o título é o da aba da frente
                return used;
        }

        // Numa aba escondida atrás de outra.
        var clock = Stopwatch.StartNew();
        foreach (var window in windows.Where(w => IsBrowser(w) && !IsWhatsAppTitle(w.Title)).TakeWhile(_ => clock.Elapsed < GiveUpAfter))
        {
            if (OpenInTab(window, webLink) is { } used)
                return used;
        }

        return store.Count > 0 ? OpenInStoreApp(appLink) : OpenWhereItWasUsed(webLink, appLink);   // aberto só perto do relógio, ou fechado
    }

    private static bool IsWhatsAppTitle(string title) => title.Contains("WhatsApp", StringComparison.OrdinalIgnoreCase);

    private static string OpenInStoreApp(string appLink)
    {
        Process.Start(new ProcessStartInfo(appLink) { UseShellExecute = true })?.Dispose();
        return "programa do WhatsApp";
    }

    /// <summary>
    /// Nenhum aberto: abre onde foi usado por último, que é onde está conectado. No navegador padrão poderia ser outro, e o
    /// WhatsApp pediria o código de novo.
    /// </summary>
    private static string? OpenWhereItWasUsed(string webLink, string appLink)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var place = WhatsAppPlaces.InBrowsers(local).FirstOrDefault(p => p.LastUse is not null);
        var store = WhatsAppPlaces.StoreLastUse(local);
        var firefox = WhatsAppPlaces.FirefoxLastUse(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));

        if (firefox is not null && !(place?.LastUse > firefox) && !(store > firefox))
            return null;
        if (store is not null && !(place?.LastUse > store))
            return OpenInStoreApp(appLink) + ", que estava fechado";
        if (place is null)
            return null;
        Start(place.Browser, place, webLink);
        return (place.InstalledId is null ? "navegador onde é usado" : "app do navegador") + ", que estava fechado";
    }

    // ---------------- Instalado pelo navegador ----------------

    /// <summary>Chrome: "Chrome._crx_..."; Edge: "web.whatsapp.com-4DFCD4DE_...!App".</summary>
    private static bool IsInstalledSite(Window w) =>
        w.AppId.Contains("_crx_", StringComparison.Ordinal) || w.AppId.EndsWith("!App", StringComparison.Ordinal);

    private static bool IsInstalledFromBrowser(Window w) =>
        w.Class == BrowserWindowClass && IsInstalledSite(w) &&
        (IsWhatsAppTitle(w.Title) || w.AppId.StartsWith("web.whatsapp.com-", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Fecha a janela dele e abre a mesma já na conversa: no fim, continua uma só, e conectada. Mandar o endereço com ela aberta
    /// não serve: o navegador entrega, mas o WhatsApp Web só aproveita links de chamada e ignora os de mensagem. A barra de
    /// endereço dessa janela não aceita texto, então também não dá para só recarregar a página.
    /// </summary>
    private static string? OpenInInstalledApp(Window window, string webLink)
    {
        var browser = ProgramOf(window);
        var places = WhatsAppPlaces.InBrowsers(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        if (WhatsAppPlaces.OfWindow(places, Path.GetFileName(browser), window.AppId) is not { } place)
            return OpenNewTab(browser, null, webLink, "não achei a instalação do app do navegador");

        var clock = Stopwatch.StartNew();
        PostMessage(window.Handle, 0x0010, 0, 0);   // WM_CLOSE
        var shown = false;
        while (IsWindow(window.Handle))
        {
            if (clock.Elapsed > GiveUpAfter)
                return OpenNewTab(browser, place, webLink, "o app do navegador não fechou");
            if (!shown && clock.Elapsed > TimeSpan.FromSeconds(3))
            {
                shown = true;
                SetForegroundWindow(window.Handle);   // pode estar perguntando se é para sair mesmo
            }
            Thread.Sleep(100);
        }
        var closed = clock.ElapsedMilliseconds;

        clock.Restart();
        Start(browser, place, webLink);
        while (!OpenWindows().Any(IsInstalledFromBrowser))
        {
            if (clock.Elapsed > OpenAgainWithin)
                return OpenNewTab(browser, place, webLink, "o app do navegador não abriu de novo");
            Thread.Sleep(250);
        }
        return $"app do navegador, {place.Profile}: fechou em {closed} ms e abriu em {clock.ElapsedMilliseconds} ms";
    }

    /// <summary>Último recurso com o WhatsApp aberto: uma aba no mesmo navegador e perfil, onde ele já está conectado.</summary>
    private static string OpenNewTab(string browser, WhatsAppPlace? place, string webLink, string reason)
    {
        Start(browser, place is null ? null : place with { InstalledId = null }, webLink);
        return $"nova aba no mesmo navegador: {reason}";
    }

    private static void Start(string browser, WhatsAppPlace? place, string webLink)
    {
        var start = new ProcessStartInfo(browser) { UseShellExecute = true };   // só com o nome, o Windows acha o navegador instalado
        if (place is not null)
            start.ArgumentList.Add($"--profile-directory={place.Profile}");
        if (place?.InstalledId is { } id)
        {
            start.ArgumentList.Add($"--app-id={id}");
            start.ArgumentList.Add($"--app-launch-url-for-shortcuts-menu-item={webLink}");
        }
        else
        {
            start.ArgumentList.Add(webLink);
        }
        Process.Start(start)?.Dispose();
    }

    private static string ProgramOf(Window window)
    {
        using var process = Process.GetProcessById((int)window.ProcessId);
        return process.MainModule!.FileName;
    }

    // ---------------- Aba do navegador ----------------

    /// <returns>Null se esta janela não tem o WhatsApp.</returns>
    private static string? OpenInTab(Window window, string webLink)
    {
        var clock = Stopwatch.StartNew();
        bool? used = null;
        for (var attempt = 0; attempt < 2 && used is not true; attempt++)
        {
            used = NavigateTab(window, webLink, clock) ?? used;
            if (used is null)
                return null;
        }
        return used is true ? "aba do navegador" : OpenNewTab(ProgramOf(window), null, webLink, "a aba não aceitou o endereço");
    }

    /// <returns>Null: não é o WhatsApp. False: é, mas não deu.</returns>
    private static bool? NavigateTab(Window window, string webLink, Stopwatch clock)
    {
        bool? found = null;
        try
        {
            var root = AutomationElement.FromHandle(window.Handle);
            var tab = Find(root, ControlType.TabItem).FirstOrDefault(t => IsWhatsAppTitle(t.Current.Name));
            if (tab is null)
                return null;

            BringToFront(window.Handle);
            ((SelectionItemPattern)tab.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            Thread.Sleep(300);

            // Confere pelo endereço: uma aba com "WhatsApp" só no título (uma busca, uma notícia) não serve.
            var address = Find(root, ControlType.Edit).FirstOrDefault(e => ReadAddress(e) is { } text && WhatsAppAddress().IsMatch(text));
            if (address is null)
                return null;

            found = false;
            address.SetFocus();
            ((ValuePattern)address.GetCurrentPattern(ValuePattern.Pattern)).SetValue(webLink);
            Thread.Sleep(200);

            // O Enter vai para onde estiver o foco: só aperta se for mesmo a barra desse navegador, com o endereço certo.
            if (clock.Elapsed > GiveUpAfter || GetForegroundWindow() != window.Handle || !address.Current.HasKeyboardFocus ||
                ReadAddress(address)?.Contains("/send?phone=", StringComparison.Ordinal) != true)
                return false;
            PressEnter();
            return true;
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or InvalidOperationException or COMException or TimeoutException)
        {
            return found;   // a aba fechou no meio, ou o navegador não deixou
        }
    }

    private static IEnumerable<AutomationElement> Find(AutomationElement root, ControlType type) =>
        root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, type)).Cast<AutomationElement>();

    private static string? ReadAddress(AutomationElement element) =>
        element.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern) && pattern is ValuePattern { Current.IsReadOnly: false } value
            ? value.Current.Value
            : null;

    [GeneratedRegex(@"^(https://)?web\.whatsapp\.com(/|$)", RegexOptions.IgnoreCase)]
    private static partial Regex WhatsAppAddress();

    // ---------------- Windows ----------------

    private sealed record Window(nint Handle, uint ProcessId, string Title, string Class, string AppId);

    /// <summary>Janelas visíveis, da frente para trás.</summary>
    private static List<Window> OpenWindows()
    {
        var found = new List<Window>();
        EnumWindows((handle, parameter) =>
        {
            if (!IsWindowVisible(handle))
                return true;
            var title = new StringBuilder(512);
            var name = new StringBuilder(128);
            if (GetWindowText(handle, title, title.Capacity) == 0 || GetClassName(handle, name, name.Capacity) == 0)
                return true;
            _ = GetWindowThreadProcessId(handle, out var processId);
            var windowClass = name.ToString();
            found.Add(new Window(handle, processId, title.ToString(), windowClass, windowClass == BrowserWindowClass ? AppIdOf(handle) : ""));
            return true;
        }, 0);
        return found;
    }

    /// <summary>Identificação que o navegador dá à janela: "Chrome", ou "Chrome._crx_..." nos sites instalados.</summary>
    private static string AppIdOf(nint window)
    {
        var id = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(window, ref id, out var store) != 0)
            return "";
        try
        {
            var key = new PropertyKey { Format = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 };   // PKEY_AppUserModel_ID
            if (store.GetValue(ref key, out var value) != 0)
                return "";
            var text = value.Type == 31 ? Marshal.PtrToStringUni(value.Pointer) : null;   // VT_LPWSTR
            _ = PropVariantClear(ref value);
            return text ?? "";
        }
        finally
        {
            Marshal.FinalReleaseComObject(store);
        }
    }

    private static void BringToFront(nint window)
    {
        if (IsIconic(window))
            ShowWindow(window, 9);   // SW_RESTORE
        SetForegroundWindow(window);
    }

    private static void PressEnter()
    {
        const byte enter = 0x0D;
        keybd_event(enter, 0, 0, 0);
        keybd_event(enter, 0, 2, 0);   // KEYEVENTF_KEYUP
    }

    private delegate bool EnumWindowsCallback(nint window, nint parameter);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid Format;
        public uint Id;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public nint Pointer;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsCallback callback, nint parameter);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder text, int length);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder text, int length);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(nint window);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint window, int command);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scan, uint flags, nuint extra);

    [DllImport("shell32.dll")]
    private static extern int SHGetPropertyStoreForWindow(nint window, ref Guid id, out IPropertyStore store);

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant value);
}
