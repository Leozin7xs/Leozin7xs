using System.Runtime.InteropServices;

namespace WPSupportTools.Core.Modules.Technician;

/// <summary>
/// Diferencia um atalho de pasta (leva a outro lugar do disco) de uma pasta do OneDrive, que o Windows também marca
/// como "ponto de nova análise" mas cujo conteúdo está mesmo ali.
/// </summary>
internal static class FolderLinks
{
    /// <summary>Bit "name surrogate" do Windows: a pasta é só um nome que aponta para outra.</summary>
    private const uint NameSurrogate = 0x20000000;

    internal static bool PointsElsewhere(uint reparseTag) => (reparseTag & NameSurrogate) != 0;

    /// <summary>Na dúvida (não deu para consultar), trata como atalho: melhor não entrar do que contar duas vezes.</summary>
    public static bool PointsElsewhere(string path)
    {
        var handle = FindFirstFileW(@"\\?\" + path, out var data);
        if (handle == InvalidHandle)
            return true;
        FindClose(handle);
        return PointsElsewhere(data.ReparseTag);
    }

    private static readonly IntPtr InvalidHandle = new(-1);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr FindFirstFileW(string fileName, out FindData data);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FindClose(IntPtr handle);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
    private struct FindData
    {
        public uint Attributes;
        public long CreationTime, LastAccessTime, LastWriteTime;
        public uint SizeHigh, SizeLow;
        public uint ReparseTag;
        public uint Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string FileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string ShortName;
    }
}
