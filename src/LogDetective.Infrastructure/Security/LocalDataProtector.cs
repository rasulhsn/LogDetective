using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace LogDetective.Infrastructure.Security;

/// <summary>
/// Protects small values with the key of the Windows user. The purpose is part of the protection, so a value copied to
/// another place, for example from one server's entry to another's, cannot be read there.
/// </summary>
public interface ILocalDataProtector
{
    byte[] Protect(byte[] data, string purpose);

    /// <summary>Null when the value was changed, moved, or written by somebody else.</summary>
    byte[]? Unprotect(byte[] data, string purpose);
}

[SupportedOSPlatform("windows")]
public sealed class DpapiDataProtector : ILocalDataProtector
{
    public byte[] Protect(byte[] data, string purpose) => ProtectedData.Protect(data, Encoding.UTF8.GetBytes(purpose), DataProtectionScope.CurrentUser);

    public byte[]? Unprotect(byte[] data, string purpose)
    {
        try
        {
            return ProtectedData.Unprotect(data, Encoding.UTF8.GetBytes(purpose), DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}

/// <summary>Used where Windows data protection does not exist: nothing can be stored instead of storing it unprotected.</summary>
public sealed class UnavailableDataProtector : ILocalDataProtector
{
    public byte[] Protect(byte[] data, string purpose) => throw new PlatformNotSupportedException("Protected storage requires Windows.");

    public byte[]? Unprotect(byte[] data, string purpose) => null;
}
