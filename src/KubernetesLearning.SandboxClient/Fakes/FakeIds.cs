using System.Security.Cryptography;
using System.Text;

namespace KubernetesLearning.SandboxClient.Fakes;

/// <summary>IDs and generated names derived from a seed, so the same seed always gives the same value.</summary>
internal static class FakeIds
{
    private const string NameAlphabet = "bcdfghjklmnpqrstvwxz2456789";
    private const byte VersionEight = 0x80;
    private const byte VariantRfc = 0x80;

    /// <summary>A UID in the form Kubernetes uses: a version 8 UUID made from the seed's SHA-256.</summary>
    public static string Uid(string seed)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        hash[6] = (byte)((hash[6] & 0x0F) | VersionEight);
        hash[8] = (byte)((hash[8] & 0x3F) | VariantRfc);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true).ToString();
    }

    /// <summary>A suffix like the ones Kubernetes adds to generated names, such as <c>7d4b9</c>.</summary>
    public static string NameSuffix(string seed, int length)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        var suffix = new char[length];
        for (var i = 0; i < length; i++)
        {
            suffix[i] = NameAlphabet[hash[i % hash.Length] % NameAlphabet.Length];
        }

        return new string(suffix);
    }
}
