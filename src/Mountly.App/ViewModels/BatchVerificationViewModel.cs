using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mountly.Tools;

namespace Mountly.App.ViewModels;

public sealed partial class VerificationJobViewModel(string path) : ObservableObject
{
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(Path);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial VerificationStatus Status { get; set; } = VerificationStatus.Pending;

    public string StatusText => Status switch
    {
        VerificationStatus.NoChecksum => "No checksum",
        VerificationStatus.Mismatch => "Mismatch",
        _ => Status.ToString(),
    };

    [ObservableProperty]
    public partial string? Message { get; set; }

    [ObservableProperty]
    public partial double Progress { get; set; }
}

/// <summary>The current verification queue and its results, retained while navigating between pages.</summary>
public sealed partial class BatchVerificationViewModel(AppServices services) : ObservableObject
{
    private CancellationTokenSource? _cancel;
    private int _run;

    public ObservableCollection<VerificationJobViewModel> Jobs { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(CanRetry), nameof(CanCopyResults))]
    [NotifyCanExecuteChangedFor(nameof(RetryCommand), nameof(PickManifestCommand), nameof(UseNearbyChecksumsCommand))]
    public partial bool IsRunning { get; private set; }

    public bool IsIdle => !IsRunning;
    public bool HasJobs => Jobs.Count > 0;
    public bool CanCopyResults => HasJobs && !IsRunning;
    public bool CanRetry => !IsRunning && Jobs.Any(j => j.Status != VerificationStatus.Matched);

    [ObservableProperty]
    public partial string? ManifestPath { get; set; }

    [ObservableProperty]
    public partial double Progress { get; private set; }

    [ObservableProperty]
    public partial string Summary { get; private set; } = "Choose images, then verify them against nearby checksum files or a selected manifest.";

    public async Task RunAsync(IEnumerable<string> paths)
    {
        if (IsRunning) return;
        var chosen = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (chosen.Count == 0) return;
        var manifest = ManifestPath;
        var run = ++_run;
        Jobs.Clear();
        foreach (var path in chosen) Jobs.Add(new VerificationJobViewModel(path));
        OnPropertyChanged(nameof(HasJobs));
        _cancel = new CancellationTokenSource();
        IsRunning = true;
        Progress = 0;
        Summary = $"Verifying {Jobs.Count} image(s)…";
        var lastUpdate = DateTime.MinValue;
        var progress = new Progress<VerificationProgress>(p =>
        {
            if (_run != run || !IsRunning) return;
            if (p.Status == VerificationStatus.Running && p.Done > 0 && p.Done < p.Total &&
                DateTime.UtcNow - lastUpdate < TimeSpan.FromMilliseconds(100)) return;
            lastUpdate = DateTime.UtcNow;
            var job = Jobs[p.Index];
            job.Status = p.Status;
            job.Message = p.Message;
            job.Progress = p.Total > 0 ? 100.0 * p.Done / p.Total : 0;
            var completed = p.Status != VerificationStatus.Running;
            Progress = 100.0 * (p.Index + (completed ? 1 : job.Progress / 100)) / Jobs.Count;
            Summary = $"Verifying {p.Index + 1} of {Jobs.Count}: {job.Name}";
        });
        try
        {
            var results = await Task.Run(() => BatchVerifier.VerifyAsync(chosen, manifest, progress, _cancel.Token));
            for (var i = 0; i < results.Count; i++)
            {
                Jobs[i].Status = results[i].Status;
                Jobs[i].Message = results[i].Message;
                Jobs[i].Progress = results[i].Status is VerificationStatus.Matched or VerificationStatus.Mismatch ? 100 : 0;
            }
            Progress = 100;
            Summary = string.Join(" · ", results.GroupBy(r => r.Status).Select(g =>
                $"{g.Count()} {g.Key switch { VerificationStatus.NoChecksum => "without checksum", _ => g.Key.ToString().ToLower(CultureInfo.CurrentCulture) }}"));
        }
        finally
        {
            IsRunning = false;
            _cancel.Dispose();
            _cancel = null;
            OnPropertyChanged(nameof(CanRetry));
            RetryCommand.NotifyCanExecuteChanged();
        }
    }

    [RelayCommand]
    private void Cancel() => _cancel?.Cancel();

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private Task Retry() => RunAsync(Jobs.Where(j => j.Status != VerificationStatus.Matched).Select(j => j.Path).ToList());

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task PickManifest()
    {
        if (await services.Dialogs.PickFileAsync("Choose a checksum manifest", "Checksum files", ["*.sha256", "*.sha1", "*.md5", "*SUMS", "*.txt"]) is { } path)
            ManifestPath = path;
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void UseNearbyChecksums() => ManifestPath = null;

    [RelayCommand]
    private Task CopyResults() => services.Dialogs.SetClipboardTextAsync(string.Join(Environment.NewLine,
        Jobs.Select(j => $"{j.Path}\t{j.StatusText}\t{j.Message}")));
}
