using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace Fenrarr.Infrastructure.Files;

public sealed class PasswordProtector(IDataProtectionProvider provider)
{
    private readonly IDataProtector _protector = provider.CreateProtector("Fenrarr.ArchivePasswords.v1");

    public string Protect(string password) => _protector.Protect(password);

    /// <summary>Null when the key is gone, for example after /config/keys was deleted.</summary>
    public string? TryUnprotect(string value)
    {
        try
        {
            return _protector.Unprotect(value);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
