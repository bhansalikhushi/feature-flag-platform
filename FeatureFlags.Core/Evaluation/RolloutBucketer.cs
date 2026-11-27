using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace FeatureFlags.Core.Evaluation;

/// <summary>Assigns each (flag, user) pair a fixed bucket from 0 to 99.</summary>
public static class RolloutBucketer
{
    /// <summary>
    /// SHA-256 of "flagKey:userId", first 4 bytes as a big-endian integer, mod 100.
    /// Changing this reshuffles every live rollout.
    /// </summary>
    public static int Bucket(string flagKey, string userId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{flagKey}:{userId}"));
        return (int)(BinaryPrimitives.ReadUInt32BigEndian(hash) % 100);
    }
}
