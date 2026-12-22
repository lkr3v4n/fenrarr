using Fenrarr.Core;

namespace Fenrarr.Tests;

public class VolumeGrouperTests
{
    [Theory]
    [InlineData("a.part3.rar", "a.part1.rar", "a.part2.rar")]
    [InlineData("a.part02.rar", "a.part03.rar", "a.part01.rar")]
    [InlineData("a.r01", "a.r00", "a.rar")]
    [InlineData("A.R00", "a.rar", "a.R01")]
    public void Volumes_are_one_complete_set_in_any_arrival_order(params string[] files)
    {
        foreach (var order in new[] { files, files.Reverse(), files.Skip(1).Append(files[0]) })
        {
            var set = Assert.Single(VolumeGrouper.Group(order));
            Assert.Equal(3, set.Volumes.Count);
            Assert.Empty(set.MissingVolumes);
            Assert.Null(set.UnsupportedReason);
            Assert.Matches(@"(?i)(part0?1\.rar|^a\.rar)$", set.Volumes[0]);
        }
    }

    [Theory]
    [InlineData("a.part01.rar", "a.part02.rar", "a.part03.rar")]
    [InlineData("a.part02.rar", "a.part01.rar", "a.part03.rar")]
    [InlineData("a.rar", "a.r00", "a.r01")]
    [InlineData("a.r00", "a.rar", "a.r01")]
    public void Missing_first_or_middle_volume_is_named(string missing, params string[] present) =>
        Assert.Equal([missing], Assert.Single(VolumeGrouper.Group(present)).MissingVolumes);

    [Fact]
    public void Part_numbers_sort_by_value_not_text()
    {
        var files = Enumerable.Range(1, 12).Select(i => $"a.part{i}.rar").ToList();
        var set = Assert.Single(VolumeGrouper.Group(files.OrderBy(f => f, StringComparer.Ordinal)));
        Assert.Equal(files, set.Volumes);
        Assert.Empty(set.MissingVolumes);
    }

    [Fact]
    public void Legacy_numbering_continues_from_r99_to_s00()
    {
        var files = new[] { "a.rar" }.Concat(Enumerable.Range(0, 100).Select(i => $"a.r{i:D2}")).Append("a.s00").Append("a.s01").ToList();
        var set = Assert.Single(VolumeGrouper.Group(files.AsEnumerable().Reverse()));
        Assert.Equal(files, set.Volumes);
        Assert.Empty(set.MissingVolumes);
        Assert.Equal(["a.s00"], Assert.Single(VolumeGrouper.Group(files.Where(f => f != "a.s00"))).MissingVolumes);
    }

    [Fact]
    public void Similar_names_stay_separate()
    {
        var sets = VolumeGrouper.Group(["a.rar", "a.part1.rar", "b.zip", "a.zip"]);
        Assert.Equal(4, sets.Count);
        Assert.All(sets, s => Assert.Single(s.Volumes));
    }

    [Fact]
    public void Split_zip_is_one_unsupported_set()
    {
        var set = Assert.Single(VolumeGrouper.Group(["a.zip", "a.z02", "a.z01"]));
        Assert.Equal(3, set.Volumes.Count);
        Assert.NotNull(set.UnsupportedReason);
    }

    [Fact]
    public void Two_files_for_the_same_volume_are_not_guessed_at() =>
        Assert.NotNull(Assert.Single(VolumeGrouper.Group(["a.part1.rar", "a.part01.rar"])).UnsupportedReason);

    [Theory]
    [InlineData("a.rar.part")]
    [InlineData("a.part01.rar.part")]
    [InlineData("a.zip.!qB")]
    [InlineData("a.zip.crdownload")]
    [InlineData("a.zip.TMP")]
    public void Temp_files_are_ignored(string file)
    {
        Assert.True(TempFileFilter.IsTemporary(file));
        Assert.Empty(VolumeGrouper.Group([file]));
    }

    [Theory]
    [InlineData("name.part01.rar")]
    [InlineData("name.part.rar")]
    public void Part_in_a_real_archive_name_is_not_a_temp_file(string file)
    {
        Assert.False(TempFileFilter.IsTemporary(file));
        Assert.Single(VolumeGrouper.Group([file]));
    }

    [Theory]
    [InlineData("show.s01")]
    [InlineData("readme.txt")]
    [InlineData(".rar")]
    public void Unrelated_files_are_ignored(string file) => Assert.Empty(VolumeGrouper.Group([file]));
}
