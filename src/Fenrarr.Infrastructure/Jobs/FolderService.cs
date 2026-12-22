using Fenrarr.Core;
using Fenrarr.Infrastructure.Data;
using Fenrarr.Infrastructure.Files;
using Microsoft.EntityFrameworkCore;

namespace Fenrarr.Infrastructure.Jobs;

public sealed class FolderService(JobStore store, DataRoot dataRoot, PasswordProtector protector, ScanRequests scans)
{
    /// <returns>Null on success, otherwise the problem.</returns>
    public async Task<string?> AddAsync(WatchedFolder folder, IEnumerable<string> passwords)
    {
        foreach (var path in new[] { folder.Path, folder.OutputDirectory, folder.MoveToDirectory }.Where(p => !string.IsNullOrEmpty(p)))
        {
            if (!Path.IsPathFullyQualified(path!) || !Directory.Exists(path))
            {
                return $"'{path}' is not an existing directory.";
            }
        }

        folder.Path = DataRoot.Resolve(folder.Path);
        folder.OutputDirectory = string.IsNullOrEmpty(folder.OutputDirectory) ? null : DataRoot.Resolve(folder.OutputDirectory);
        folder.MoveToDirectory = string.IsNullOrEmpty(folder.MoveToDirectory) ? null : DataRoot.Resolve(folder.MoveToDirectory);
        folder.ProtectedPasswords = [.. passwords.Select((p, i) => new FolderPassword { Order = i, ProtectedValue = protector.Protect(p) })];

        var problem = await store.ChangeAsync(async db =>
        {
            if (FolderRules.Validate(folder, await db.Folders.AsNoTracking().ToListAsync(), dataRoot.FullPath) is { } invalid)
            {
                return invalid;
            }

            db.Folders.Add(folder);
            return null;
        });

        if (problem is null)
        {
            scans.Add(folder.Id, null);
        }

        return problem;
    }
}
