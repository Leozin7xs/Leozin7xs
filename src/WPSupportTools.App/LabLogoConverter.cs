using System.Globalization;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace WPSupportTools.App;

/// <summary>Nome do laboratório (ex.: "Santa Helena") → logo dele (Assets/Labs). Sem logo: null.</summary>
public sealed class LabLogoConverter : IValueConverter
{
    private static readonly Dictionary<string, string> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Santa Helena"] = "santa-helena.png",
        ["Widal"] = "widal.png",
        ["Endocrimeta"] = "endocrimeta.png",
    };

    private static readonly Dictionary<string, BitmapImage> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static BitmapImage? For(string? laboratory)
    {
        if (laboratory is null || !Files.TryGetValue(laboratory.Trim(), out var file))
            return null;

        lock (Cache)
        {
            if (!Cache.TryGetValue(laboratory.Trim(), out var image))
            {
                image = new BitmapImage();
                image.BeginInit();
                image.UriSource = new Uri($"pack://application:,,,/Assets/Labs/{file}", UriKind.Absolute);
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.EndInit();
                image.Freeze();
                Cache[laboratory.Trim()] = image;
            }
            return image;
        }
    }

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => For(value as string);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
