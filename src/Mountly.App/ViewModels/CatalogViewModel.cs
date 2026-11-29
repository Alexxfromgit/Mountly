using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mountly.App.Services;
using Mountly.Core.Images;
using Mountly.Core.Storage;
using Mountly.Core.Util;

namespace Mountly.App.ViewModels;

public sealed partial class CatalogItemViewModel(CatalogViewModel owner, CatalogEntry entry) : ObservableObject
{
    public CatalogEntry Entry { get; } = entry;
    public string Name => Path.GetFileName(Entry.Path);
    public string Folder => Path.GetDirectoryName(Entry.Path) ?? "";
    public string FormatText => Entry.Format.DisplayName();
    public string SizeText => ByteSize.Format(Entry.SizeBytes);
    public string LastUsedText => Entry.LastUsedUtc == default ? "Not mounted yet" : Entry.LastUsedUtc.ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture);
    public bool Exists { get; } = File.Exists(entry.Path);
    public bool IsMissing => !Exists;
    public bool IsPinned => Entry.Pinned;
    public string PinLabel => Entry.Pinned ? "Unpin" : "Pin";

    [RelayCommand(CanExecute = nameof(Exists))]
    private Task Mount() => owner.Drives.MountImagesAsync([Entry.Path]);

    [RelayCommand]
    private void TogglePin() => owner.SetPinned(this, !Entry.Pinned);

    [RelayCommand]
    private void Remove() => owner.Remove(this);

    [RelayCommand(CanExecute = nameof(Exists))]
    private void Reveal() => DesktopIntegration.Reveal(Entry.Path);

    [RelayCommand(CanExecute = nameof(Exists))]
    private void Verify() => owner.Tools.OpenVerify(Entry.Path);

    [RelayCommand(CanExecute = nameof(Exists))]
    private void Browse() => owner.Tools.OpenBrowse(Entry.Path);

    [RelayCommand(CanExecute = nameof(IsMissing))]
    private Task Locate() => owner.RelocateAsync(this);
}

/// <summary>The Images page: persistent library, recent mounts and batch verification.</summary>
public sealed partial class CatalogViewModel : ObservableObject
{
    private readonly AppServices _services;
    private IReadOnlyList<CatalogEntry> _all = [];
    private IReadOnlyList<CatalogItemViewModel> _selected = [];
    private CancellationTokenSource? _importCancel;

    public CatalogViewModel(AppServices services, DrivesViewModel drives, ToolsViewModel tools)
    {
        _services = services;
        Drives = drives;
        Tools = tools;
        Verification = new BatchVerificationViewModel(services);
        Verification.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(Verification.IsRunning)) VerifySelectedCommand.NotifyCanExecuteChanged();
        };
    }

    public DrivesViewModel Drives { get; }
    public ToolsViewModel Tools { get; }
    public BatchVerificationViewModel Verification { get; }

    public ObservableCollection<CatalogItemViewModel> Items { get; } = [];

    [ObservableProperty]
    public partial string? Filter { get; set; }

    public IReadOnlyList<string> SortChoices { get; } = ["Recently used", "Name", "Size (largest first)", "Format"];
    public IReadOnlyList<string> FormatChoices { get; } = ["All formats", .. Enum.GetValues<ImageFormat>().Where(f => f != ImageFormat.Unknown).Select(f => f.DisplayName())];

    [ObservableProperty]
    public partial string Sort { get; set; } = "Recently used";

    [ObservableProperty]
    public partial string FormatFilter { get; set; } = "All formats";

    [ObservableProperty]
    public partial bool IncludeSubfolders { get; set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(AddImagesCommand), nameof(ImportFolderCommand))]
    public partial bool IsImporting { get; private set; }

    public bool IsIdle => !IsImporting;

    [ObservableProperty]
    public partial string? ImportStatus { get; private set; }

    public string SelectionText => $"{_selected.Count} selected · {Items.Count} shown · {_all.Count} total";
    public string EmptyTitle => _all.Count == 0 ? "No images yet" : "No matching images";
    public string EmptyMessage => _all.Count == 0 ? "Add images or import a folder to build your library." : "Try another search or format filter.";

    public bool IsEmpty => Items.Count == 0;

    partial void OnFilterChanged(string? value) => Show();
    partial void OnSortChanged(string value) => Show();
    partial void OnFormatFilterChanged(string value) => Show();

    public void Reload()
    {
        _all = _services.Catalog.Load();
        Show();
    }

    [RelayCommand]
    private void Refresh() => Reload();

    private void Show()
    {
        Items.Clear();
        var filter = Filter?.Trim();
        var filtered = _all.Where(e => (string.IsNullOrEmpty(filter) || e.Path.Contains(filter, StringComparison.OrdinalIgnoreCase)) &&
            (FormatFilter == "All formats" || e.Format.DisplayName() == FormatFilter));
        var pinned = filtered.OrderByDescending(e => e.Pinned);
        var sorted = Sort switch
        {
            "Name" => pinned.ThenBy(e => Path.GetFileName(e.Path), StringComparer.OrdinalIgnoreCase),
            "Size (largest first)" => pinned.ThenByDescending(e => e.SizeBytes),
            "Format" => pinned.ThenBy(e => e.Format.DisplayName(), StringComparer.OrdinalIgnoreCase),
            _ => pinned.ThenByDescending(e => e.LastUsedUtc),
        };
        foreach (var entry in sorted.ThenBy(e => e.Path, StringComparer.OrdinalIgnoreCase))
            Items.Add(new CatalogItemViewModel(this, entry));
        SetSelection([]);
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyMessage));
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task AddImages()
    {
        var picked = await _services.Dialogs.PickImagesAsync();
        if (picked.Count == 0) return;
        try
        {
            _all = _services.Catalog.Add(picked);
            Show();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _services.Notices.Error("Couldn't add the images", ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task ImportFolder()
    {
        if (await _services.Dialogs.PickFolderAsync("Import images from a folder") is not { } folder) return;
        var recursive = IncludeSubfolders;
        _importCancel = new CancellationTokenSource();
        IsImporting = true;
        ImportStatus = "Scanning for images…";
        try
        {
            var scan = await Task.Run(() => LibraryImporter.Scan(folder, recursive, _importCancel.Token));
            _importCancel.Token.ThrowIfCancellationRequested();
            ImportStatus = $"Adding {scan.Paths.Count} image(s)…";
            var imported = await Task.Run(() => _services.Catalog.Import(scan.Paths, _importCancel.Token));
            _all = imported.Images;
            ImportStatus = $"Imported {imported.Imported} image(s). Skipped {imported.SkippedFiles} file(s) and {scan.SkippedFolders.Count} inaccessible folder(s).";
        }
        catch (OperationCanceledException) { ImportStatus = "Import cancelled."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ImportStatus = "Import failed: " + ex.Message;
        }
        finally
        {
            _all = _services.Catalog.Load();
            Show();
            IsImporting = false;
            _importCancel.Dispose();
            _importCancel = null;
        }
    }

    [RelayCommand]
    private void CancelImport() => _importCancel?.Cancel();

    public void SetSelection(IEnumerable<CatalogItemViewModel> items)
    {
        _selected = items.ToList();
        OnPropertyChanged(nameof(SelectionText));
        VerifySelectedCommand.NotifyCanExecuteChanged();
    }

    private bool CanVerifySelected => _selected.Count > 0 && !Verification.IsRunning;

    [RelayCommand(CanExecute = nameof(CanVerifySelected))]
    private Task VerifySelected() => Verification.RunAsync(_selected.Select(i => i.Entry.Path));

    public async Task RelocateAsync(CatalogItemViewModel item)
    {
        if (await _services.Dialogs.PickImagesAsync(multiple: false) is not { Count: > 0 } picked) return;
        try
        {
            _all = _services.Catalog.Relocate(item.Entry.Path, picked[0]);
            Show();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _services.Notices.Error("Couldn't locate the image", ex.Message);
        }
    }

    public void SetPinned(CatalogItemViewModel item, bool pinned)
    {
        _all = _services.Catalog.SetPinned(item.Entry.Path, pinned);
        Show();
    }

    public void Remove(CatalogItemViewModel item)
    {
        _all = _services.Catalog.Remove(item.Entry.Path);
        Show();
    }

    [RelayCommand]
    private void ClearMissing()
    {
        foreach (var missing in _all.Where(e => !File.Exists(e.Path)).ToList()) _all = _services.Catalog.Remove(missing.Path);
        Show();
    }
}
