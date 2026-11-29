using Mountly.Core.Images;
using Mountly.Core.Storage;

namespace Mountly.Tests;

[Collection(nameof(SharedAppData))]
public sealed class LibraryTests : IDisposable
{
    private readonly string? _previousRoot = AppPaths.OverrideRoot;
    private static readonly CancellationToken Cancel = TestContext.Current.CancellationToken;

    public LibraryTests() => AppPaths.OverrideRoot = TestImages.NewDirectory();
    public void Dispose() => AppPaths.OverrideRoot = _previousRoot;

    [Fact]
    public void Explicit_imports_survive_history_trimming_and_do_not_change_mount_history()
    {
        var store = new CatalogStore();
        var folder = TestImages.NewDirectory();
        var library = Path.Combine(folder, "library.iso");
        File.WriteAllText(library, "image");
        store.Add([library, library]);
        Assert.Equal(default, store.Load().Single(e => e.Path == library).LastUsedUtc);
        store.Touch(library);
        var used = store.Load().Single(e => e.Path == library).LastUsedUtc;
        store.Add([library]);
        for (var i = 0; i < CatalogStore.MaxRecent + 5; i++) store.Touch(Path.Combine(folder, $"recent-{i}.iso"));

        var entry = new CatalogStore().Load().Single(e => e.Path == library);
        Assert.True(entry.InLibrary);
        Assert.Equal(used, entry.LastUsedUtc);
    }

    [Fact]
    public void Old_catalogs_load_without_migration_and_keep_pins()
    {
        File.WriteAllText(AppPaths.CatalogFile, """
            {"images":[{"path":"C:/old.iso","format":"Iso","sizeBytes":12,"lastUsedUtc":"2026-01-01T00:00:00Z","pinned":true}]}
            """);
        var entry = Assert.Single(new CatalogStore().Load());
        Assert.True(entry.Pinned);
        Assert.False(entry.InLibrary);
        Assert.Equal(12, entry.SizeBytes);
    }

    [Fact]
    public void Relocating_merges_existing_entries_without_losing_membership_or_history()
    {
        var store = new CatalogStore();
        var folder = TestImages.NewDirectory();
        var oldPath = Path.Combine(folder, "old.iso");
        var newPath = Path.Combine(folder, "new.vhdx");
        File.WriteAllText(oldPath, "old");
        File.WriteAllText(newPath, "replacement");
        store.Add([oldPath]);
        store.SetPinned(oldPath, true);
        store.Touch(newPath);
        var used = store.Load().Single(e => e.Path == newPath).LastUsedUtc;
        File.Delete(oldPath);

        var entries = store.Relocate(oldPath, newPath);
        Assert.DoesNotContain(entries, e => e.Path == oldPath);
        var relocated = entries.Single(e => e.Path == newPath);
        Assert.True(relocated.Pinned);
        Assert.True(relocated.InLibrary);
        Assert.Equal(used, relocated.LastUsedUtc);
        Assert.Equal(ImageFormat.Vhdx, relocated.Format);
        Assert.Equal(11, relocated.SizeBytes);
    }

    [Fact]
    public void Folder_scans_filter_extensions_and_respect_recursion_and_cancellation()
    {
        var folder = TestImages.NewDirectory();
        var subfolder = Directory.CreateDirectory(Path.Combine(folder, "nested")).FullName;
        var iso = Path.Combine(folder, "disc.ISO");
        var vhd = Path.Combine(subfolder, "disk.vhd");
        File.WriteAllText(iso, "a");
        File.WriteAllText(vhd, "b");
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "ignore");

        Assert.Equal([iso], LibraryImporter.Scan(folder, false, Cancel).Paths);
        Assert.Equal(2, LibraryImporter.Scan(folder, true, Cancel).Paths.Count);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => LibraryImporter.Scan(folder, true, cancel.Token));
    }

    [Fact]
    public void Import_skips_disappeared_files_and_commits_other_files()
    {
        var folder = TestImages.NewDirectory();
        var existing = Path.Combine(folder, "existing.iso");
        File.WriteAllText(existing, "ok");
        var result = new CatalogStore().Import([existing, existing, Path.Combine(folder, "missing.iso")], Cancel);
        Assert.Equal(1, result.Imported);
        Assert.Equal(1, result.SkippedFiles);
        Assert.True(result.Images.Single(e => e.Path == existing).InLibrary);
    }

    [Fact]
    public void Cancelling_an_import_does_not_change_the_saved_catalog()
    {
        var store = new CatalogStore();
        var folder = TestImages.NewDirectory();
        var existing = Path.Combine(folder, "existing.iso");
        var incoming = Path.Combine(folder, "incoming.iso");
        File.WriteAllText(existing, "saved");
        File.WriteAllText(incoming, "new");
        store.Add([existing]);
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();

        Assert.Throws<OperationCanceledException>(() => store.Import([incoming], cancel.Token));

        Assert.Equal(existing, Assert.Single(store.Load()).Path);
    }

    [Fact]
    public void An_unavailable_folder_is_reported_in_the_scan_summary()
    {
        var missing = Path.Combine(TestImages.NewDirectory(), "removed");
        var scan = LibraryImporter.Scan(missing, true, Cancel);
        Assert.Empty(scan.Paths);
        Assert.Equal([missing], scan.SkippedFolders);
    }
}
