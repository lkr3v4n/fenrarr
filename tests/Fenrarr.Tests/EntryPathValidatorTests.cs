using Fenrarr.Core;

namespace Fenrarr.Tests;

public class EntryPathValidatorTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "fenrarr-root");

    [Theory]
    [InlineData("../evil")]
    [InlineData("a/../../evil")]
    [InlineData("a/../b")]
    [InlineData("..\\evil")]
    [InlineData("a\\..\\..\\evil")]
    [InlineData("/etc/passwd")]
    [InlineData("\\\\server\\share")]
    [InlineData("C:\\evil")]
    [InlineData("c:evil")]
    [InlineData("a\0b")]
    [InlineData(".fenrarr-staging/x")]
    [InlineData("")]
    [InlineData(null)]
    public void Unsafe_names_are_rejected(string? name)
    {
        Assert.False(EntryPathValidator.TryResolve(Root, name, out _, out var error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("a/b.txt", "a", "b.txt")]
    [InlineData("a\\b.txt", "a", "b.txt")]
    [InlineData("./a//b.txt", "a", "b.txt")]
    [InlineData("a..b/..c", "a..b", "..c")]
    public void Ordinary_names_are_normalised(string name, params string[] expected)
    {
        Assert.True(EntryPathValidator.TryResolve(Root, name, out var path, out _));
        Assert.Equal(Path.Combine(expected), path);
    }

    [Fact]
    public void Overlong_names_are_rejected() =>
        Assert.False(EntryPathValidator.TryResolve(Root, new string('é', 128), out _, out _));
}
