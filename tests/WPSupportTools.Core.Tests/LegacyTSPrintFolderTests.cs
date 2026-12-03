using WPSupportTools.Core.Modules.Printing;
using Candidate = WPSupportTools.Core.Modules.Printing.LegacyTSPrintFolder.Candidate;

namespace WPSupportTools.Core.Tests;

/// <summary>O TSPrint antigo fica em C:\&lt;pasta do UniLab&gt;\TSPrint, e o nome dessa pasta varia por unidade.</summary>
public sealed class LegacyTSPrintFolderTests
{
    [Fact]
    public void No_folder_found_means_none() => Assert.Null(LegacyTSPrintFolder.Choose([]));

    [Fact]
    public void Single_folder_with_another_name_is_used() =>
        Assert.Equal(@"C:\Unilab Sonda\TSPrint", LegacyTSPrintFolder.Choose([new(@"C:\Unilab Sonda\TSPrint", false, null)]));

    [Fact]
    public void The_one_running_now_wins()
    {
        var now = DateTime.UtcNow;
        Assert.Equal(@"C:\Unilab Web\TSPrint", LegacyTSPrintFolder.Choose(
        [
            new(@"C:\Rede_Unilab\TSPrint", false, now),
            new(@"C:\Unilab Web\TSPrint", true, now.AddDays(-30)),
        ]));
    }

    [Fact]
    public void Finds_tsprint_outside_unilab_folders_only_with_its_configuration()
    {
        var root = Path.Combine(Path.GetTempPath(), "wpst-tsprint-" + Guid.NewGuid().ToString("N"));
        try
        {
            void Make(string folder, bool exe, bool config)
            {
                Directory.CreateDirectory(Path.Combine(folder, "conf"));
                if (exe) File.WriteAllText(Path.Combine(folder, "TSPrint.exe"), "");
                if (config) File.WriteAllText(Path.Combine(folder, "conf", "print_doc_cnf.data"), "[]");
            }

            var drive = Path.Combine(root, "C");
            var programs = Path.Combine(root, "PF");
            Make(Path.Combine(drive, "Unilab Web", "TSPrint"), exe: true, config: false);    // pasta do UniLab: basta o exe
            Make(Path.Combine(drive, "Uniware", "TSPrint"), exe: true, config: true);        // outra pasta, com configuração
            Make(Path.Combine(drive, "Outro", "TSPrint"), exe: true, config: false);         // outra pasta, sem configuração
            Make(Path.Combine(programs, "Uniware TSPrint"), exe: true, config: true);         // Arquivos de Programas
            Make(Path.Combine(root, "Aberto"), exe: true, config: true);                     // o que está aberto
            Make(Path.Combine(root, "UniLabNovo"), exe: true, config: false);                // aberto, mas sem configuração

            var running = new HashSet<string>([Path.Combine(root, "Aberto"), Path.Combine(root, "UniLabNovo")], StringComparer.OrdinalIgnoreCase);
            var found = LegacyTSPrintFolder.Find(drive, [programs], running).Select(c => c.Folder).Order().ToList();

            Assert.Equal(new[]
            {
                Path.Combine(root, "Aberto"),
                Path.Combine(drive, "Unilab Web", "TSPrint"),
                Path.Combine(drive, "Uniware", "TSPrint"),
                Path.Combine(programs, "Uniware TSPrint"),
            }.Order(), found);
            Assert.Equal(Path.Combine(root, "Aberto"), LegacyTSPrintFolder.Choose(LegacyTSPrintFolder.Find(drive, [programs], running)));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Otherwise_the_most_recently_configured_then_rede_unilab()
    {
        var now = DateTime.UtcNow;
        Assert.Equal(@"C:\Unilab\TSPrint", LegacyTSPrintFolder.Choose(
        [
            new(@"C:\Rede_Unilab\TSPrint", false, now.AddDays(-10)),
            new(@"C:\Unilab\TSPrint", false, now),
        ]));
        Assert.Equal(@"C:\Rede_Unilab\TSPrint", LegacyTSPrintFolder.Choose(
        [
            new(@"C:\Unilab\TSPrint", false, null),
            new(@"C:\Rede_Unilab\TSPrint", false, null),
        ]));
    }
}
