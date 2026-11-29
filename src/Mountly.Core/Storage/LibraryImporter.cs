using Mountly.Core.Images;

namespace Mountly.Core.Storage;

public sealed record LibraryScan(IReadOnlyList<string> Paths, IReadOnlyList<string> SkippedFolders);

/// <summary>Discovers supported files without following links or junctions outside the chosen tree.</summary>
public static class LibraryImporter
{
    public static LibraryScan Scan(string folder, bool recursive, CancellationToken cancel = default)
    {
        var paths = new List<string>();
        var skipped = new List<string>();
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(folder));
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        while (pending.TryPop(out var current))
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                foreach (var path in Directory.EnumerateFiles(current, "*", options))
                {
                    cancel.ThrowIfCancellationRequested();
                    if (ImageFormats.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)) paths.Add(path);
                }
                if (recursive)
                    foreach (var child in Directory.EnumerateDirectories(current, "*", options)) pending.Push(child);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                skipped.Add(current);
            }
        }
        return new LibraryScan(paths.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList(), skipped);
    }
}
