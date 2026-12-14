using System.ComponentModel;
using System.Diagnostics;

namespace WPSupportTools.Core.Platform;

internal sealed class WindowsProcessLauncher : IProcessLauncher
{
    public IReadOnlyList<RunningProcess> FindInCurrentSession(string processName)
    {
        var session = Process.GetCurrentProcess().SessionId;
        var result = new List<RunningProcess>();

        foreach (var process in Process.GetProcessesByName(processName))
        {
            using (process)
            {
                if (process.SessionId != session)
                    continue;

                string? product = null, version = null, path = null;
                try
                {
                    var module = process.MainModule;
                    path = module?.FileName;
                    var info = module?.FileVersionInfo;
                    product = info?.ProductName;
                    version = info?.FileVersion;
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
                {
                    // Sem acesso aos detalhes do executável; o nome do processo basta para a verificação.
                }

                result.Add(new RunningProcess(process.Id, product, version, path));
            }
        }

        return result;
    }

    public bool FileExists(string path) => File.Exists(path);

    public void Start(string executablePath, string? arguments = null)
    {
        using var _ = Process.Start(new ProcessStartInfo(executablePath, arguments ?? "")
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(executablePath),
        });
    }

    public bool Close(int processId, TimeSpan timeout)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            return true;   // já tinha saído
        }

        using (process)
        {
            try
            {
                // Encerra direto: o TSPrint fica na bandeja e pode pedir confirmação ao fechar.
                process.Kill();
                return process.WaitForExit(timeout);
            }
            catch (InvalidOperationException)
            {
                return true;   // saiu nesse meio-tempo
            }
            catch (Win32Exception)
            {
                return false;
            }
        }
    }
}
