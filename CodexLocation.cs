using System.IO;

namespace SwitcherTool;

internal static class CodexLocation
{
    // One source of truth for the active profile and Codex session data.
    internal static readonly string Home = Resolve(Environment.GetEnvironmentVariable("CODEX_HOME"), App.UserFolder);

    internal static string Resolve(string? configured, string userFolder)
    {
        if (string.IsNullOrWhiteSpace(configured)) return Path.Combine(userFolder, ".codex");
        var path = Environment.ExpandEnvironmentVariables(configured.Trim().Trim('"'));
        if (path == "~") return userFolder;
        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith(@"~\", StringComparison.Ordinal))
            path = Path.Combine(userFolder, path[2..]);
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException(L.T("Укажите полный путь в CODEX_HOME."));
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }
}
