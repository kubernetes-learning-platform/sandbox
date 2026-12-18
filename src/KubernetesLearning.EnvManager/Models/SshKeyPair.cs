using System.Buffers.Binary;
using System.Security.Cryptography;

namespace KubernetesLearning.EnvManager.Providers.Sysbox;

public sealed record SshKeyPair(string PrivateKey, string PublicKey)
{
    private const string KeyType = "ecdsa-sha2-nistp256";
    private const string CurveName = "nistp256";

    public static SshKeyPair Create(string comment)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var point = key.ExportParameters(includePrivateParameters: false).Q;
        byte[] blob =
        [
            .. Field(System.Text.Encoding.ASCII.GetBytes(KeyType)),
            .. Field(System.Text.Encoding.ASCII.GetBytes(CurveName)),
            .. Field([4, .. point.X!, .. point.Y!]),
        ];
        return new SshKeyPair(
            key.ExportECPrivateKeyPem() + "\n",
            $"{KeyType} {Convert.ToBase64String(blob)} {comment}\n");
    }

    public override string ToString() => $"SshKeyPair {{ PublicKey = {PublicKey.TrimEnd()} }}";

    private static byte[] Field(ReadOnlySpan<byte> value)
    {
        var field = new byte[sizeof(int) + value.Length];
        BinaryPrimitives.WriteInt32BigEndian(field, value.Length);
        value.CopyTo(field.AsSpan(sizeof(int)));
        return field;
    }
}
