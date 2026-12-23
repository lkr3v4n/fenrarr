using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Fenrarr.Core;
using Fenrarr.Infrastructure;
using Fenrarr.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Fenrarr.Tests;

/// <summary>Runs the real service as its own process, with the real clock.</summary>
public class ServiceProcessTests : Workspace
{
    private readonly FenrarrOptions _options = new();
    private readonly StringBuilder _output = new();
    private Process? _service;

    public ServiceProcessTests() => _options.ConfigPath = Path.Combine(Root, "config");

    public override void Dispose()
    {
        Kill();
        SqliteConnection.ClearAllPools();
        base.Dispose();
    }

    private void Start(bool useWatcher, string rescan)
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "Fenrarr.Web.dll")])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Root,
        };
        foreach (var (key, value) in new Dictionary<string, string>
        {
            ["ASPNETCORE_URLS"] = "http://127.0.0.1:0",
            ["Fenrarr__ConfigPath"] = _options.ConfigPath,
            ["Fenrarr__DataPath"] = Root,
            ["UMASK"] = "027",
            ["FENRARR_ADMIN_PASSWORD"] = "", // Unraid passes empty variables.
            ["FENRARR_RESET_PASSWORD"] = "",
            ["Fenrarr__UseWatcher"] = useWatcher.ToString(),
            ["Fenrarr__Settings__StabilityPeriod"] = "00:00:01",
            ["Fenrarr__Settings__RescanInterval"] = rescan,
            ["Fenrarr__Settings__FreeSpaceReserveBytes"] = "0",
            ["Fenrarr__Folders__0__Path"] = In,
            ["Fenrarr__Folders__0__OutputLocation"] = "ChosenDirectory",
            ["Fenrarr__Folders__0__OutputDirectory"] = Out,
            ["Fenrarr__Folders__0__Passwords__0"] = "Unique-Secret-2",
            ["Fenrarr__Folders__0__Passwords__1"] = "test",
        })
        {
            start.Environment[key] = value;
        }

        _service = Process.Start(start)!;
        _service.OutputDataReceived += (_, e) => Append(e.Data);
        _service.ErrorDataReceived += (_, e) => Append(e.Data);
        _service.BeginOutputReadLine();
        _service.BeginErrorReadLine();
    }

    private void Append(string? line)
    {
        lock (_output)
        {
            _output.AppendLine(line);
        }
    }

    private void Kill()
    {
        if (_service is null)
        {
            return;
        }

        _service.Kill(entireProcessTree: true);
        _service.WaitForExit();
        _service.Dispose();
        _service = null;
    }

    private async Task<T> QueryAsync<T>(Func<FenrarrDbContext, Task<T>> query)
    {
        var builder = new DbContextOptionsBuilder<FenrarrDbContext>();
        builder.UseFenrarrDatabase(_options);
        await using var db = new FenrarrDbContext(builder.Options);
        return await query(db);
    }

    private async Task WaitForAsync(Func<Task<bool>> condition)
    {
        var limit = Stopwatch.StartNew();
        while (limit.Elapsed < TimeSpan.FromSeconds(60))
        {
            if (File.Exists(_options.DatabasePath))
            {
                try
                {
                    if (await condition())
                    {
                        return;
                    }
                }
                catch (SqliteException)
                {
                    // The tables are still being created.
                }
            }

            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        lock (_output)
        {
            Assert.Fail($"Timed out. Service output:\n{_output}");
        }
    }

    private Task WaitForBaselineAsync() => WaitForAsync(() => QueryAsync(db => db.Folders.AnyAsync(f => f.BaselineTaken)));

    private Task WaitForStateAsync(JobState state) => WaitForAsync(() => QueryAsync(db => db.Jobs.AnyAsync(j => j.State == state)));

    [Fact]
    public async Task Killed_during_extraction_and_started_again()
    {
        const int size = 400 * 1024 * 1024;
        var content = new byte[size];
        new Random(1).NextBytes(content);
        var prepared = Path.Combine(Root, "big.zip");
        using (var zip = ZipFile.Open(prepared, ZipArchiveMode.Create))
        {
            using var entry = zip.CreateEntry("big.bin", CompressionLevel.NoCompression).Open();
            entry.Write(content);
        }

        Start(useWatcher: true, rescan: "01:00:00");
        await WaitForBaselineAsync();
        File.Move(prepared, Path.Combine(In, "big.zip"));

        var staging = Path.Combine(Out, EntryPathValidator.StagingFolderName);
        await WaitForAsync(() => Task.FromResult(
            Directory.Exists(staging) && Directory.EnumerateFiles(staging, "big.bin", SearchOption.AllDirectories).Any(f => new FileInfo(f).Length > 0)));
        Kill();

        // The kill really was in the middle.
        Assert.Equal(JobState.Extracting, await QueryAsync(db => db.Jobs.Select(j => j.State).SingleAsync()));
        Assert.Equal([EntryPathValidator.StagingFolderName], Names(Out));

        Start(useWatcher: true, rescan: "01:00:00");
        await WaitForStateAsync(JobState.Completed);
        await WaitForAsync(() => Task.FromResult(!Directory.Exists(staging)));
        Assert.Equal(["big"], Names(Out));
        using var result = File.OpenRead(Path.Combine(Out, "big", "big.bin"));
        Assert.Equal(SHA256.HashData(content), await SHA256.HashDataAsync(result, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true, "01:00:00")] // Only an event can find it in time.
    [InlineData(false, "00:00:02")] // No events, as on an Unraid share that was written to directly.
    public async Task Archive_is_found_by_events_or_by_the_rescan_alone(bool useWatcher, string rescan)
    {
        Start(useWatcher, rescan);
        await WaitForBaselineAsync();
        await Task.Delay(1500, TestContext.Current.CancellationToken); // Past the scan that starts with the watcher.

        var folder = Directory.CreateDirectory(Path.Combine(In, "new")).FullName;
        File.Copy(Fixture("aes.zip"), Path.Combine(folder, "aes.zip"));
        await WaitForStateAsync(JobState.Completed);
        Assert.Equal(["aes"], Names(Out).Except([EntryPathValidator.StagingFolderName]));

        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode ownerOnly = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            Assert.Equal(ownerOnly | UnixFileMode.GroupRead | UnixFileMode.GroupExecute, File.GetUnixFileMode(Path.Combine(Out, "aes")));
            Assert.Equal(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead, File.GetUnixFileMode(Path.Combine(Out, "aes", "small.txt")));
            Assert.Equal(ownerOnly, File.GetUnixFileMode(_options.KeysPath));
        }

        Kill();
        lock (_output)
        {
            Assert.DoesNotContain("Unique-Secret-2", _output.ToString());
        }

        var logs = Directory.GetFiles(_options.LogsPath);
        Assert.NotEmpty(logs);
        Assert.All(logs, l => Assert.DoesNotContain("Unique-Secret-2", File.ReadAllText(l)));
    }

    [Fact]
    public async Task Bad_configuration_ends_with_a_plain_message()
    {
        _options.ConfigPath = Path.Combine(In, "file");
        File.WriteAllText(_options.ConfigPath, "not a folder");
        Start(useWatcher: false, rescan: "01:00:00");
        await _service!.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, _service.ExitCode);
        lock (_output)
        {
            Assert.Contains("Fenrarr cannot start.", _output.ToString());
            Assert.DoesNotContain("   at ", _output.ToString());
        }
    }

    [Fact]
    public async Task Health_endpoint_reveals_nothing()
    {
        Start(useWatcher: false, rescan: "01:00:00");
        var address = "";
        await WaitForAsync(() =>
        {
            lock (_output)
            {
                address = System.Text.RegularExpressions.Regex.Match(_output.ToString(), @"http://127\.0\.0\.1:[1-9]\d*").Value;
            }

            return Task.FromResult(address.Length > 0);
        });
        using var client = new HttpClient();
        Assert.Equal("Healthy", await client.GetStringAsync(address + "/health", TestContext.Current.CancellationToken));
    }
}
