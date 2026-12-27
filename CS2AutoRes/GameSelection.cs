namespace CS2AutoRes;

public sealed class GameSelection(string? detectedPath, Func<string, bool> fileExists)
{
    public string? Path { get; private set; } = detectedPath;
    public bool IsAvailable => Path is not null && fileExists(Path);

    public bool Select(string path)
    {
        if (!System.IO.Path.IsPathFullyQualified(path) ||
            !string.Equals(System.IO.Path.GetFileName(path), "cs2.exe", StringComparison.OrdinalIgnoreCase) ||
            !fileExists(path))
            return false;

        Path = path;
        return true;
    }
}
