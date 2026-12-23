using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Fenrarr.Core;
using Fenrarr.Infrastructure.Data;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Fenrarr.Web.Security;

/// <summary>The single admin login: first setup, sign-in and password changes.</summary>
public sealed class AdminService(JobStore store, ILogger<AdminService> logger)
{
    public const string PasswordVariable = "FENRARR_ADMIN_PASSWORD";
    public const string ResetVariable = "FENRARR_RESET_PASSWORD";
    public const int MinPasswordLength = 10;
    public const int MaxPasswordLength = 256;

    private const string StampClaim = "fenrarr:stamp";

    private readonly PasswordHasher<AdminAccount> _hasher = new();

    /// <summary>Null when a password exists. It is only ever shown on the console, never logged.</summary>
    private string? _setupCode;

    /// <summary>The stamp that sessions must have. Null until a password exists.</summary>
    private volatile string? _stamp;

    public bool NeedsSetup => _stamp is null;

    /// <summary>Applies the environment variables and, if there is still no password, prints a setup code.</summary>
    public async Task InitialiseAsync(string? password, bool reset, TextWriter console)
    {
        var account = await store.ReadAsync(db => db.Admin.SingleOrDefaultAsync());
        _stamp = account?.SecurityStamp;

        if (reset && string.IsNullOrEmpty(password))
        {
            throw new InvalidOperationException($"{ResetVariable} needs a new password in {PasswordVariable}.");
        }

        if (!string.IsNullOrEmpty(password) && (NeedsSetup || reset))
        {
            if (Check(password) is { } problem)
            {
                throw new InvalidOperationException($"{PasswordVariable}: {problem}");
            }

            await StoreAsync(password);
            if (reset)
            {
                logger.LogWarning("The admin password was reset. Remove {Variable} now, or it is reset at every start", ResetVariable);
            }
        }

        if (NeedsSetup)
        {
            _setupCode = RandomNumberGenerator.GetString("ABCDEFGHJKMNPQRSTUVWXYZ23456789", 12);
            await console.WriteLineAsync(
                $"""

                ==============================================================
                 Fenrarr has no admin password yet.
                 Open the web page and enter this setup code: {_setupCode}
                ==============================================================

                """);
        }
    }

    /// <returns>Null when the password is acceptable.</returns>
    public static string? Check(string? password) => password?.Length switch
    {
        null or < MinPasswordLength => $"The password must have at least {MinPasswordLength} characters.",
        > MaxPasswordLength => $"The password can have at most {MaxPasswordLength} characters.",
        _ => null,
    };

    /// <summary>Sets the first password. Works once.</summary>
    /// <returns>The new session, or null when the code is wrong or setup is already done.</returns>
    public async Task<ClaimsPrincipal?> SetUpAsync(string? code, string password)
    {
        if (!IsSetupCode(code) || Check(password) is not null)
        {
            return null;
        }

        await StoreAsync(password, onlyIfNone: true);
        return await SignInAsync(password);
    }

    public bool IsSetupCode(string? code) =>
        NeedsSetup && _setupCode is not null && code is not null
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code.Trim().ToUpperInvariant()), Encoding.UTF8.GetBytes(_setupCode));

    /// <returns>The new session, or null when the password is wrong.</returns>
    public async Task<ClaimsPrincipal?> SignInAsync(string? password)
    {
        if (password is null or { Length: > MaxPasswordLength }
            || await store.ReadAsync(db => db.Admin.SingleOrDefaultAsync()) is not { } account
            || _hasher.VerifyHashedPassword(account, account.PasswordHash, password) == PasswordVerificationResult.Failed)
        {
            return null;
        }

        return new(new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, "admin"), new Claim(StampClaim, account.SecurityStamp)],
            CookieAuthenticationDefaults.AuthenticationScheme));
    }

    /// <summary>Changes the password, which ends every existing session.</summary>
    /// <returns>The new session, or null when the current password is wrong.</returns>
    public async Task<ClaimsPrincipal?> ChangePasswordAsync(string? current, string password)
    {
        if (await SignInAsync(current) is null || Check(password) is not null)
        {
            return null;
        }

        await StoreAsync(password);
        logger.LogInformation("The admin password was changed");
        return await SignInAsync(password);
    }

    public bool IsValidSession(ClaimsPrincipal? user) => _stamp is { } stamp && user?.FindFirstValue(StampClaim) == stamp;

    private async Task StoreAsync(string password, bool onlyIfNone = false)
    {
        var account = new AdminAccount { SecurityStamp = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) };
        account.PasswordHash = _hasher.HashPassword(account, password);
        _stamp = await store.ChangeAsync(async db =>
        {
            var existing = await db.Admin.SingleOrDefaultAsync();
            if (existing is null)
            {
                db.Admin.Add(account);
                return account.SecurityStamp;
            }

            if (!onlyIfNone)
            {
                (existing.PasswordHash, existing.SecurityStamp) = (account.PasswordHash, account.SecurityStamp);
            }

            return existing.SecurityStamp;
        });
        _setupCode = null;
    }
}
