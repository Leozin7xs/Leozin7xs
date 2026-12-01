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
