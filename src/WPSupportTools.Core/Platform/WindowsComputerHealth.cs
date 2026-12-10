using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WPSupportTools.Core.Platform;

internal sealed class WindowsComputerHealth : IComputerHealth
{
    private static readonly TimeSpan WmiTimeout = TimeSpan.FromSeconds(12);

    private static readonly string[] RestartPendingKeys =
    [
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired",
        @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending",
    ];

    public TimeSpan Uptime() => TimeSpan.FromMilliseconds(Environment.TickCount64);

    public bool RestartPending()
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            foreach (var path in RestartPendingKeys)
            {
                using var key = machine.OpenSubKey(path);
                if (key is not null)
                    return true;
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
        }

        return false;
    }

    public MemoryInfo Memory()
    {
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        if (!GlobalMemoryStatusEx(ref status))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return new MemoryInfo((long)status.TotalPhysical, (long)status.AvailablePhysical);
    }

    private static string SystemDrive => Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";

    public DiskSpace SystemDisk()
    {
        var drive = new DriveInfo(SystemDrive);
        return new DiskSpace(drive.TotalSize, drive.AvailableFreeSpace);
    }

    public async Task<DiskHardware> SystemDiskHardwareAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Em outra thread: o WMI de alguns PCs trava sem obedecer ao tempo limite.
            return await Task.Run(ReadDiskHardware, cancellationToken).WaitAsync(WmiTimeout, cancellationToken);
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException or TimeoutException
                                       or InvalidCastException)
        {
            return new DiskHardware(null, null);
        }
    }

    private static DiskHardware ReadDiskHardware()
    {
        var scope = new ManagementScope(@"root\Microsoft\Windows\Storage");
        var number = Query(scope, $"SELECT DiskNumber FROM MSFT_Partition WHERE DriveLetter = '{SystemDrive[0]}'", "DiskNumber")
            .Select(v => Convert.ToString(v[0])).FirstOrDefault();
        if (number is null)
            return new DiskHardware(null, null);

        var disk = Query(scope, $"SELECT MediaType, HealthStatus FROM MSFT_PhysicalDisk WHERE DeviceId = '{number}'",
            "MediaType", "HealthStatus").FirstOrDefault();
        if (disk is null)
            return new DiskHardware(null, null);

        return new DiskHardware(
            disk[0] is null ? null : Convert.ToInt32(disk[0]) switch { 3 => true, 4 => false, _ => null },
            disk[1] is null ? null : Convert.ToInt32(disk[1]) switch { 0 => false, 1 or 2 => true, _ => null });
    }

    private static List<object?[]> Query(ManagementScope scope, string query, params string[] fields)
    {
        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(query),
            new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(10), ReturnImmediately = true, Rewindable = false });
        using var collection = searcher.Get();
        var rows = new List<object?[]>();
        foreach (var item in collection.Cast<ManagementObject>())
        {
            using (item)
                rows.Add(fields.Select(f => (object?)item[f]).ToArray());
        }
        return rows;
    }

    public async Task<LoadSample> SampleLoadAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        var before = Snapshot();
        GetSystemTimes(out var idle0, out var kernel0, out var user0);
        var clock = Stopwatch.StartNew();
        await Task.Delay(duration, cancellationToken);
        var after = Snapshot();
        GetSystemTimes(out var idle1, out var kernel1, out var user1);

        // O tempo do kernel já inclui o ocioso.
        var total = kernel1 - kernel0 + (user1 - user0);
        var totalPercent = total <= 0 ? 0 : 100.0 * (total - (idle1 - idle0)) / total;
        var available = clock.Elapsed.TotalMilliseconds * Environment.ProcessorCount;

        var programs = after
            .Select(a => (a.Value.Name, a.Value.Memory,
                Cpu: before.TryGetValue(a.Key, out var b) ? (a.Value.Cpu - b.Cpu).TotalMilliseconds : 0))
            .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProgramLoad(g.Key, 100.0 * g.Sum(p => p.Cpu) / available, g.Sum(p => p.Memory)))
            .ToList();
        return new LoadSample(totalPercent, programs);
    }

    /// <summary>Programas visíveis agora; os protegidos do Windows ficam de fora (sem permissão de leitura).</summary>
    private static Dictionary<int, (string Name, TimeSpan Cpu, long Memory)> Snapshot()
    {
        var result = new Dictionary<int, (string, TimeSpan, long)>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id is 0 or 4 || process.Id == Environment.ProcessId)
                        continue;
                    result[process.Id] = (process.ProcessName, process.TotalProcessorTime, process.PrivateMemorySize64);
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException)
                {
                }
            }
        }
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
}

/// <summary>Lista fechada das pastas que a limpeza pode tocar. Downloads, Documentos e Lixeira nunca entram.</summary>
internal sealed class WindowsCleanupFolders : ICleanupFolders
{
    /// <summary>O mesmo prazo da Limpeza de Disco do Windows.</summary>
    private static readonly TimeSpan OneWeek = TimeSpan.FromDays(7);
    private static readonly TimeSpan OneMonth = TimeSpan.FromDays(30);

    public IReadOnlyList<CleanupTarget> User()
    {
        // Não usa a variável TEMP: ela pode apontar para qualquer lugar.
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrEmpty(local)
            ? []
            :
            [
                new CleanupTarget(Path.Combine(local, "Temp"), Recursive: true, OneWeek),
                new CleanupTarget(Path.Combine(local, "CrashDumps"), Recursive: false, OneWeek),
            ];
    }

    public IReadOnlyList<CleanupTarget> Windows(bool restartPending)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrEmpty(windows))
            return [];

        // Qualquer usuário cria arquivos em Windows\Temp. Entrar em subpastas ali, com a conta do sistema, deixaria
        // alguém trocar uma pasta por um atalho e fazer o serviço apagar outra coisa: por isso, só arquivos soltos.
        var targets = new List<CleanupTarget> { new(Path.Combine(windows, "Temp"), Recursive: false, OneWeek) };

        // Só o sistema grava aqui. Com atualização esperando reiniciar, os arquivos ainda vão ser usados.
        if (!restartPending)
            targets.Add(new CleanupTarget(Path.Combine(windows, "SoftwareDistribution", "Download"), Recursive: true, OneMonth));
        return targets;
    }
}
