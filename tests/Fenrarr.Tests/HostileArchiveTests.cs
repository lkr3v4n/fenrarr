using System.Buffers.Binary;
using System.IO.Compression;
using Fenrarr.Core;

namespace Fenrarr.Tests;

public class HostileArchiveTests : Workspace
{
    private const string FixtureEntry = "exe/test.exe";

    private async Task AssertRejected(ExtractionStatus expected, ExtractionLimits? limits = null, Func<string, long>? freeSpace = null)
    {
        AssertStatus(expected, await RunAsync(limits, freeSpace: freeSpace));
        AssertNothingLeft();
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("../../evil.txt")]
    [InlineData("ok/../../../evil.txt")]
    [InlineData("..\\evil.txt")]
    [InlineData("/tmp/fenrarr-evil.txt")]
    [InlineData("C:\\fenrarr-evil.txt")]
    public async Task Zip_path_escape_is_rejected(string name)
    {
        AddZip("a.zip", zip =>
        {
            AddEntry(zip, "good.txt");
            AddEntry(zip, name);
        });
        await AssertRejected(ExtractionStatus.UnsafeEntry);
        Assert.False(File.Exists("/tmp/fenrarr-evil.txt"));
    }

    [Theory]
    [InlineData("Rar5.rar", "../../ev.exe")]
    [InlineData("Rar5.rar", "/tmp/evil.ex")]
    [InlineData("Rar5.solid.rar", "../../ev.exe")]
    [InlineData("Rar4.rar", "../../ev.exe")]
    [InlineData("Rar4.rar", "..\\..\\ev.exe")]
    public async Task Rar_path_escape_is_rejected(string fixture, string name)
    {
        AddBytes("a.rar", RarPatcher.RenameEntry(File.ReadAllBytes(Fixture(fixture)), FixtureEntry, name));
        await AssertRejected(ExtractionStatus.UnsafeEntry);
    }

    [Theory]
    [InlineData("Rar5.rar")]
    [InlineData("Rar4.rar")]
    public async Task Patched_rar_with_a_harmless_name_still_extracts(string fixture)
    {
        // Shows that the rejections above come from the name and not from the patching.
        AddBytes("a.rar", RarPatcher.RenameEntry(File.ReadAllBytes(Fixture(fixture)), FixtureEntry, "exe/okay.exe"));
        AssertStatus(ExtractionStatus.Success, await RunAsync());
    }

    [Theory]
    [InlineData(0xA1FF)] // symlink
    [InlineData(0x11FF)] // named pipe
    [InlineData(0x61FF)] // block device
    public async Task Zip_links_and_special_files_are_rejected(int mode)
    {
        AddZip("a.zip", zip =>
        {
            AddEntry(zip, "link", "/etc/passwd").ExternalAttributes = mode << 16;
            AddEntry(zip, "good.txt");
        });
        await AssertRejected(ExtractionStatus.UnsafeEntry);
    }

    [Theory]
    [InlineData("symlink.rar")]
    [InlineData("hardlink.rar")]
    public async Task Rar_link_is_rejected(string fixture)
    {
        Add(fixture);
        await AssertRejected(ExtractionStatus.UnsafeEntry);
    }

    [Fact]
    public async Task Rar4_unix_symlink_is_rejected()
    {
        AddBytes("a.rar", RarPatcher.MakeRar4Symlink(File.ReadAllBytes(Fixture("Rar4.rar"))));
        await AssertRejected(ExtractionStatus.UnsafeEntry);
    }

    [Fact]
    public async Task Duplicate_zip_entries_are_rejected()
    {
        AddZip("a.zip", zip =>
        {
            AddEntry(zip, "a.txt");
            AddEntry(zip, "./a.txt");
        });
        await AssertRejected(ExtractionStatus.UnsafeEntry);
    }

    [Fact]
    public async Task Duplicate_rar_entries_are_rejected()
    {
        AddBytes("a.rar", RarPatcher.RenameEntry(File.ReadAllBytes(Fixture("Rar5.rar")), "exe/test.exe", "jpg/test.jpg"));
        await AssertRejected(ExtractionStatus.UnsafeEntry);
    }

    [Fact]
    public async Task File_used_as_a_directory_fails_cleanly()
    {
        AddZip("a.zip", zip =>
        {
            AddEntry(zip, "a");
            AddEntry(zip, "a/b");
        });
        await AssertRejected(ExtractionStatus.IoError);
    }

    [Fact]
    public async Task Total_size_limit_applies()
    {
        AddZip("a.zip", zip => AddEntry(zip, "a", new string('x', 5000)));
        await AssertRejected(ExtractionStatus.LimitExceeded, TestLimits with { MaxTotalBytes = 4999 });
        AssertStatus(ExtractionStatus.Success, await RunAsync(TestLimits with { MaxTotalBytes = 5000 }));
    }

    [Fact]
    public async Task Entry_count_limit_applies()
    {
        AddZip("a.zip", zip => Enumerable.Range(0, 5).ToList().ForEach(i => AddEntry(zip, $"{i}")));
        await AssertRejected(ExtractionStatus.LimitExceeded, TestLimits with { MaxEntries = 4 });
        AssertStatus(ExtractionStatus.Success, await RunAsync(TestLimits with { MaxEntries = 5 }));
    }

    [Fact]
    public async Task Expansion_limit_applies_above_its_threshold()
    {
        AddZip("a.zip", zip => AddEntry(zip, "bomb", new string('x', 4_000_000)));
        await AssertRejected(ExtractionStatus.LimitExceeded, TestLimits with { ExpansionRatioThresholdBytes = 1_000_000 });
        AssertStatus(ExtractionStatus.Success, await RunAsync());
    }

    [Fact]
    public async Task Rar_limits_apply()
    {
        Add("Rar5.rar");
        await AssertRejected(ExtractionStatus.LimitExceeded, TestLimits with { MaxTotalBytes = 100_925 });
        await AssertRejected(ExtractionStatus.LimitExceeded, TestLimits with { MaxEntries = 2 });
        await AssertRejected(ExtractionStatus.LimitExceeded, TestLimits with { MaxExpansionRatio = 1, ExpansionRatioThresholdBytes = 0 });
    }

    [Fact]
    public async Task Free_space_reserve_is_kept_before_and_during_extraction()
    {
        AddZip("a.zip", zip => AddEntry(zip, "a", new string('x', 4_000_000)));
        var limits = TestLimits with { FreeSpaceReserveBytes = 1_000_000 };

        await AssertRejected(ExtractionStatus.LimitExceeded, limits, _ => 1_000_000);

        long free = 3_000_000;
        await AssertRejected(ExtractionStatus.LimitExceeded, limits, _ => free -= 500_000);
        Assert.True(free < 2_500_000, "Free space was only checked once.");
    }

    [Theory]
    [InlineData(10u)]
    [InlineData(1_000_000u)]
    public async Task Zip_that_lies_about_its_size_is_rejected(uint claimed)
    {
        AddZip("a.zip", zip => AddEntry(zip, "a", new string('x', 5000)));
        var path = Path.Combine(In, "a.zip");
        var bytes = File.ReadAllBytes(path);

        // Uncompressed size: offset 22 in the local header and 24 in the central directory.
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(22), claimed);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(bytes.AsSpan().IndexOf("PK\x01\x02"u8) + 24), claimed);
        File.WriteAllBytes(path, bytes);

        await AssertRejected(ExtractionStatus.Corrupt);
    }

    [Theory]
    // 72-byte archives from advisory GHSA-xmfm-xg76-qx62 that ask for a 256 MiB and a 1 GiB dictionary.
    [InlineData("526172211a070100b28180510c01050800070101c496868000c63c6d612a02030b8080000480e00220c809b1cf8059000c6578652f746573742e6578650a03020058a2ce32ffc101")]
    [InlineData("526172211a070100b28180510c01050800070101c4968680000fd7ea442a02030b8080000480e00220c809b1cf8069000c6578652f746573742e6578650a03020058a2ce32ffc101")]
    public async Task Rar_with_a_huge_dictionary_and_no_data_is_rejected(string hex)
    {
        AddBytes("a.rar", Convert.FromHexString(hex));
        await AssertRejected(ExtractionStatus.Corrupt);
    }

    [Fact]
    public async Task Rar_with_a_large_but_usual_dictionary_extracts()
    {
        const int megabytes256 = 11;
        AddBytes("a.rar", RarPatcher.SetRar5Dictionary(File.ReadAllBytes(Fixture("Rar5.rar")), megabytes256));
        AssertStatus(ExtractionStatus.Success, await RunAsync());
    }

    [Theory]
    [InlineData(14)] // 2 GiB
    [InlineData(15)] // 4 GiB
    public async Task Rar_with_an_oversized_dictionary_is_unsupported(int power)
    {
        AddBytes("a.rar", RarPatcher.SetRar5Dictionary(File.ReadAllBytes(Fixture("Rar5.rar")), power));
        await AssertRejected(ExtractionStatus.Unsupported);
    }
}
