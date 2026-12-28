using System.Diagnostics.Eventing.Reader;
using System.Management;
using System.Runtime.InteropServices;

namespace WPSupportTools.Core.Platform;

public sealed class WindowsComputerWear : IComputerWear
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private const long ThirtyDaysInMs = 30L * 24 * 60 * 60 * 1000;

    public async Task<ComputerWear> ReadAsync(CancellationToken cancellationToken)
    {
        var (disk, wear) = await TryAsync(ReadDisk, cancellationToken);
        var power = await TryAsync(() => ((int, int)?)ReadShutdowns(), cancellationToken);
        var errors = disk is { } number ? await TryAsync(() => (int?)ReadDiskErrors(number), cancellationToken) : null;
        return new ComputerWear(wear, errors, power?.Item1, power?.Item2);
    }

    /// <summary>Em outra thread: o WMI de alguns PCs trava sem obedecer ao tempo limite.</summary>
    private static async Task<T?> TryAsync<T>(Func<T?> read, CancellationToken cancellationToken)
    {
        try
        {
            return await Task.Run(read, cancellationToken).WaitAsync(Timeout, cancellationToken);
        }
        catch (Exception ex) when (ex is ManagementException or COMException or EventLogException or UnauthorizedAccessException
                                       or TimeoutException or InvalidCastException or FormatException or OverflowException)
        {
            return default;
        }
    }

    private static (uint? Disk, int? Wear) ReadDisk()
    {
        var drive = (Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\")[0];
        var scope = new ManagementScope(@"root\Microsoft\Windows\Storage");
        using var partitions = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT DiskNumber FROM MSFT_Partition WHERE DriveLetter = '{drive}'"));
        using var partition = partitions.Get().Cast<ManagementObject>().FirstOrDefault();
        if (partition?["DiskNumber"] is not { } value)
            return default;

        var number = Convert.ToUInt32(value);
        using var disks = new ManagementObjectSearcher(scope, new ObjectQuery($"SELECT * FROM MSFT_PhysicalDisk WHERE DeviceId = '{number}'"));
        using var disk = disks.Get().Cast<ManagementObject>().FirstOrDefault();
        try
        {
            using var counter = disk?.GetRelated("MSFT_StorageReliabilityCounter").Cast<ManagementObject>().FirstOrDefault();
            return (number, counter?["Wear"] is { } wear ? Math.Min(100, Convert.ToInt32(wear)) : null);
        }
        catch (ManagementException)
        {
            return (number, null);   // disco que não informa o desgaste: os erros dele ainda valem
        }
    }

    private static int ReadDiskErrors(uint disk) => Events("disk", "EventID=7 or EventID=52")
        .Count(e => e.Properties.Any(p => p.Value is string device && device.Contains($@"\Harddisk{disk}\", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Kernel-Power 41: "o sistema foi reinicializado sem ser desligado corretamente".</summary>
    private static (int PowerLosses, int BlueScreens) ReadShutdowns()
    {
        var powerLosses = 0;
        var blueScreens = 0;
        using var fields = new EventLogPropertySelector(["Event/EventData/Data[@Name='BugcheckCode']", "Event/EventData/Data[@Name='PowerButtonTimestamp']"]);
        foreach (var record in Events("Microsoft-Windows-Kernel-Power", "EventID=41"))
        {
            var values = ((EventLogRecord)record).GetPropertyValues(fields);
            var (blueScreen, powerLoss) = CauseOf(Convert.ToInt64(values[0] ?? 0), Convert.ToInt64(values[1] ?? 0));
            powerLosses += powerLoss ? 1 : 0;
            blueScreens += blueScreen ? 1 : 0;
        }
        return (powerLosses, blueScreens);
    }

    internal static (bool BlueScreen, bool PowerLoss) CauseOf(long bugcheckCode, long powerButtonTimestamp) =>
        (bugcheckCode != 0, bugcheckCode == 0 && powerButtonTimestamp == 0);

    private static IEnumerable<EventRecord> Events(string provider, string ids)
    {
        using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName,
            $"*[System[Provider[@Name='{provider}'] and ({ids}) and TimeCreated[timediff(@SystemTime) <= {ThirtyDaysInMs}]]]"));
        while (reader.ReadEvent() is { } record)
        {
            using (record)
                yield return record;
        }
    }
}
