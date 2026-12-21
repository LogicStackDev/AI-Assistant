using System.Security.Cryptography;
using System.Text;
using SystemControlPanel.Domain.Abstractions;

namespace SystemControlPanel.Infrastructure.Persistence;

/// <summary>Шифрование данных истории средствами Windows DPAPI в области текущего пользователя.</summary>
public sealed class DpapiDataProtector : IDataProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("SystemControlPanel.History.v1");

    /// <inheritdoc />
    public byte[] Protect(byte[] plainBytes)
    {
        ArgumentNullException.ThrowIfNull(plainBytes);
        return ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
    }

    /// <inheritdoc />
    public byte[] Unprotect(byte[] protectedBytes)
    {
        ArgumentNullException.ThrowIfNull(protectedBytes);
        return ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
    }
}
