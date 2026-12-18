using System.Formats.Tar;
using System.Text;

namespace KubernetesLearning.EnvManager.Providers.Sysbox;

public static class SandboxFiles
{
    private const int Root = 0;
    private const int Learner = 1000;
    private const int Harness = 1001;

    private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode Readable = Private | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const UnixFileMode Folder = Readable | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    public static byte[] ForNode(string clusterToken, SshKeyPair learner, SshKeyPair harness)
    {
        ArgumentNullException.ThrowIfNull(learner);
        ArgumentNullException.ThrowIfNull(harness);
        return Pack(
            new UstarTarEntry(TarEntryType.Directory, "etc/kubelab/") { Mode = Folder },
            new UstarTarEntry(TarEntryType.Directory, "etc/kubelab/ssh/") { Mode = Folder },
            File("etc/kubelab/cluster-token", $"{clusterToken}\n", Root, Private),
            File("etc/kubelab/ssh/learner", learner.PublicKey, Root, Readable),
            File("etc/kubelab/ssh/harness", harness.PublicKey, Root, Readable));
    }

    public static byte[] ForWorkstation(string harnessUrl, SandboxSpec spec, SshKeyPair learner, SshKeyPair harness)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(learner);
        ArgumentNullException.ThrowIfNull(harness);
        var settings = $"Harness__Url={harnessUrl}\nHarness__SandboxId={spec.Id}\nHarness__Token={spec.Token}\n";
        return Pack(
            File("etc/kubernetes-learning/harness.env", settings, Harness, Private),
            File("etc/kubelab/ssh/id_learner", learner.PrivateKey, Learner, Private),
            File("etc/kubelab/ssh/id_harness", harness.PrivateKey, Harness, Private));
    }

    private static UstarTarEntry File(string path, string content, int owner, UnixFileMode mode) =>
        new(TarEntryType.RegularFile, path)
        {
            Uid = owner,
            Gid = owner,
            Mode = mode,
            DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content)),
        };

    private static byte[] Pack(params ReadOnlySpan<UstarTarEntry> entries)
    {
        using var archive = new MemoryStream();
        using (var writer = new TarWriter(archive, TarEntryFormat.Ustar, leaveOpen: true))
        {
            foreach (var entry in entries)
            {
                writer.WriteEntry(entry);
            }
        }

        return archive.ToArray();
    }
}
