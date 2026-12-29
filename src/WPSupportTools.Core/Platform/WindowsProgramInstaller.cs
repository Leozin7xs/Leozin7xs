using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using WPSupportTools.Core.Modules.Technician;

namespace WPSupportTools.Core.Platform;

/// <summary>
/// Baixa cada programa do site do fabricante e confere o SHA-256 do catálogo da Microsoft; se não der, tenta o winget.
/// O RustDesk, que não está no catálogo, vem do site oficial no GitHub (SHA-256 informado pelo GitHub e assinatura
/// digital válida). Precisa de administrador.
/// </summary>
public sealed class WindowsProgramInstaller(RustDeskServer? rustDesk) : IProgramInstaller
{
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(20);
    private const string RustDeskLatest = "https://api.github.com/repos/rustdesk/rustdesk/releases/latest";
    private const long MaxRustDeskSize = 200L * 1024 * 1024;

    // Códigos do winget (github.com/microsoft/winget-cli, returnCodes.md).
    private const int WingetAlreadyInstalled = unchecked((int)0x8A150061);
    private const int WingetNoUpgrade = unchecked((int)0x8A15002B);
    private const int WingetRebootToFinish = unchecked((int)0x8A15010A);

    public Task<IReadOnlyList<string>> InstalledNamesAsync(CancellationToken cancellationToken) => Task.Run(() =>
    {
        var names = new List<string>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var list = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            foreach (var keyName in list?.GetSubKeyNames() ?? [])
            {
                using var key = list!.OpenSubKey(keyName);
                if (key?.GetValue("DisplayName") is string name && !string.IsNullOrWhiteSpace(name))
                    names.Add(name.Trim());
            }
        }
        names.AddRange(PerUserNames());
        return (IReadOnlyList<string>)names;
    }, cancellationToken);

    /// <summary>
    /// Instalados só para um usuário (de quem está com a sessão aberta), apenas dos programas em que isso conta. Só o nome
    /// é lido: qualquer usuário grava ali, então nada dali é executado.
    /// </summary>
    private static List<string> PerUserNames()
    {
        var known = SetupCatalog.Programs.Where(p => p.PerUserToo).ToList();
        var names = new List<string>();
        foreach (var user in Registry.Users.GetSubKeyNames())
        {
            try
            {
                using var list = Registry.Users.OpenSubKey($@"{user}\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                foreach (var keyName in list?.GetSubKeyNames() ?? [])
                {
                    using var key = list!.OpenSubKey(keyName);
                    if (key?.GetValue("DisplayName") is string name && known.Any(p => SetupCatalog.InstalledNameOf(p, [name.Trim()]) is not null))
                        names.Add(name.Trim());
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // Perfil que não dá para ler: vale o que está instalado para o computador.
            }
        }
        return names;
    }

    public Task<string?> InstallAsync(SetupProgram program, CancellationToken cancellationToken) => program.Source switch
    {
        ProgramSource.RustDeskRelease => InstallRustDeskAsync(cancellationToken),
        ProgramSource.ConvertSite => InstallConvertTouchAsync(program, cancellationToken),
        ProgramSource.MicrosoftOffice => InstallOfficeAsync(program, cancellationToken),
        _ => FirstThatWorksAsync(() => InstallFromOfficialSiteAsync(program, cancellationToken),
            () => InstallWithWingetAsync(program.Id, cancellationToken), cancellationToken),
    };

    internal static async Task<string?> FirstThatWorksAsync(
        Func<Task<string?>> officialSite, Func<Task<string?>> winget, CancellationToken cancellationToken)
    {
        string reason;
        try
        {
            return await officialSite();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            reason = ex.Message;
        }
        try
        {
            return await winget();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException($"pelo site oficial: {reason}; pelo winget: {ex.Message}", ex);
        }
    }

    // ---- Site oficial ----

    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromMinutes(40);   // o Acrobat passa de 500 MB
    private const long MaxDownloadSize = 2L * 1024 * 1024 * 1024;

    internal async Task<string?> InstallFromOfficialSiteAsync(SetupProgram program, CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };   // no download, vale só até começar a chegar
        http.DefaultRequestHeaders.UserAgent.ParseAdd("WPSupportTools");
        var version = OfficialInstaller.NewestVersion(await http.GetStringAsync(OfficialInstaller.VersionsUrl(program.Id), cancellationToken))
            ?? throw new InvalidOperationException("o catálogo não informou a versão");
        var installer = OfficialInstaller.Read(await http.GetStringAsync(OfficialInstaller.ManifestUrl(program.Id, version), cancellationToken))
            ?? throw new InvalidOperationException("o catálogo não informou um instalador que sirva para este PC");

        // Pasta nova que só administradores podem alterar: ninguém troca o arquivo entre conferir e executar.
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp", "wpst-" + Guid.NewGuid().ToString("N"));
        ProtectedFolder.Create(folder);
        try
        {
            var file = Path.Combine(folder, installer.IsMsi ? "instalador.msi" : "instalador.exe");
            var sha256 = await DownloadAsync(http, installer.Url, file, cancellationToken);
            if (!sha256.Equals(installer.Sha256, StringComparison.OrdinalIgnoreCase) &&
                (program.Publisher is null || !Authenticode.IsTrusted(file) || Authenticode.SignerOf(file) != program.Publisher))
                throw new InvalidOperationException("o arquivo baixado não confere com o publicado pelo fabricante");

            var exit = installer.IsMsi
                ? (await RunAsync(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), ["/i", file, "/qn", "/norestart"], InstallTimeout, cancellationToken)).Exit
                : (await RunAsync(new ProcessStartInfo(file, installer.Arguments), InstallTimeout, cancellationToken)).Exit;
            if (exit is not (0 or 3010 or 1641))
                throw new InvalidOperationException($"o instalador terminou com o código {exit}");

            // Alguns instaladores (AnyDesk) saem antes de o programa aparecer na lista do Windows.
            for (var attempt = 0; attempt < 10 && SetupCatalog.InstalledNameOf(program, await InstalledNamesAsync(cancellationToken)) is null; attempt++)
                await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
            return exit == 0 ? null : "Reinicie o PC para terminar.";
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* sobra temporária */ }
        }
    }

    /// <summary>Baixa direto para o disco e devolve o SHA-256 do que chegou.</summary>
    private static async Task<string> DownloadAsync(HttpClient http, string url, string file, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(DownloadTimeout);
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(limit.Token);
            await using var target = File.Create(file);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[128 * 1024];
            long total = 0;
            for (int read; (read = await source.ReadAsync(buffer, limit.Token)) > 0;)
            {
                if ((total += read) > MaxDownloadSize)
                    throw new InvalidOperationException("o arquivo é maior do que o esperado");
                hash.AppendData(buffer, 0, read);
                await target.WriteAsync(buffer.AsMemory(0, read), limit.Token);
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new System.TimeoutException("o download demorou demais. Confira a internet e tente de novo");
        }
    }

    // ---- Convert Touch ----

    private async Task<string?> InstallConvertTouchAsync(SetupProgram program, CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) WPSupportTools");
        var url = ConvertTouchInstaller.NewestMsi(await http.GetStringAsync(ConvertTouchInstaller.Page, cancellationToken))
            ?? throw new InvalidOperationException("o site da Convert não mostrou o instalador para Windows");

        return await InProtectedFolderAsync(async folder =>
        {
            var file = Path.Combine(folder, "convert-touch.msi");
            await DownloadAsync(http, url, file, cancellationToken);
            if (!Authenticode.IsTrusted(file) || Authenticode.SignerOf(file) != program.Publisher)
                throw new InvalidOperationException("o instalador baixado não tem a assinatura digital da Convert");

            // O padrão deste .msi é instalar só para o usuário, que aqui seria o administrador: instala para o computador.
            var (exit, _) = await RunAsync(Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
                ["/i", file, "/qn", "/norestart", "ALLUSERS=1", "MSIINSTALLPERUSER="], InstallTimeout, cancellationToken);
            if (exit is not (0 or 3010 or 1641))
                throw new InvalidOperationException($"o instalador terminou com o código {exit}");
            return exit == 0 ? null : "Reinicie o PC para terminar.";
        });
    }

    // ---- Office ----

    private static readonly TimeSpan OfficeTimeout = TimeSpan.FromMinutes(90);   // baixa cerca de 3 GB

    private async Task<string?> InstallOfficeAsync(SetupProgram program, CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("WPSupportTools");
        return await InProtectedFolderAsync(async folder =>
        {
            var file = Path.Combine(folder, "setup.exe");
            await DownloadAsync(http, OfficeSetup.Url, file, cancellationToken);
            if (!Authenticode.IsTrusted(file) || Authenticode.SignerOf(file) != program.Publisher)
                throw new InvalidOperationException("o instalador baixado não tem a assinatura digital da Microsoft");
            var configuration = Path.Combine(folder, "office.xml");
            await File.WriteAllTextAsync(configuration, OfficeSetup.Configuration, cancellationToken);

            var (exit, _) = await RunAsync(file, ["/configure", configuration], OfficeTimeout, cancellationToken);
            if (exit is not (0 or 3010))
                throw new InvalidOperationException($"o instalador do Office terminou com o código {exit}. Confira a internet e o espaço no disco");
            return "Abra o Word e ative com a licença da WP.";
        });
    }

    /// <summary>Pasta nova que só administradores podem alterar: ninguém troca o arquivo entre conferir e executar.</summary>
    private static async Task<string?> InProtectedFolderAsync(Func<string, Task<string?>> install)
    {
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp", "wpst-" + Guid.NewGuid().ToString("N"));
        ProtectedFolder.Create(folder);
        try
        {
            return await install(folder);
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* sobra temporária */ }
        }
    }

    // ---- winget ----

    private static async Task<string?> InstallWithWingetAsync(string id, CancellationToken cancellationToken)
    {
        var winget = await FindWingetAsync(cancellationToken)
            ?? throw new InvalidOperationException("este Windows não tem");
        var (exit, output) = await RunAsync(winget,
            ["install", "--id", id, "--exact", "--source", "winget", "--scope", "machine", "--silent",
             "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity"],
            InstallTimeout, cancellationToken);
        return exit switch
        {
            0 or WingetAlreadyInstalled or WingetNoUpgrade => null,
            WingetRebootToFinish => "Reinicie o PC para terminar.",
            _ => throw new InvalidOperationException($"{LastLine(output)} (winget, código 0x{exit:X8})"),
        };
    }

    /// <summary>
    /// O winget.exe da pasta protegida do Windows (Program Files\WindowsApps). O atalho de %LOCALAPPDATA% não serve: o
    /// usuário comum pode trocar aquele arquivo e esta janela, que é de administrador, executaria o que estivesse lá.
    /// </summary>
    internal static async Task<string?> FindWingetAsync(CancellationToken cancellationToken)
    {
        var (_, output) = await RunAsync(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile", "-NonInteractive", "-Command",
             "$p = try { Get-AppxPackage -AllUsers -Name Microsoft.DesktopAppInstaller -ErrorAction Stop } catch { Get-AppxPackage -Name Microsoft.DesktopAppInstaller }; $p | Sort-Object { [version]$_.Version } -Descending | Select-Object -First 1 -ExpandProperty InstallLocation"],
            TimeSpan.FromMinutes(1), cancellationToken);
        var folder = output.Trim();
        var protectedRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps") + Path.DirectorySeparatorChar;
        if (!folder.StartsWith(protectedRoot, StringComparison.OrdinalIgnoreCase))
            return null;
        var winget = Path.Combine(folder, "winget.exe");
        return File.Exists(winget) ? winget : null;
    }

    // ---- RustDesk ----

    private async Task<string?> InstallRustDeskAsync(CancellationToken cancellationToken)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("WPSupportTools");
        var release = ReadRustDeskRelease(await http.GetStringAsync(RustDeskLatest, cancellationToken))
            ?? throw new InvalidOperationException("o site do RustDesk não informou o instalador desta vez");

        // Pasta nova que só administradores podem alterar: ninguém troca o arquivo entre conferir e executar.
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp", "wpst-" + Guid.NewGuid().ToString("N"));
        ProtectedFolder.Create(folder);
        try
        {
            var bytes = await http.GetByteArrayAsync(release.Url, cancellationToken);
            if (bytes.LongLength != release.Size || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("o instalador baixado não confere com o publicado pelo RustDesk");
            var file = Path.Combine(folder, "rustdesk.msi");
            await File.WriteAllBytesAsync(file, bytes, cancellationToken);
            if (!Authenticode.IsTrusted(file))
                throw new InvalidOperationException("o instalador do RustDesk está sem assinatura digital válida");

            var (exit, _) = await RunAsync(Path.Combine(Environment.SystemDirectory, "msiexec.exe"),
                ["/i", file, "/qn", "/norestart"], InstallTimeout, cancellationToken);
            if (exit is not (0 or 3010 or 1641))
                throw new InvalidOperationException($"o instalador terminou com o código {exit}");
        }
        finally
        {
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* sobra temporária */ }
        }

        // O servidor da WP entra em seguida, por FinishSetupAsync.
        return rustDesk is null ? "Falta configurar o servidor: esta versão do app saiu sem os dados dele." : null;
    }

    private const string RustDeskService = "RustDesk";
    private static string RustDeskExe =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "RustDesk", "rustdesk.exe");

    public async Task<string?> PendingSetupAsync(SetupProgram program, CancellationToken cancellationToken)
    {
        if (program.Source != ProgramSource.RustDeskRelease || rustDesk is null)
            return null;
        // Com o serviço parado o RustDesk responde pelo perfil de quem perguntou, e não pelo que o PC usa de verdade.
        var ready = File.Exists(RustDeskExe) && IsRustDeskServiceRunning() && await HasServerAsync(rustDesk, cancellationToken);
        return ready ? null : "Instalado, mas falta o servidor da WP";
    }

    /// <summary>Grava o servidor da WP pelo próprio RustDesk ("--config"), o mesmo que colar na tela dele.</summary>
    public async Task<string> FinishSetupAsync(SetupProgram program, CancellationToken cancellationToken)
    {
        if (program.Source != ProgramSource.RustDeskRelease || rustDesk is null)
            return "";
        if (!File.Exists(RustDeskExe))
            throw new InvalidOperationException("o RustDesk não está na pasta padrão (Arquivos de Programas)");

        // Logo depois de instalar, o serviço dele leva alguns segundos para aceitar a configuração.
        for (var attempt = 0; attempt < 6; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(TimeSpan.FromSeconds(4), cancellationToken);
            if (!StartRustDeskService())
                continue;
            await RunAsync(RustDeskExe, ["--config", rustDesk.ToConfigText()], TimeSpan.FromSeconds(30), cancellationToken);
            if (await HasServerAsync(rustDesk, cancellationToken))
                return "Servidor da WP configurado.";
        }
        throw new InvalidOperationException(IsRustDeskServiceRunning()
            ? "o RustDesk não aceitou o servidor da WP"
            : "o serviço do RustDesk não está rodando");
    }

    private static async Task<bool> HasServerAsync(RustDeskServer server, CancellationToken cancellationToken)
    {
        foreach (var (option, expected) in new[]
                 {
                     ("custom-rendezvous-server", server.Host), ("key", server.Key),
                     ("relay-server", server.Relay), ("api-server", server.Api),
                 })
        {
            var (_, output) = await RunAsync(RustDeskExe, ["--option", option], TimeSpan.FromSeconds(30), cancellationToken);
            if (!IsOptionValue(output, expected))
                return false;
        }
        return true;
    }

    /// <summary>A resposta de "--option" é o valor numa linha só (vazia quando a opção não existe).</summary>
    internal static bool IsOptionValue(string output, string expected) =>
        string.Equals(output.Trim(), expected.Trim(), StringComparison.Ordinal);

    private static bool IsRustDeskServiceRunning()
    {
        try
        {
            using var service = new ServiceController(RustDeskService);
            return service.Status == ServiceControllerStatus.Running;
        }
        catch (InvalidOperationException)
        {
            return false;   // não existe: o RustDesk foi só aberto, e não instalado
        }
    }

    private static bool StartRustDeskService()
    {
        try
        {
            using var service = new ServiceController(RustDeskService);
            if (service.Status == ServiceControllerStatus.Stopped)
                service.Start();
            service.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(15));
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ServiceProcess.TimeoutException)
        {
            return false;
        }
    }

    internal sealed record RustDeskRelease(string Url, string Sha256, long Size);

    /// <summary>Instalador x64 (.msi) na resposta do GitHub. Null se faltar o arquivo, o SHA-256 ou vier de outro endereço.</summary>
    internal static RustDeskRelease? ReadRustDeskRelease(string json)
    {
        using var document = JsonDocument.Parse(json);
        foreach (var asset in document.RootElement.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString() ?? "";
            if (!name.StartsWith("rustdesk-", StringComparison.Ordinal) || !name.EndsWith("-x86_64.msi", StringComparison.Ordinal))
                continue;
            var url = asset.GetProperty("browser_download_url").GetString() ?? "";
            var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() ?? "" : "";
            var size = asset.GetProperty("size").GetInt64();
            if (url.StartsWith("https://github.com/rustdesk/rustdesk/releases/download/", StringComparison.Ordinal) &&
                digest.StartsWith("sha256:", StringComparison.Ordinal) && digest.Length == 71 && size is > 0 and <= MaxRustDeskSize)
                return new RustDeskRelease(url, digest[7..], size);
        }
        return null;
    }

    // ---- Execução ----

    private static string LastLine(string output) =>
        output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 3 && l.Any(char.IsLetter)) ?? "a instalação falhou";

    private static Task<(int Exit, string Output)> RunAsync(
        string file, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken) =>
        RunAsync(new ProcessStartInfo(file, arguments), timeout, cancellationToken);

    private static async Task<(int Exit, string Output)> RunAsync(
        ProcessStartInfo start, TimeSpan timeout, CancellationToken cancellationToken)
    {
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        start.StandardOutputEncoding = Encoding.UTF8;
        start.WorkingDirectory = Environment.SystemDirectory;

        using var process = Process.Start(start) ?? throw new InvalidOperationException("o instalador não abriu");
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        _ = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { /* já tinha saído */ }
            cancellationToken.ThrowIfCancellationRequested();
            throw new System.TimeoutException($"passou de {timeout.TotalMinutes:0} minuto(s) sem terminar");
        }

        // Um filho que continue aberto (ex.: o programa instalado) segura a saída: não espera por ele.
        await Task.WhenAny(output, Task.Delay(TimeSpan.FromSeconds(3), CancellationToken.None));
        return (process.ExitCode, output.IsCompletedSuccessfully ? output.Result : "");
    }
}

/// <summary>Pasta que só administradores e o sistema podem ler ou alterar.</summary>
internal static class ProtectedFolder
{
    public static void Create(string path)
    {
        var security = new System.Security.AccessControl.DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var who in new[] { System.Security.Principal.WellKnownSidType.BuiltinAdministratorsSid, System.Security.Principal.WellKnownSidType.LocalSystemSid })
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                new System.Security.Principal.SecurityIdentifier(who, null), System.Security.AccessControl.FileSystemRights.FullControl,
                System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
        System.IO.FileSystemAclExtensions.Create(new DirectoryInfo(path), security);
    }
}

/// <summary>Assinatura digital conferida pelo próprio Windows (WinVerifyTrust), sem janela.</summary>
internal static class Authenticode
{
    private static readonly Guid GenericVerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    /// <summary>Nome do fabricante na assinatura; null se o arquivo não for assinado. Use junto com <see cref="IsTrusted"/>.</summary>
    public static string? SignerOf(string path)
    {
        try
        {
#pragma warning disable SYSLIB0057   // não há substituto para ler o certificado de quem assinou um .exe/.msi
            using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            return certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    public static bool IsTrusted(string path)
    {
        var file = new FileInfoNative { Size = (uint)Marshal.SizeOf<FileInfoNative>(), Path = path };
        var filePointer = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfoNative>());
        try
        {
            Marshal.StructureToPtr(file, filePointer, false);
            var data = new TrustData
            {
                Size = (uint)Marshal.SizeOf<TrustData>(),
                UiChoice = 2,        // WTD_UI_NONE
                UnionChoice = 1,     // WTD_CHOICE_FILE
                File = filePointer,
                StateAction = 0,     // WTD_STATEACTION_IGNORE
            };
            return WinVerifyTrust(new IntPtr(-1), GenericVerifyV2, ref data) == 0;
        }
        finally
        {
            Marshal.DestroyStructure<FileInfoNative>(filePointer);
            Marshal.FreeHGlobal(filePointer);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfoNative
    {
        public uint Size;
        [MarshalAs(UnmanagedType.LPWStr)] public string Path;
        public IntPtr Handle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public IntPtr PolicyCallback, SipClient;
        public uint UiChoice, RevocationChecks, UnionChoice;
        public IntPtr File;
        public uint StateAction;
        public IntPtr StateData, UrlReference;
        public uint ProviderFlags, UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr window, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref TrustData data);
}
