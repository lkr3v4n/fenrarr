using System.Security.Cryptography;
using Fenrarr.Core;
using Fenrarr.Infrastructure;

namespace Fenrarr.Tests;

public class ExtractionTests : Workspace
{
    // The SharpCompress fixtures all hold the same three files.
    private static void AssertFixtureContent(string directory)
    {
        var files = Directory.GetFiles(directory, "*", SearchOption.AllDirectories).ToDictionary(f => Path.GetFileName(f)!);
        Assert.Equal(["test.exe", "test.jpg", "тест.txt"], files.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(100_926, files.Values.Sum(f => new FileInfo(f).Length));
        Assert.Equal(ExpectedHash, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(files["test.exe"]))));
    }

    private const string ExpectedHash = "8557928804F57ECC340B3BB38B095A3607474EC8DEB0076F316FCFE02B562106";

    [Theory]
    [InlineData("Rar5.multi.", 6)]
    [InlineData("Rar4.multi.", 7)]
    [InlineData("Rar2.multi.", 7)]
    [InlineData("Rar.multi.solid.", 6)]
    [InlineData("Rar5.rar", 1)]
    [InlineData("Rar4.rar", 1)]
    [InlineData("Rar5.solid.rar", 1)]
    public async Task Rar_extracts_and_is_verified(string prefix, int volumes)
    {
        AddSet(prefix);
        Assert.Equal(volumes, Names(In).Length);

        var report = await RunAsync();

        AssertStatus(ExtractionStatus.Success, report);
        Assert.True(report.Result.IntegrityVerified);
        AssertFixtureContent(report.Destination!);
        AssertStagingEmpty();
    }

    [Theory]
    [InlineData("Rar5.multi.", "Rar5.multi.part06.rar")]
    [InlineData("Rar5.multi.", "Rar5.multi.part03.rar")]
    [InlineData("Rar5.multi.", "Rar5.multi.part01.rar")]
    [InlineData("Rar4.multi.", "Rar4.multi.part07.rar")]
    [InlineData("Rar2.multi.", "Rar2.multi.r05")]
    [InlineData("Rar2.multi.", "Rar2.multi.r02")]
    [InlineData("Rar2.multi.", "Rar2.multi.rar")]
    [InlineData("Rar.multi.solid.", "Rar.multi.solid.part06.rar")]
    public async Task Missing_volume_is_reported_and_works_once_it_arrives(string prefix, string missing)
    {
        AddSet(prefix, except: missing);
        AssertStatus(ExtractionStatus.MissingVolume, await RunAsync());
        AssertNothingLeft();

        Add(missing);
        AssertStatus(ExtractionStatus.Success, await RunAsync());
    }

    [Theory]
    [InlineData("Rar5.multi.")]
    [InlineData("Rar4.multi.")]
    [InlineData("Rar.multi.solid.")]
    public void End_block_shows_whether_another_volume_follows(string prefix)
    {
        AddSet(prefix);
        var follows = Names(In).Select(n => RarVolumeInspector.SaysAnotherVolumeFollows(Path.Combine(In, n))).ToList();
        Assert.All(follows.SkipLast(1), Assert.True);
        Assert.False(follows[^1]);
    }

    [Theory]
    [InlineData("Rar.encrypted_filesOnly.rar", true)]
    [InlineData("Rar.encrypted_filesAndHeader.rar", true)]
    [InlineData("Rar5.encrypted_filesOnly.rar", false)]
    [InlineData("Rar5.encrypted_filesAndHeader.rar", false)]
    public async Task Encrypted_rar_tries_each_password(string fixture, bool verified)
    {
        Add(fixture);
        var report = await RunAsync(passwords: ["wrong", "also wrong", "test"]);
        AssertStatus(ExtractionStatus.Success, report);
        Assert.Equal(verified, report.Result.IntegrityVerified);
        AssertFixtureContent(report.Destination!);
    }

    [Theory]
    [InlineData("aes.zip")]
    [InlineData("zipcrypto.zip")]
    [InlineData("plain.zip")]
    public async Task Zip_extracts_and_is_verified(string fixture)
    {
        Add(fixture);
        var report = await RunAsync(passwords: ["wrong", "test"]);
        AssertStatus(ExtractionStatus.Success, report);
        Assert.True(report.Result.IntegrityVerified);
        Assert.Equal("nested", File.ReadAllText(Path.Combine(report.Destination!, "sub", "nested.txt")).Trim());
        Assert.Equal(20_000, new FileInfo(Path.Combine(report.Destination!, "large.txt")).Length);
    }

    [Theory]
    [InlineData("Rar.encrypted_filesOnly.rar")]
    [InlineData("Rar.encrypted_filesAndHeader.rar")]
    [InlineData("Rar5.encrypted_filesOnly.rar")]
    [InlineData("Rar5.encrypted_filesAndHeader.rar")]
    [InlineData("aes.zip")]
    [InlineData("zipcrypto.zip")]
    public async Task Wrong_password_fails_cleanly_and_is_never_shown(string fixture)
    {
        const string secret = "S3cret-Pa55";
        Add(fixture);
        foreach (var passwords in new string[][] { [], [secret] })
        {
            var report = await RunAsync(passwords: passwords);
            AssertStatus(ExtractionStatus.WrongPassword, report);
            Assert.DoesNotContain(secret, report.ToString());
            AssertNothingLeft();
        }
    }

    [Theory]
    [InlineData("Rar5.rar")]
    [InlineData("Rar4.rar")]
    [InlineData("Rar5.solid.rar")]
    [InlineData("plain.zip")]
    public async Task Damaged_archive_fails_cleanly_and_the_next_one_still_works(string fixture)
    {
        var bytes = File.ReadAllBytes(Fixture(fixture));
        var damaged = bytes.ToArray();
        // Inside the compressed data of the first (zip) or largest (rar) file.
        damaged[fixture.EndsWith(".zip", StringComparison.Ordinal) ? 45 : bytes.Length / 2] ^= 0xFF;

        foreach (var content in new[] { damaged, bytes[..(bytes.Length / 2)] })
        {
            AddBytes(fixture, content);
            AssertStatus(ExtractionStatus.Corrupt, await RunAsync());
            AssertNothingLeft();
        }

        AddBytes(fixture, bytes);
        AssertStatus(ExtractionStatus.Success, await RunAsync());
    }

    [Theory]
    [InlineData("Rar.malformed_512byte.rar")]
    public async Task Malformed_rar_is_corrupt(string fixture)
    {
        Add(fixture);
        AssertStatus(ExtractionStatus.Corrupt, await RunAsync());
        AssertNothingLeft();
    }

    [Fact]
    public async Task Split_zip_is_unsupported()
    {
        AddBytes("a.zip", [1]);
        AddBytes("a.z01", [1]);
        AssertStatus(ExtractionStatus.Unsupported, await RunAsync());
        AssertNothingLeft();
    }
}
