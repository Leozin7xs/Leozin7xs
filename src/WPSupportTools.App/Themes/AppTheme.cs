using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace WPSupportTools.App.Themes;

/// <summary>Modo claro ou escuro da tela das unidades: segue o Windows até alguém escolher no menu "Mais opções".</summary>
internal static class AppTheme
{
    private static readonly string ChoiceFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WPSupportTools", "aparencia.txt");

    public static bool IsDark { get; private set; }

    public static void ApplySaved()
    {
        string? choice = null;
        try
        {
            choice = File.Exists(ChoiceFile) ? File.ReadAllText(ChoiceFile).Trim() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sem ler a escolha, segue o Windows.
        }
        Apply(choice switch { "escuro" => true, "claro" => false, _ => WindowsIsDark() });
    }

    public static void Toggle()
    {
        Apply(!IsDark);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ChoiceFile)!);
            File.WriteAllText(ChoiceFile, IsDark ? "escuro" : "claro");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Vale até fechar o programa.
        }
    }

    /// <summary>A barra de título é do Windows: precisa pedir a cor a ele.</summary>
    public static void PaintTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var dark = IsDark ? 1 : 0;
        if (handle != 0)
            _ = DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));   // DWMWA_USE_IMMERSIVE_DARK_MODE; o Windows antigo ignora
    }

    private static void Apply(bool dark)
    {
        IsDark = dark;
        Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Themes/{(dark ? "Dark" : "Light")}.xaml", UriKind.Absolute),
        };
        foreach (Window window in Application.Current.Windows)
            PaintTitleBar(window);
    }

    private static bool WindowsIsDark() =>
        Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
