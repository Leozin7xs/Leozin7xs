using System.Diagnostics;
using WPSupportTools.Core.Modules.Technician;

namespace WPSupportTools.Core.Tests;

public sealed class DiskMapTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wpst-map-" + Guid.NewGuid().ToString("N"));

    public DiskMapTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        var link = Path.Combine(_root, "link");
        if (Directory.Exists(link))
            Directory.Delete(link);   // só o atalho
        Directory.Delete(_root, recursive: true);
    }

    private void Add(string relative, int size)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
    }

    private Task<DiskScanResult> ScanAsync() => new DiskScanner { SmallFile = 100 }.ScanAsync(_root, CancellationToken.None);

    [Fact]
    public async Task Sums_the_folders_and_sorts_from_the_largest()
    {
        Add(@"pequena\a.bin", 200);
        Add(@"grande\b.bin", 500);
        Add(@"grande\dentro\c.bin", 700);

        var root = (await ScanAsync()).Root;

        Assert.Equal(1400, root.Size);
        Assert.Equal(3, root.Files);
        Assert.Equal(["grande", "pequena"], root.Children.Select(c => c.Name));
        Assert.Equal(1200, root.Children[0].Size);
        Assert.Equal(Path.Combine(_root, "grande", "dentro", "c.bin"), root.Children[0].Children[0].Children[0].FullPath);
    }

    [Fact]
    public async Task Small_files_are_added_up_and_never_listed_as_a_file()
    {
        Add("a.txt", 30);
        Add("b.txt", 40);
        Add("grande.bin", 500);

        var result = await ScanAsync();

        var group = Assert.Single(result.Root.Children, c => c.IsGroup);
        Assert.Equal("Outros arquivos (2)", group.Name);
        Assert.Equal(70, group.Size);
        Assert.Equal(_root, group.FullPath);
        Assert.Equal(["grande.bin"], result.LargestFiles.Select(f => f.Name));
    }

    [Fact]
    public async Task Hidden_files_count()
    {
        Add("oculto.bin", 500);
        File.SetAttributes(Path.Combine(_root, "oculto.bin"), FileAttributes.Hidden | FileAttributes.System);
        Assert.Equal(500, (await ScanAsync()).Root.Size);
    }

    [Fact]
    public async Task Folder_links_are_not_counted_twice()
    {
        Add(@"real\a.bin", 500);
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe",
                   $"/c mklink /J \"{Path.Combine(_root, "link")}\" \"{Path.Combine(_root, "real")}\"")
               { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true }))
            mklink!.WaitForExit();
        Assert.True(Directory.Exists(Path.Combine(_root, "link")));

        Assert.Equal(500, (await ScanAsync()).Root.Size);
    }

    [Theory]
    [InlineData(0xA0000003u, true)]    // junção
    [InlineData(0xA000000Cu, true)]    // atalho simbólico
    [InlineData(0x9000001Au, false)]   // OneDrive
    [InlineData(0x9000601Au, false)]   // OneDrive
    public void Onedrive_folders_are_not_links(uint tag, bool link) => Assert.Equal(link, FolderLinks.PointsElsewhere(tag));

    [Fact]
    public async Task Every_folder_equals_the_sum_of_what_it_shows()
    {
        for (var i = 0; i < 20; i++)
            Add($@"p{i % 4}\s{i % 3}\f{i}.bin", 60 + i * 37);

        var root = (await ScanAsync()).Root;
        Check(root);

        static void Check(DiskEntry folder)
        {
            if (folder.Children.Count > 0)
                Assert.Equal(folder.Size, folder.Children.Sum(c => c.Size));
            foreach (var child in folder.Children)
                Check(child);
        }
    }

    [Fact]
    public async Task Missing_folder_is_counted_as_unreadable_and_does_not_crash()
    {
        var result = await new DiskScanner().ScanAsync(Path.Combine(_root, "nao-existe"), CancellationToken.None);
        Assert.Equal(1, result.Unreadable);
        Assert.Equal(0, result.Root.Size);
    }

    [Fact]
    public async Task Can_be_cancelled()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DiskScanner().ScanAsync(_root, cancel.Token));
    }

    // ---------------- Desenho do mapa ----------------

    private static DiskEntry Folder(params long[] sizes)
    {
        var root = new DiskEntry(@"X:\", null, true, sizes.Sum(), rootPath: @"X:\");
        root.Children = sizes.Select((s, i) => new DiskEntry($"f{i}", root, false, s, 1)).ToList();
        return root;
    }

    [Theory]
    [InlineData(600, 400)]
    [InlineData(200, 900)]
    public void Block_area_is_proportional_to_the_size_and_fills_everything(double width, double height)
    {
        var folder = Folder(600, 300, 200, 100, 50, 25, 10, 1);
        var blocks = Treemap.Squarify(folder.Children, new TileRect(0, 0, width, height)).ToList();

        Assert.Equal(8, blocks.Count);
        foreach (var (entry, r) in blocks)
        {
            Assert.Equal(entry.Size / (double)folder.Size * width * height, r.Width * r.Height, 3);
            Assert.InRange(r.X, -0.001, width);
            Assert.InRange(r.X + r.Width, 0, width + 0.001);
            Assert.InRange(r.Y + r.Height, 0, height + 0.001);
        }
    }

    [Fact]
    public void Blocks_never_overlap()
    {
        var tiles = Treemap.Layout(Folder(900, 500, 400, 300, 120, 80, 33, 7), 500, 320, levels: 1);
        for (var a = 0; a < tiles.Count; a++)
            for (var b = a + 1; b < tiles.Count; b++)
            {
                var (r, s) = (tiles[a].Rect, tiles[b].Rect);
                var overlap = r.X < s.X + s.Width && s.X < r.X + r.Width && r.Y < s.Y + s.Height && s.Y < r.Y + r.Height;
                Assert.False(overlap, $"{tiles[a].Entry.Name} e {tiles[b].Entry.Name}");
            }
    }

    [Fact]
    public void Inner_blocks_stay_inside_their_folder()
    {
        var root = new DiskEntry(@"X:\", null, true, 1000, rootPath: @"X:\");
        var sub = new DiskEntry("sub", root, true, 900);
        sub.Children = [new DiskEntry("a", sub, false, 600, 1), new DiskEntry("b", sub, false, 300, 1)];
        root.Children = [sub, new DiskEntry("c", root, false, 100, 1)];

        var tiles = Treemap.Layout(root, 600, 400);

        var outer = tiles.Single(t => t.Entry == sub);
        Assert.True(outer.HasContent);
        foreach (var inner in tiles.Where(t => t.Depth == 1))
        {
            Assert.True(inner.Rect.X >= outer.Rect.X && inner.Rect.Y >= outer.Rect.Y + Treemap.HeaderHeight);
            Assert.True(inner.Rect.X + inner.Rect.Width <= outer.Rect.X + outer.Rect.Width + 0.001);
            Assert.True(inner.Rect.Y + inner.Rect.Height <= outer.Rect.Y + outer.Rect.Height + 0.001);
        }
        Assert.Equal(2, tiles.Count(t => t.Depth == 1));
    }

    [Fact]
    public void Empty_folder_and_no_space_draw_nothing()
    {
        Assert.Empty(Treemap.Layout(Folder(), 500, 300));
        Assert.Empty(Treemap.Layout(Folder(10, 0), 0, 0));
        Assert.Single(Treemap.Layout(Folder(10, 0), 100, 100));
    }

    [Theory]
    [InlineData(500, "1 KB")]
    [InlineData(5L * 1024 * 1024, "5 MB")]
    [InlineData(1536L * 1024 * 1024, "1,5 GB")]
    [InlineData(240L * 1024 * 1024 * 1024, "240 GB")]
    public void Sizes_are_written_for_people(long bytes, string expected) => Assert.Equal(expected, ByteSize.Text(bytes));
}
