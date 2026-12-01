using System.Text.Json;

namespace WPSupportTools.Core.Platform;

/// <summary>
/// Lembra a etiquetadora que funcionou neste computador: o "Localizando a etiquetadora" anota a escolhida e,
/// quando a funcionária responde "Funcionou", ela passa a ser a última que funcionou. Usada para desempatar quando
/// a do TSPrint está desligada/trocada e há mais de uma Zebra ligada.
/// </summary>
public interface ILabelPrinterMemory
{
    /// <summary>Última etiquetadora confirmada ("Funcionou"), ou null.</summary>
    string? LastWorking { get; }

    /// <summary>Anota a etiquetadora escolhida neste atendimento (ainda sem confirmação).</summary>
    void Chosen(string printerName);

    /// <summary>A funcionária disse que funcionou: a anotada vira a última que funcionou.</summary>
    void Confirm();
}

/// <summary>Guarda em %LOCALAPPDATA%\WPSupportTools\etiquetadora.json. Erros de leitura/gravação são ignorados.</summary>
public sealed class LabelPrinterMemoryFile(string path) : ILabelPrinterMemory
{
    public static LabelPrinterMemoryFile Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WPSupportTools", "etiquetadora.json"));

    private sealed record Data(string? Escolhida, string? UltimaQueFuncionou);

    public string? LastWorking => Load().UltimaQueFuncionou;

    public void Chosen(string printerName) => Save(Load() with { Escolhida = printerName });

    public void Confirm()
    {
        var data = Load();
        if (!string.IsNullOrWhiteSpace(data.Escolhida))
            Save(new Data(null, data.Escolhida));
    }

    private Data Load()
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<Data>(File.ReadAllText(path)) ?? new(null, null) : new(null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(null, null);
        }
    }

    private void Save(Data data)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(data));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Sem memória: a escolha segue as outras regras.
        }
    }
}
