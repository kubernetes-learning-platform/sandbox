using System.Text.Json;

namespace KubernetesLearning.EnvManager.Lifecycle;

public sealed class StateStore(EnvManagerSettings settings)
{
    private const string Extension = ".json";
    private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private readonly string folder = Path.Combine(settings.StateDir, "sandboxes");

    public void EnsureCreated()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(folder);
            }
            else
            {
                Directory.CreateDirectory(folder, PrivateDirectory);
                File.SetUnixFileMode(folder, PrivateDirectory);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new EnvManagerSettingsException(
                $"Couldn't create {folder}: {exception.Message} Set StateDir to a folder envmgr can write.",
                exception);
        }
    }

    public void Save(SandboxState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var path = PathFor(state.Id);
        var temporary = path + ".tmp";
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = PrivateFile;
        }

        using (var stream = new FileStream(temporary, options))
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(stream.SafeFileHandle, PrivateFile);
            }

            JsonSerializer.Serialize(stream, state, StateJsonContext.Default.SandboxState);
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, path, overwrite: true);
    }

    public void Delete(string sandboxId) => File.Delete(PathFor(sandboxId));

    public int RemoveAllExcept(IReadOnlyCollection<string> sandboxIds)
    {
        ArgumentNullException.ThrowIfNull(sandboxIds);
        var keep = sandboxIds.Select(id => id + Extension).ToHashSet(StringComparer.Ordinal);
        var removed = 0;
        foreach (var path in Directory.EnumerateFiles(folder))
        {
            if (!keep.Contains(Path.GetFileName(path)))
            {
                File.Delete(path);
                removed++;
            }
        }

        return removed;
    }

    private string PathFor(string sandboxId) =>
        SandboxIds.IsValid(sandboxId)
            ? Path.Combine(folder, sandboxId + Extension)
            : throw new ArgumentException($"'{sandboxId}' isn't a sandbox ID.", nameof(sandboxId));
}
