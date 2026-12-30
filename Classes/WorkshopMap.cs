using System.Text.RegularExpressions;

namespace MapChooser;

internal sealed record WorkshopMap(string Id, string Code, string Title)
{
    internal const string Unknown = "unavailable";

    internal static bool ValidId(string? id) =>
        id is { Length: > 0 and <= 20 } && id.All(char.IsAsciiDigit) &&
        ulong.TryParse(id, out var number) && number > 0;

    // Read only the two quoted fields in the addon's Valve KeyValues file.
    private static readonly Regex Field = new(
        """^\s*"(title|source_folder)"\s+"((?:[^"\\]|\\.)*)"\s*""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static WorkshopMap? Read(string directory)
    {
        try
        {
            var file = new FileInfo(Path.Combine(directory, "publish_data.txt"));
            if (!file.Exists || file.Length > 65536)
                return null;

            string title = "", code = "";
            foreach (var line in File.ReadLines(file.FullName))
            {
                var match = Field.Match(line);
                if (!match.Success) continue;
                var value = match.Groups[2].Value.Replace("\\\"", "\"").Replace("\\\\", "\\").Trim();
                if (value.Length == 0 || value.Any(char.IsControl)) continue;
                if (match.Groups[1].Value.Equals("title", StringComparison.OrdinalIgnoreCase))
                    title = value;
                else
                    code = value;
            }
            return new(Path.GetFileName(directory), code, title.Length == 0 ? Unknown : title);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static WorkshopMap Find(string gameDirectory, bool windows, string map, string? id)
    {
        var root = Path.Combine(gameDirectory, "bin", windows ? "win64" : "linuxsteamrt64",
            "steamapps", "workshop", "content", "730");
        if (ValidId(id))
        {
            var data = Read(Path.Combine(root, id!));
            return new(id!, string.IsNullOrEmpty(data?.Code) ? map : data.Code, data?.Title ?? Unknown);
        }

        var unknown = new WorkshopMap(Unknown, map, Unknown);
        WorkshopMap? found = null;
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(root))
            {
                if (!ValidId(Path.GetFileName(directory))) continue;
                var data = Read(directory);
                if (data == null || !map.Equals(data.Code, StringComparison.OrdinalIgnoreCase)) continue;
                if (found != null) return unknown;
                found = data;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return unknown;
        }
        return found ?? unknown;
    }
}
