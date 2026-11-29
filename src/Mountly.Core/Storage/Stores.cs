using Mountly.Core.Images;

namespace Mountly.Core.Storage;

public sealed record CatalogImport(IReadOnlyList<CatalogEntry> Images, int Imported, int SkippedFiles);

public sealed class SettingsStore
{
    public AppSettings Current { get; private set; } = JsonFile.Load(AppPaths.SettingsFile, StorageJson.Default.AppSettings, () => new AppSettings());

    public void Save() => JsonFile.Save(AppPaths.SettingsFile, Current, StorageJson.Default.AppSettings);

    public void Reload() => Current = JsonFile.Load(AppPaths.SettingsFile, StorageJson.Default.AppSettings, () => new AppSettings());
}

/// <summary>The virtual drives (slots) the user created.</summary>
public sealed class SlotStore
{
    public IReadOnlyList<DriveSlot> Load() => JsonFile.Load(AppPaths.SlotsFile, StorageJson.Default.SlotsData, () => new SlotsData()).Slots;

    public IReadOnlyList<DriveSlot> Update(Action<List<DriveSlot>> change) =>
        JsonFile.Update(AppPaths.SlotsFile, StorageJson.Default.SlotsData, () => new SlotsData(), data => change(data.Slots)).Slots;
}

/// <summary>Persistent library images, plus recently used and pinned images.</summary>
public sealed class CatalogStore
{
    public const int MaxRecent = 50;

    public IReadOnlyList<CatalogEntry> Load() =>
        Sort(JsonFile.Load(AppPaths.CatalogFile, StorageJson.Default.CatalogData, () => new CatalogData()).Images);

    public IReadOnlyList<CatalogEntry> Touch(string path) => Update(images =>
    {
        var full = Path.GetFullPath(path);
        var entry = images.FirstOrDefault(e => string.Equals(e.Path, full, StringComparison.OrdinalIgnoreCase));
        if (entry is null)
        {
            entry = new CatalogEntry { Path = full };
            images.Add(entry);
        }

        entry.Format = ImageFormats.Detect(full);
        entry.SizeBytes = File.Exists(full) ? new FileInfo(full).Length : entry.SizeBytes;
        entry.LastUsedUtc = DateTime.UtcNow;

        // Keep pinned images and the most recent others.
        var drop = images.Where(e => !e.Pinned && !e.InLibrary).OrderByDescending(e => e.LastUsedUtc).Skip(MaxRecent).ToList();
        foreach (var old in drop) images.Remove(old);
    });

    /// <summary>Adds explicitly chosen files without treating an import as a mount.</summary>
    public IReadOnlyList<CatalogEntry> Add(IEnumerable<string> paths)
    {
        var files = paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => (Path: path, Format: ImageFormats.Detect(path), Size: new FileInfo(path).Length)).ToList();
        if (files.Any(f => f.Format == ImageFormat.Unknown)) throw new ArgumentException("Choose supported disc or disk images.", nameof(paths));
        return AddFiles(files);
    }

    /// <summary>Reads metadata off the UI thread and imports a folder's contents with a single atomic update.</summary>
    public CatalogImport Import(IEnumerable<string> paths, CancellationToken cancel = default)
    {
        var files = new List<(string Path, ImageFormat Format, long Size)>();
        var skipped = 0;
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancel.ThrowIfCancellationRequested();
            try
            {
                var full = Path.GetFullPath(path);
                var format = ImageFormats.Detect(full);
                if (format == ImageFormat.Unknown) { skipped++; continue; }
                files.Add((full, format, new FileInfo(full).Length));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
        }
        cancel.ThrowIfCancellationRequested();
        return new CatalogImport(AddFiles(files), files.Count, skipped);
    }

    private IReadOnlyList<CatalogEntry> AddFiles(IReadOnlyList<(string Path, ImageFormat Format, long Size)> files) =>
        Update(images =>
        {
            var byPath = images.ToDictionary(e => e.Path, StringComparer.OrdinalIgnoreCase);
            foreach (var file in files)
            {
                if (!byPath.TryGetValue(file.Path, out var entry))
                {
                    entry = new CatalogEntry { Path = file.Path };
                    images.Add(entry);
                    byPath.Add(file.Path, entry);
                }
                entry.InLibrary = true;
                entry.Format = file.Format;
                entry.SizeBytes = file.Size;
            }
        });

    /// <summary>Repairs a moved image's path while keeping its pin, library membership and history.</summary>
    public IReadOnlyList<CatalogEntry> Relocate(string oldPath, string newPath)
    {
        var full = Path.GetFullPath(newPath);
        var format = ImageFormats.Detect(full);
        if (format == ImageFormat.Unknown) throw new ArgumentException("Choose a supported disc or disk image.", nameof(newPath));
        var size = new FileInfo(full).Length;
        return Update(images =>
        {
            var entry = images.FirstOrDefault(e => string.Equals(e.Path, oldPath, StringComparison.OrdinalIgnoreCase));
            if (entry is null) return;
            var duplicate = images.FirstOrDefault(e => !ReferenceEquals(e, entry) && string.Equals(e.Path, full, StringComparison.OrdinalIgnoreCase));
            if (duplicate is not null)
            {
                entry.Pinned |= duplicate.Pinned;
                entry.InLibrary |= duplicate.InLibrary;
                if (duplicate.LastUsedUtc > entry.LastUsedUtc) entry.LastUsedUtc = duplicate.LastUsedUtc;
                images.Remove(duplicate);
            }
            entry.Path = full;
            entry.Format = format;
            entry.SizeBytes = size;
        });
    }

    public IReadOnlyList<CatalogEntry> Remove(string path) =>
        Update(images => images.RemoveAll(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)));

    public IReadOnlyList<CatalogEntry> SetPinned(string path, bool pinned) => Update(images =>
    {
        foreach (var e in images.Where(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase))) e.Pinned = pinned;
    });

    private IReadOnlyList<CatalogEntry> Update(Action<List<CatalogEntry>> change) =>
        Sort(JsonFile.Update(AppPaths.CatalogFile, StorageJson.Default.CatalogData, () => new CatalogData(), d => change(d.Images)).Images);

    private static List<CatalogEntry> Sort(List<CatalogEntry> images) =>
        images.OrderByDescending(e => e.Pinned).ThenByDescending(e => e.LastUsedUtc).ToList();
}
