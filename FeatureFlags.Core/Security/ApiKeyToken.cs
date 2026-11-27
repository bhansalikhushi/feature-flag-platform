using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace FeatureFlags.Core.Security;

/// <summary>
/// Format: ffk_{organization id}_{256 random bits}. The organization id only tells the server which
/// cache to look in; it grants nothing, because the hash covers the whole string.
/// </summary>
public static class ApiKeyToken
{
    public static string Generate(Guid organizationId) =>
        $"ffk_{organizationId:N}_{Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32))}";

    // A plain fast hash is enough: unlike a password, the input is too random to guess.
    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public static bool TryGetOrganization(string? token, out Guid organizationId)
    {
        organizationId = default;
        // "ffk_" + 32 hex + "_" + 43 base64url characters. The secret may itself contain '_'.
        return token is { Length: 80 } && token.StartsWith("ffk_", StringComparison.Ordinal) && token[36] == '_'
            && Guid.TryParseExact(token.AsSpan(4, 32), "N", out organizationId);
    }
}
