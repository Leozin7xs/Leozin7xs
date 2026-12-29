using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Automation;

namespace WPSupportTools.App.Support;

/// <summary>
/// Leva a mensagem para o WhatsApp que já está aberto, em vez de abrir outro. Reconhece as três formas de usar:
/// o programa da Microsoft Store, o "instalado" pelo navegador e a aba do Chrome ou do Edge.
/// Só lê a barra do navegador (abas e endereço); nunca lê conversas nem envia nada.
/// </summary>
internal static partial class WhatsAppWindow
{
    private const string BrowserWindowClass = "Chrome_WidgetWin_1";   // Chrome, Edge e os outros feitos do Chromium
    private const string InstalledAppId = "hnpfjngllnobngcgfapefoaidbinmjnm";   // web.whatsapp.com instalado pelo navegador
    private static readonly string[] StoreProcesses = ["WhatsApp", "WhatsApp.Root"];
    private static readonly TimeSpan GiveUpAfter = TimeSpan.FromSeconds(8);

    /// <param name="webLink">https://web.whatsapp.com/send?...</param>
    /// <param name="appLink">whatsapp://send?... (o mesmo pedido, para o programa da Store)</param>
    /// <returns>Onde a mensagem foi parar, para o log; null se não havia WhatsApp aberto (ou não deu para usar).</returns>
    public static string? TryOpen(string webLink, string appLink)
    {
        var windows = OpenWindows();
        var store = StoreProcesses.SelectMany(Process.GetProcessesByName).Select(p => (uint)p.Id).ToHashSet();

        if (store.Count > 0 && windows.Any(w => store.Contains(w.ProcessId) || w is { Class: "ApplicationFrameWindow", Title: "WhatsApp" }))
            return OpenInStoreApp(appLink);

        if (windows.FirstOrDefault(IsInstalledFromBrowser) is { } app && OpenInInstalledApp(app, webLink))
            return "app do navegador";

        var clock = Stopwatch.StartNew();
        foreach (var window in windows.Where(w => w.Class == BrowserWindowClass && !IsInstalledSite(w)))
        {
            if (clock.Elapsed > GiveUpAfter)
                break;
            if (OpenInTab(window, webLink, clock))
                return "aba do navegador";
        }

        return store.Count > 0 ? OpenInStoreApp(appLink) : null;   // aberto só perto do relógio
    }

    private static string OpenInStoreApp(string appLink)
    {
        Process.Start(new ProcessStartInfo(appLink) { UseShellExecute = true })?.Dispose();
        return "programa do WhatsApp";
    }

    // ---------------- Instalado pelo navegador ----------------

    /// <summary>Chrome: "Chrome._crx_..."; Edge: "web.whatsapp.com-4DFCD4DE_...!App".</summary>
    private static bool IsInstalledSite(Window w) =>
        w.AppId.Contains("_crx_", StringComparison.Ordinal) || w.AppId.EndsWith("!App", StringComparison.Ordinal);

    private static bool IsInstalledFromBrowser(Window w) =>
        w.Class == BrowserWindowClass && IsInstalledSite(w) && w.Title.Contains("WhatsApp", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Fecha a janela dele e abre a mesma já na conversa: no fim, continua uma só. Mandar o endereço com ela aberta não
    /// serve: o navegador entrega, mas o WhatsApp Web só aproveita links de chamada e ignora os de mensagem.
    /// </summary>
    private static bool OpenInInstalledApp(Window window, string webLink)
    {
        string? browser;
        using (var process = Process.GetProcessById((int)window.ProcessId))
            browser = process.MainModule?.FileName;
        if (browser is null)
            return false;

        var start = new ProcessStartInfo(browser) { UseShellExecute = false };
        if (ProfileOf(window, Path.GetDirectoryName(browser)!) is { } profile)
            start.ArgumentList.Add($"--profile-directory={profile}");
        start.ArgumentList.Add($"--app-id={InstalledAppId}");
        start.ArgumentList.Add($"--app-launch-url-for-shortcuts-menu-item={webLink}");

        // Se ele pedir confirmação para sair (uma chamada em andamento, por exemplo), não insiste.
        PostMessage(window.Handle, 0x0010, 0, 0);   // WM_CLOSE
        for (var waited = 0; IsWindow(window.Handle); waited += 100)
        {
            if (waited >= 4000)
                return false;
            Thread.Sleep(100);
        }
        Process.Start(start)?.Dispose();
        return true;
    }

    /// <summary>Perfil do navegador em que ele foi instalado, lido do atalho. Null: o navegador usa o último perfil.</summary>
    private static string? ProfileOf(Window window, string browserFolder)
    {
        var profiles = new List<string>();
        var shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
        try
        {
            foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.CommonDesktopDirectory })
            {
                var path = Environment.GetFolderPath(folder);
                if (!Directory.Exists(path))
                    continue;
                foreach (var file in Directory.EnumerateFiles(path, "*WhatsApp*.lnk", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                {
                    dynamic shortcut = ((dynamic)shell).CreateShortcut(file);
                    string target = shortcut.TargetPath, arguments = shortcut.Arguments;
                    if (target.StartsWith(browserFolder, StringComparison.OrdinalIgnoreCase) &&
                        arguments.Contains(InstalledAppId, StringComparison.Ordinal) && ProfileArgument().Match(arguments) is { Success: true } match)
                        profiles.Add(match.Groups["quoted"].Success ? match.Groups["quoted"].Value : match.Groups["plain"].Value);
                }
            }
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }

        // Fora do perfil principal, a identificação da janela termina com o nome dele, sem espaços.
        return profiles.FirstOrDefault(p => window.AppId.EndsWith("." + p.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)) ??
               profiles.FirstOrDefault(p => p == "Default") ?? profiles.FirstOrDefault();
    }

    // ---------------- Aba do navegador ----------------

    private static bool OpenInTab(Window window, string webLink, Stopwatch clock)
    {
        try
        {
            var root = AutomationElement.FromHandle(window.Handle);
            var tab = Find(root, ControlType.TabItem).FirstOrDefault(t => t.Current.Name.Contains("WhatsApp", StringComparison.OrdinalIgnoreCase));
            if (tab is null)
                return false;

            BringToFront(window.Handle);
            ((SelectionItemPattern)tab.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            Thread.Sleep(300);

            // Confere pelo endereço: uma aba com "WhatsApp" só no título (uma busca, uma notícia) não serve.
            var address = Find(root, ControlType.Edit).FirstOrDefault(e => ReadAddress(e) is { } text && WhatsAppAddress().IsMatch(text));
            if (address is null)
                return false;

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
            return false;   // a aba fechou no meio, ou o navegador não deixou: abre do jeito normal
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

    [GeneratedRegex("""--profile-directory=(?:"(?<quoted>[^"]+)"|(?<plain>\S+))""")]
    private static partial Regex ProfileArgument();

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
