using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using WPSupportTools.Core.Modules.Technician;

namespace WPSupportTools.Core.Platform;

/// <summary>
/// Apps e programas do Windows. Precisa rodar como administrador (a Área do técnico sempre roda).
/// Programas: só os de HKLM. Os de HKCU são do usuário que abriu como administrador (não da funcionária), e qualquer
/// usuário pode escrever lá um comando que este processo elevado executaria.
/// Apps da Store: Get-AppxPackage -AllUsers e os pacotes provisionados (os que voltam para cada usuário novo).
/// </summary>
public sealed class WindowsAppInventory : IAppInventory
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private static readonly TimeSpan SilentTimeout = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan PowerShellTimeout = TimeSpan.FromMinutes(5);

    /// <summary>Nome de pacote da Store. Só isso entra no comando do PowerShell.</summary>
    private static readonly Regex PackageName = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{1,120}$", RegexOptions.CultureInvariant);

    public async Task<IReadOnlyList<InstalledApp>> ReadAsync(CancellationToken cancellationToken)
    {
        var programs = await Task.Run(ReadPrograms, cancellationToken);
        var store = await ReadStoreAsync(cancellationToken);
        return [.. programs, .. store];
    }

    public Task RemoveAsync(InstalledApp app, CancellationToken cancellationToken) =>
        app.Kind == AppKind.Store ? RemoveStoreAsync(app.Id, cancellationToken) : RemoveProgramAsync(app, cancellationToken);

    public async Task<bool> IsInstalledAsync(InstalledApp app, CancellationToken cancellationToken)
    {
        if (app.Kind == AppKind.Program)
            return app.Uninstallers.Any(u => KeyExists(u.RegistryKey));

        var output = await RunPowerShellAsync(
            $"if (@(Get-AppxPackage -AllUsers -Name '{Checked(app.Id)}').Count -gt 0) {{ 'sim' }} else {{ 'nao' }}", cancellationToken);
        return output.Trim() != "nao";
    }

    // ---- Programas ----

    private static List<InstalledApp> ReadPrograms()
    {
        var found = new List<(string Name, string? Publisher, Uninstaller Uninstaller)>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var list = root.OpenSubKey(UninstallPath);
            if (list is null)
                continue;

            foreach (var keyName in list.GetSubKeyNames())
            {
                using var key = list.OpenSubKey(keyName);
                if (key?.GetValue("DisplayName") is not string name || string.IsNullOrWhiteSpace(name) ||
                    key.GetValue("SystemComponent") is 1 || key.GetValue("ParentKeyName") is not null ||
                    key.GetValue("ReleaseType") is string release && (release.Contains("Update") || release.Contains("Hotfix")))
                    continue;

                var uninstaller = UninstallCommand.From($"{view}\\{UninstallPath}\\{keyName}", keyName,
                    key.GetValue("WindowsInstaller") is 1, key.GetValue("QuietUninstallString") as string,
                    key.GetValue("UninstallString") as string);
                if (uninstaller.CanRun)
                    found.Add((name.Trim(), (key.GetValue("Publisher") as string)?.Trim(), uninstaller));
            }
        }

        // O mesmo programa pode aparecer em mais de uma chave (32 e 64 bits): uma linha só, remove todas.
        return found
            .GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new InstalledApp(AppKind.Program, g.Key, g.Key, g.Select(f => f.Publisher).FirstOrDefault(p => !string.IsNullOrEmpty(p)))
            {
                Uninstallers = g.Select(f => f.Uninstaller).DistinctBy(u => u.RegistryKey, StringComparer.OrdinalIgnoreCase).ToList(),
            })
            .ToList();
    }

    private static async Task RemoveProgramAsync(InstalledApp app, CancellationToken cancellationToken)
    {
        foreach (var uninstaller in app.Uninstallers.Where(u => KeyExists(u.RegistryKey)))
        {
            if (uninstaller.MsiCode is { } code)
            {
                // 0 ok, 3010/1641 ok (pede reiniciar), 1605 já não estava instalado
                var exit = await RunAsync(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), $"/x {code} /qn /norestart",
                    hidden: true, SilentTimeout, cancellationToken);
                if (exit is not (0 or 3010 or 1641 or 1605))
                    throw new InvalidOperationException($"o desinstalador terminou com o código {exit}");
            }
            else if (uninstaller.QuietCommand is { } quiet && UninstallCommand.Split(quiet) is { } silent)
            {
                await RunAsync(silent.File, silent.Arguments, hidden: true, SilentTimeout, cancellationToken);
            }
            else if (uninstaller.Command is { } command && UninstallCommand.Split(command) is { } window)
            {
                // Abre a janela do desinstalador e espera o técnico terminar (sem tempo limite: pode haver perguntas).
                await RunAsync(window.File, window.Arguments, hidden: false, timeout: null, cancellationToken);
            }
        }
    }

    private static bool KeyExists(string registryKey)
    {
        var parts = registryKey.Split('\\', 2);
        var view = Enum.Parse<RegistryView>(parts[0]);
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
        using var key = root.OpenSubKey(parts[1]);
        return key is not null;
    }

    // ---- Store ----

    private static async Task<List<InstalledApp>> ReadStoreAsync(CancellationToken cancellationToken)
    {
        // Instalados para algum usuário + provisionados (voltam a cada usuário novo). Sem frameworks e sem os do sistema.
        // Sem administrador (só nos testes; a Área do técnico sempre é), lê só os do usuário atual.
        const string script = """
            $admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
            $packages = if ($admin) { Get-AppxPackage -AllUsers } else { Get-AppxPackage }
            $installed = $packages | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable -and -not $_.IsResourcePackage -and $_.SignatureKind -ne 'System' } | ForEach-Object { $_.Name }
            $provisioned = if ($admin) { Get-AppxProvisionedPackage -Online | ForEach-Object { $_.DisplayName } } else { @() }
            @($installed) + @($provisioned) | Where-Object { $_ } | Sort-Object -Unique | ConvertTo-Json -Compress
            """;
        var output = (await RunPowerShellAsync(script, cancellationToken)).Trim();
        if (output.Length == 0)
            return [];

        using var json = JsonDocument.Parse(output);
        List<string?> names = json.RootElement.ValueKind == JsonValueKind.Array
            ? json.RootElement.EnumerateArray().Select(e => e.GetString()).ToList()
            : [json.RootElement.GetString()];

        return names
            .Where(n => n is not null && PackageName.IsMatch(n))
            .Select(n => new InstalledApp(AppKind.Store, n!, AppCatalog.StoreName(n!), null))
            .ToList();
    }

    private static Task RemoveStoreAsync(string id, CancellationToken cancellationToken) =>
        RunPowerShellAsync($$"""
            $n = '{{Checked(id)}}'
            foreach ($p in @(Get-AppxPackage -AllUsers -Name $n)) { Remove-AppxPackage -Package $p.PackageFullName -AllUsers }
            Get-AppxProvisionedPackage -Online | Where-Object { $_.DisplayName -eq $n } | ForEach-Object { Remove-AppxProvisionedPackage -Online -PackageName $_.PackageName | Out-Null }
            """, cancellationToken);

    private static string Checked(string id) =>
        PackageName.IsMatch(id) ? id : throw new ArgumentException("Nome de pacote inválido.", nameof(id));

    // ---- Execução ----

    /// <summary>Roda o PowerShell do Windows. Lança exceção com a primeira linha do erro se o script falhar.</summary>
    private static async Task<string> RunPowerShellAsync(string script, CancellationToken cancellationToken)
    {
        var full = "$ErrorActionPreference = 'Stop'\n[Console]::OutputEncoding = [Text.Encoding]::UTF8\n" + script;
        var info = new ProcessStartInfo(PowerShellPath(),
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(full)))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        using var process = Process.Start(info) ?? throw new InvalidOperationException("o PowerShell não abriu");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(PowerShellTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            cancellationToken.ThrowIfCancellationRequested();
            throw new TimeoutException("o Windows demorou demais para responder");
        }

        if (process.ExitCode != 0)
        {
            var message = (await error).Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
            throw new InvalidOperationException(message ?? $"o PowerShell terminou com o código {process.ExitCode}");
        }
        return await output;
    }

    private static string PowerShellPath()
    {
        // Processo de 32 bits num Windows de 64: o System32 "de verdade" fica em Sysnative.
        var system = !Environment.Is64BitProcess && Environment.Is64BitOperatingSystem
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Sysnative")
            : Environment.SystemDirectory;
        return Path.Combine(system, @"WindowsPowerShell\v1.0\powershell.exe");
    }

    /// <summary>Roda e espera. Sem tempo limite, o cancelamento só para de esperar: a janela do desinstalador fica.</summary>
    private static async Task<int> RunAsync(string file, string arguments, bool hidden, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        if (Path.IsPathRooted(file) && !File.Exists(file))
            throw new InvalidOperationException("o desinstalador não existe mais no PC");

        using var process = Process.Start(new ProcessStartInfo(file, arguments)
        {
            UseShellExecute = !hidden,
            CreateNoWindow = hidden,
            WorkingDirectory = Path.IsPathRooted(file) ? Path.GetDirectoryName(file) : Environment.SystemDirectory,
        }) ?? throw new InvalidOperationException("o desinstalador não abriu");

        if (timeout is null)
        {
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode;
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout.Value);
        try
        {
            await process.WaitForExitAsync(limit.Token);
            return process.ExitCode;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("o desinstalador passou de 20 minutos sem terminar");
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // já tinha saído
        }
    }
}

/// <summary>Lê os comandos de desinstalação do registro.</summary>
internal static class UninstallCommand
{
    private static readonly Regex MsiInCommand = new(@"msiexec(\.exe)?""?\s+/[IX]\s*(?<code>\{[0-9A-F-]{36}\})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex Guid = new(@"^\{[0-9A-F]{8}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{4}-[0-9A-F]{12}\}$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static Uninstaller From(string registryKey, string keyName, bool windowsInstaller, string? quiet, string? command)
    {
        // MSI: o código fica no nome da chave ou no próprio comando ("MsiExec.exe /I{...}" abre a tela de modificar).
        var msi = windowsInstaller && Guid.IsMatch(keyName) ? keyName
            : command is not null && MsiInCommand.Match(command) is { Success: true } m ? m.Groups["code"].Value
            : null;
        return new Uninstaller(registryKey, msi, Blank(quiet), Blank(command));
    }

    /// <summary>Separa o executável dos parâmetros. Aceita caminho com espaços sem aspas (comum no registro).</summary>
    internal static (string File, string Arguments)? Split(string command)
    {
        command = command.Trim();
        if (command.Length == 0)
            return null;

        if (command[0] == '"')
        {
            var end = command.IndexOf('"', 1);
            return end < 0 ? (command[1..], "") : (command[1..end], command[(end + 1)..].Trim());
        }

        var exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0)
            return (command[..(exe + 4)], command[(exe + 4)..].Trim());

        var space = command.IndexOf(' ');
        return space < 0 ? (command, "") : (command[..space], command[(space + 1)..].Trim());
    }

    private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
