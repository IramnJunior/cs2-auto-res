using System.Security;
using Microsoft.Win32;

namespace CS2AutoRes;

public static class SteamGameDetector
{
    private const string GamePath = @"steamapps\common\Counter-Strike Global Offensive\game\bin\win64\cs2.exe";

    public static string? Detect(string? steamPath, Func<string, bool> fileExists, Func<string, string> readAllText)
    {
        if (string.IsNullOrWhiteSpace(steamPath) || !Path.IsPathFullyQualified(steamPath))
            return null;

        var game = Path.Combine(steamPath, GamePath);
        if (fileExists(game)) return game;

        try
        {
            var root = new VdfReader(readAllText(Path.Combine(steamPath, @"steamapps\libraryfolders.vdf"))).Read();
            var folders = root.FirstOrDefault(pair => pair.Key.Equals("libraryfolders", StringComparison.OrdinalIgnoreCase)).Value as List<KeyValuePair<string, object>>;
            if (folders is null) return null;

            foreach (var folder in folders)
            {
                if (!int.TryParse(folder.Key, out _)) continue;
                var path = folder.Value as string ?? (folder.Value as List<KeyValuePair<string, object>>)?
                    .FirstOrDefault(pair => pair.Key.Equals("path", StringComparison.OrdinalIgnoreCase)).Value as string;
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) continue;
                game = Path.Combine(path, GamePath);
                if (fileExists(game)) return game;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            // An unavailable library list must not prevent manual selection.
        }
        return null;
    }

    public static string? DetectInstalledGame()
    {
        foreach (var (hive, view, name) in new[]
        {
            (RegistryHive.CurrentUser, RegistryView.Default, "SteamPath"),
            (RegistryHive.LocalMachine, RegistryView.Registry32, "InstallPath"),
            (RegistryHive.LocalMachine, RegistryView.Registry64, "InstallPath")
        })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var key = root.OpenSubKey(@"Software\Valve\Steam");
                var path = key?.GetValue(name) as string;
                var game = Detect(path, File.Exists, File.ReadAllText);
                if (game is not null) return game;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            {
                // Another registry view or manual selection may still work.
            }
        }
        return null;
    }

    private sealed class VdfReader(string text)
    {
        private int position;

        public List<KeyValuePair<string, object>> Read()
        {
            var result = ReadObject(false);
            SkipWhitespace();
            if (position != text.Length) throw new InvalidDataException("Invalid VDF");
            return result;
        }

        private List<KeyValuePair<string, object>> ReadObject(bool nested)
        {
            var entries = new List<KeyValuePair<string, object>>();
            while (true)
            {
                SkipWhitespace();
                if (position == text.Length)
                {
                    if (nested) throw new InvalidDataException("Unclosed VDF object");
                    return entries;
                }
                if (text[position] == '}')
                {
                    if (!nested) throw new InvalidDataException("Unexpected VDF closing brace");
                    position++;
                    return entries;
                }
                var key = ReadString();
                SkipWhitespace();
                object value;
                if (position < text.Length && text[position] == '{')
                {
                    position++;
                    value = ReadObject(true);
                }
                else value = ReadString();
                entries.Add(new(key, value));
            }
        }

        private string ReadString()
        {
            SkipWhitespace();
            if (position == text.Length || text[position++] != '"') throw new InvalidDataException("Expected VDF string");
            var result = new System.Text.StringBuilder();
            while (position < text.Length)
            {
                var c = text[position++];
                if (c == '"') return result.ToString();
                if (c == '\\' && position < text.Length && (text[position] == '\\' || text[position] == '"'))
                    c = text[position++];
                result.Append(c);
            }
            throw new InvalidDataException("Unclosed VDF string");
        }

        private void SkipWhitespace()
        {
            while (position < text.Length)
            {
                if (char.IsWhiteSpace(text[position])) { position++; continue; }
                if (text[position] == '/' && position + 1 < text.Length && text[position + 1] == '/')
                {
                    position += 2;
                    while (position < text.Length && text[position] != '\n') position++;
                    continue;
                }
                break;
            }
        }
    }
}
