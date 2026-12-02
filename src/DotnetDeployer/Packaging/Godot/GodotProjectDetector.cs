namespace DotnetDeployer.Packaging.Godot;

/// <summary>
/// Detects Godot project files (<c>project.godot</c>).
/// </summary>
public static class GodotProjectDetector
{
    private static readonly HashSet<string> IgnoredDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", ".godot", "node_modules", "android", "build", "artifacts"
    };

    public static bool IsGodotProject(string? projectPath)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
        {
            return false;
        }

        var fileName = Path.GetFileName(projectPath);
        return string.Equals(fileName, "project.godot", StringComparison.OrdinalIgnoreCase)
               || string.Equals(Path.GetExtension(projectPath), ".godot", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<string> FindProjects(string rootDirectory)
    {
        var found = new List<string>();
        var pending = new Stack<string>();
        pending.Push(rootDirectory);

        while (pending.Count > 0)
        {
            var directory = pending.Pop();

            var projectFile = Path.Combine(directory, "project.godot");
            if (File.Exists(projectFile))
            {
                found.Add(projectFile);
            }

            foreach (var child in SafeEnumerateDirectories(directory))
            {
                if (!IgnoredDirectories.Contains(Path.GetFileName(child)))
                {
                    pending.Push(child);
                }
            }
        }

        found.Sort(StringComparer.Ordinal);
        return found;
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string directory)
    {
        try
        {
            return Directory.EnumerateDirectories(directory).ToList();
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }
}
