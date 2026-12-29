using System.Buffers.Binary;
using System.Text;

namespace WPSupportTools.Core.Modules.Printing.Labels;

/// <summary>
/// Opções de impressão das Zebra guardadas na parte privada do DEVMODE (preferências de impressão), além do
/// tamanho. Só os layouts de driver mapeados são alterados; qualquer outro volta igual.
/// <list type="bullet">
///   <item><b>ZDesigner ZPL</b> (ZD220/ZD230, NiceLabel, bloco privado de 13482 bytes, ou 11766 no 8.6.4): "Opções de impressão"
///         em Escuridão 26 e Modo de impressão Térmico direto (o driver vem com 15 e Transferência térmica);
///         "Opções de gráficos" em Interpolação Clipart, Modo de transferência Impressão direta e Tipo de gráfico ZIP. O driver vem com
///         Interpolação em Foto. Com "Baixar" ele troca o tipo de gráfico para Padrão; por isso os três são gravados
///         juntos.</item>
///   <item><b>ZDesigner 5.x</b> (pacote antigo: TLP 2844, GC420t EPL e ZPL, ZD220/ZD230 EPL; bloco privado de 1533
///         bytes, o mesmo em todos os modelos): Dithering None, Direct thermal, Darkness 13 (escala até 15, EPL) ou 26
///         (até 30, ZPL), velocidade máxima na GC420 e, nos EPL, "rotate 180°" marcado. Darkness e Dithering ficam numa área protegida por um CRC-16 (CCITT, polinômio
///         0x1021) que vai até o fim do DEVMODE; sem recalcular o CRC o driver descarta essas opções. O CRC é
///         recalculado pela diferença em relação ao DEVMODE lido do driver (CRC é linear), sem precisar saber onde
///         a área começa.</item>
/// </list>
/// Mapeamento detalhado em docs/padrao-etiquetadoras.md.
/// </summary>
public static class ZebraGraphics
{
    private enum Layout { Unknown, Zpl, Classic }

    /// <summary>
    /// Onde o driver ZDesigner ZPL guarda cada opção (posição absoluta no DEVMODE, uint32). O tamanho do bloco privado diz
    /// qual versão é. ZD220 e ZD230 são o mesmo driver: na mesma versão só muda o nome do modelo.
    /// </summary>
    /// <param name="Interpolation">0 = Foto ... 5 = Clipart.</param>
    /// <param name="GraphicsType">2 = ZIP, 11 = Padrão (outros valores a tela mostra como ZIP).</param>
    /// <param name="TransferMode">Imagem: 0 = Impressão direta, 1 = Baixar.</param>
    /// <param name="PrintMode">0 = Transferência térmica (padrão do driver), 1 = Térmico direto.</param>
    /// <param name="Darkness">Escala interna do driver: 0 … 1000 para a escala 0 … 30 da tela (15 = 500).</param>
    private sealed record ZplMap(int DriverExtra, int Interpolation, int GraphicsType, int TransferMode, int PrintMode, int Darkness);

    private static readonly ZplMap[] ZplMaps =
    [
        new(13482, 1888, 1872, 2136, 1836, 3006),   // mapeado no ZD220-203dpi ZPL em 10/11 e 24/11
        new(11766, 1578, 1562, 1826, 1526, 2485),   // 8.6.4, mapeado na tela do ZD230-203dpi ZPL em 29/12
    ];

    /// <summary>Assinatura gravada pelos drivers ZDesigner (NiceLabel) no fim do bloco privado.</summary>
    private static readonly byte[] Signature = Encoding.ASCII.GetBytes("NICELbl");

    // ---- ZDesigner ZPL ----
    public const int Clipart = 5;
    public const int DirectPrint = 0;
    public const int Zip = 2;
    private const int GraphicsTypeDefault = 11;
    public const int DirectThermal = 1;
    /// <summary>Escuridão padrão WP no ZPL (escala da tela, até 30).</summary>
    public const int ZplDarkness = 26;

    /// <summary>Escuridão da tela (0 a 30) → valor gravado pelo driver (a tela grava 26 como 866).</summary>
    internal static uint ZplDarknessValue(int darkness) => (uint)(darkness * 1000 / 30);

    private static int ZplDarknessOnScreen(uint value) => (int)Math.Round(value * 30 / 1000.0);

    // ---- ZDesigner 5.x (mapeado na TLP 2844; conferido na GC420t EPL/ZPL, ZD220 EPL e ZD230 EPL) ----
    private const int ClassicDriverExtra = 1533;
    /// <summary>"rotate 180°": 1 byte, 0/1. Fica fora da área do CRC.</summary>
    private const int TlpRotateOffset = 230;
    /// <summary>CRC-16 da área protegida (uint32, só os 16 bits de baixo são usados).</summary>
    private const int TlpCrcOffset = 898;
    /// <summary>Darkness: 0 a 15 (uint32).</summary>
    private const int TlpDarknessOffset = 1252;
    /// <summary>Dithering: 0 = Smooth, 1 = Scanned, 2 = Detail, 3 = None (uint32).</summary>
    private const int TlpDitheringOffset = 1488;
    /// <summary>Media settings. EPL: 0 = Direct thermal, 1 = Thermal transfer; no driver ZPL é o contrário.</summary>
    private const int ClassicMediaOffset = 1364;
    /// <summary>Velocidade. EPL: décimos de cm/s (50, 76, 101); ZPL: polegadas/s (2, 3, 4).</summary>
    private const int ClassicSpeedOffset = 1256;
    /// <summary>Nome do modelo gravado pelo driver (ASCII, terminado em zero).</summary>
    private const int TlpModelOffset = 1700;
    private static readonly byte[] ClassicModelPrefix = Encoding.ASCII.GetBytes("ZDesigner ");
    private const int ClassicModelMaxLength = 48;

    public const int TlpDarkness = 13;
    public const int TlpDitheringNone = 3;
    private static readonly string[] DitheringNames = ["Smooth", "Scanned", "Detail", "None"];

    /// <summary>Gráficos em "None" (tudo preto, sem meio-tom)? Só isso, sem olhar escuridão etc.</summary>
    public static bool IsGraphicsNone(byte[] devMode) => LayoutOf(devMode) switch
    {
        Layout.Zpl => MapOf(devMode) is { } map && Read(devMode, map.Interpolation) == Clipart &&
                      Read(devMode, map.TransferMode) == DirectPrint && Read(devMode, map.GraphicsType) == Zip,
        Layout.Classic => Read(devMode, TlpDitheringOffset) == TlpDitheringNone,
        _ => true,
    };

    /// <summary>Cópia só com os gráficos em "None" (escuridão, modo e rotação ficam como estão).</summary>
    public static byte[] WithGraphicsNone(byte[] devMode)
    {
        var copy = (byte[])devMode.Clone();
        switch (LayoutOf(copy))
        {
            case Layout.Zpl:
                WriteZplGraphics(copy);
                break;
            case Layout.Classic:
                BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(TlpDitheringOffset), TlpDitheringNone);
                FixTlpCrc(devMode, copy);
                break;
        }
        return copy;
    }

    private static void WriteZplGraphics(byte[] copy)
    {
        var map = MapOf(copy)!;
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(map.Interpolation), Clipart);
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(map.TransferMode), DirectPrint);
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(map.GraphicsType), Zip);
    }

    /// <summary>O driver 5.x de linguagem EPL tem escuridão até 15 e imprime girado; o ZPL vai até 30, em retrato.</summary>
    private static bool IsEpl(byte[] devMode) => ZebraModel.LanguageOf(ClassicModel(devMode)) == ZebraLanguage.Epl;

    private static int ClassicDarkness(byte[] devMode) => IsEpl(devMode) ? TlpDarkness : ZplDarkness;

    private static uint ClassicDirectThermal(byte[] devMode) => IsEpl(devMode) ? 0u : 1u;

    /// <summary>Velocidade máxima, conferida na lista do driver de cada modelo; null = modelo não conferido, fica como está.</summary>
    private static uint? ClassicTopSpeed(byte[] devMode) =>
        ClassicModel(devMode) switch
        {
            var m when m.Contains("GC420", StringComparison.OrdinalIgnoreCase) => IsEpl(devMode) ? 101u : 4u,
            var m when m.Contains("TLP 2844", StringComparison.OrdinalIgnoreCase) && IsEpl(devMode) => 83u,
            var m when m.Contains("ZD220", StringComparison.OrdinalIgnoreCase) && IsEpl(devMode) => 100u,
            _ => null,
        };

    private static string ClassicModel(byte[] devMode)
    {
        var name = devMode.AsSpan(TlpModelOffset, ClassicModelMaxLength);
        var end = name.IndexOf((byte)0);
        return Encoding.ASCII.GetString(end < 0 ? name : name[..end]);
    }

    /// <summary>O DEVMODE é de um driver mapeado e os valores estão dentro do esperado?</summary>
    public static bool IsKnownLayout(byte[] devMode) => LayoutOf(devMode) != Layout.Unknown;

    /// <summary>Já está no padrão WP? Layout desconhecido conta como "não dá para conferir" (true: nada a fazer).</summary>
    public static bool IsStandard(byte[] devMode) => LayoutOf(devMode) switch
    {
        Layout.Zpl => IsGraphicsNone(devMode) && MapOf(devMode) is { } map && Read(devMode, map.PrintMode) == DirectThermal &&
                      ZplDarknessOnScreen(Read(devMode, map.Darkness)) == ZplDarkness,
        Layout.Classic => Read(devMode, TlpDarknessOffset) == ClassicDarkness(devMode) &&
                          Read(devMode, TlpDitheringOffset) == TlpDitheringNone &&
                          Read(devMode, ClassicMediaOffset) == ClassicDirectThermal(devMode) &&
                          (ClassicTopSpeed(devMode) is not { } speed || Read(devMode, ClassicSpeedOffset) == speed) &&
                          (!IsEpl(devMode) || devMode[TlpRotateOffset] == 1),
        _ => true,
    };

    /// <summary>Cópia no padrão WP; layout desconhecido volta igual.</summary>
    public static byte[] WithStandard(byte[] devMode)
    {
        var copy = (byte[])devMode.Clone();
        switch (LayoutOf(copy))
        {
            case Layout.Zpl:
                WriteZplGraphics(copy);
                var map = MapOf(copy)!;
                BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(map.PrintMode), DirectThermal);
                if (ZplDarknessOnScreen(Read(copy, map.Darkness)) != ZplDarkness)
                    BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(map.Darkness), ZplDarknessValue(ZplDarkness));
                break;

            case Layout.Classic:
                BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(TlpDarknessOffset), (uint)ClassicDarkness(copy));
                BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(TlpDitheringOffset), TlpDitheringNone);
                BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(ClassicMediaOffset), ClassicDirectThermal(copy));
                if (ClassicTopSpeed(copy) is { } speed)
                    BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(ClassicSpeedOffset), speed);
                FixTlpCrc(devMode, copy);
                if (IsEpl(copy))
                    copy[TlpRotateOffset] = 1;
                break;
        }

        return copy;
    }

    public static string Describe(byte[] devMode)
    {
        switch (LayoutOf(devMode))
        {
            case Layout.Zpl:
                var map = MapOf(devMode)!;
                var interpolation = Read(devMode, map.Interpolation);
                var transfer = Read(devMode, map.TransferMode);
                var graphics = Read(devMode, map.GraphicsType);
                return $"escuridão {ZplDarknessOnScreen(Read(devMode, map.Darkness))}, " +
                       $"{(Read(devMode, map.PrintMode) == DirectThermal ? "térmico direto" : "transferência térmica")}, " +
                       $"interpolação {(interpolation == Clipart ? "Clipart" : interpolation == 0 ? "Foto" : $"nível {interpolation}")}, " +
                       $"{(transfer == DirectPrint ? "impressão direta" : "baixar")}, " +
                       $"gráfico {(graphics == Zip ? "ZIP" : graphics == GraphicsTypeDefault ? "Padrão" : graphics.ToString())}";

            case Layout.Classic:
                var dithering = Read(devMode, TlpDitheringOffset);
                return $"darkness {Read(devMode, TlpDarknessOffset)}, dithering {DitheringNames[dithering]}, " +
                       $"{(Read(devMode, ClassicMediaOffset) == ClassicDirectThermal(devMode) ? "térmico direto" : "transferência térmica")}, " +
                       $"{(devMode[TlpRotateOffset] == 1 ? "rotação 180°" : "sem rotação 180°")}";

            default:
                return $"gráficos: driver não reconhecido (bloco de {new Platform.DevMode(devMode).DriverExtraSize} bytes), não alterados";
        }
    }

    /// <summary>Pelo tamanho do bloco privado. Null: não é um ZPL mapeado.</summary>
    private static ZplMap? MapOf(byte[] devMode)
    {
        var extra = BinaryPrimitives.ReadUInt16LittleEndian(devMode.AsSpan(70));
        return ZplMaps.FirstOrDefault(m => m.DriverExtra == extra);
    }

    private static Layout LayoutOf(byte[] devMode)
    {
        if (devMode.Length < 220 || devMode.AsSpan(devMode.Length - Math.Min(64, devMode.Length)).IndexOf(Signature) < 0)
            return Layout.Unknown;

        var driverExtra = BinaryPrimitives.ReadUInt16LittleEndian(devMode.AsSpan(70));
        if (MapOf(devMode) is { } map && devMode.Length >= 220 + map.DriverExtra &&
            Read(devMode, map.Interpolation) <= Clipart && Read(devMode, map.TransferMode) <= 1 &&
            Read(devMode, map.GraphicsType) <= 32 && Read(devMode, map.PrintMode) <= 1 &&
            Read(devMode, map.Darkness) <= 1000)
            return Layout.Zpl;

        if (driverExtra == ClassicDriverExtra && devMode.Length == 220 + ClassicDriverExtra &&
            devMode.AsSpan(TlpModelOffset).StartsWith(ClassicModelPrefix) &&
            Read(devMode, TlpDarknessOffset) <= (IsEpl(devMode) ? 15u : 30u) && Read(devMode, TlpDitheringOffset) <= 3 &&
            devMode[TlpRotateOffset] <= 1 && Read(devMode, ClassicMediaOffset) <= 1 && Read(devMode, TlpCrcOffset) <= ushort.MaxValue)
            return Layout.Classic;

        return Layout.Unknown;
    }

    /// <summary>
    /// Atualiza o CRC de <paramref name="changed"/> a partir do CRC (válido) de <paramref name="original"/>:
    /// CRC(novo) = CRC(original) XOR CRC0(diferença), com CRC0 = CRC-16 0x1021 começando em zero. Só vale para
    /// mudanças dentro da área do CRC (depois do próprio campo).
    /// </summary>
    private static void FixTlpCrc(byte[] original, byte[] changed)
    {
        var first = TlpDarknessOffset;   // primeira posição alterada dentro da área protegida
        var delta = new byte[original.Length - first];
        for (var i = 0; i < delta.Length; i++)
            delta[i] = (byte)(original[first + i] ^ changed[first + i]);

        var crc = Read(original, TlpCrcOffset) ^ Crc16Ccitt(delta);
        BinaryPrimitives.WriteUInt32LittleEndian(changed.AsSpan(TlpCrcOffset), crc);
    }

    internal static ushort Crc16Ccitt(ReadOnlySpan<byte> data, ushort crc = 0)
    {
        foreach (var b in data)
        {
            crc ^= (ushort)(b << 8);
            for (var bit = 0; bit < 8; bit++)
                crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
        }

        return crc;
    }

    private static uint Read(byte[] devMode, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(devMode.AsSpan(offset));
}
