using System.Security.Cryptography;
using Mountly.Tools;

namespace Mountly.Tests;

public sealed class BatchVerificationTests
{
    private static readonly CancellationToken Cancel = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Queue_continues_after_mismatches_missing_checksums_and_missing_files()
    {
        var folder = TestImages.NewDirectory();
        var good = Path.Combine(folder, "good.iso");
        var bad = Path.Combine(folder, "bad.iso");
        var unknown = Path.Combine(folder, "unknown.iso");
        foreach (var path in new[] { good, bad, unknown }) await File.WriteAllTextAsync(path, "image", Cancel);
        var digest = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(good, Cancel)));
        await File.WriteAllTextAsync(Path.Combine(folder, "SHA256SUMS"), $"{digest}  good.iso\n{new string('0', 64)}  bad.iso\n", Cancel);

        var results = await BatchVerifier.VerifyAsync([good, bad, unknown, Path.Combine(folder, "missing.iso"), good], cancel: Cancel);

        Assert.Equal([VerificationStatus.Matched, VerificationStatus.Mismatch, VerificationStatus.NoChecksum, VerificationStatus.Failed, VerificationStatus.Matched],
            results.Select(r => r.Status));
    }

    [Fact]
    public async Task Shared_manifest_matches_relative_paths_for_identically_named_files()
    {
        var folder = TestImages.NewDirectory();
        var a = Directory.CreateDirectory(Path.Combine(folder, "a")).FullName;
        var b = Directory.CreateDirectory(Path.Combine(folder, "b")).FullName;
        var first = Path.Combine(a, "disc.iso");
        var second = Path.Combine(b, "disc.iso");
        await File.WriteAllTextAsync(first, "first", Cancel);
        await File.WriteAllTextAsync(second, "second", Cancel);
        var firstHash = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(first, Cancel)));
        var secondHash = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(second, Cancel)));
        var manifest = Path.Combine(folder, "SHA256SUMS");
        await File.WriteAllTextAsync(manifest, $"{firstHash}  a/disc.iso\n{secondHash}  b/disc.iso", Cancel);

        var results = await BatchVerifier.VerifyAsync([first, second], manifest, cancel: Cancel);

        Assert.All(results, r => Assert.Equal(VerificationStatus.Matched, r.Status));
    }

    [Fact]
    public async Task Unrelated_single_entry_in_a_manifest_is_never_used_for_batch_verification()
    {
        var folder = TestImages.NewDirectory();
        var image = Path.Combine(folder, "disc.iso");
        await File.WriteAllTextAsync(image, "image", Cancel);
        var digest = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(image, Cancel)));
        var manifest = Path.Combine(folder, "SHA256SUMS");
        await File.WriteAllTextAsync(manifest, $"{digest}  another.iso", Cancel);

        var result = Assert.Single(await BatchVerifier.VerifyAsync([image], manifest, cancel: Cancel));

        Assert.Equal(VerificationStatus.Failed, result.Status);
        Assert.Contains("no entry", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancellation_marks_remaining_jobs_without_reading_them()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        var results = await BatchVerifier.VerifyAsync(["one.iso", "two.iso"], cancel: cancel.Token);
        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal(VerificationStatus.Cancelled, r.Status));
    }

    [Fact]
    public async Task Digest_only_image_sidecars_are_discovered()
    {
        var folder = TestImages.NewDirectory();
        var image = Path.Combine(folder, "disc.iso");
        await File.WriteAllTextAsync(image, "image", Cancel);
        var digest = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(image, Cancel)));
        await File.WriteAllTextAsync(image + ".sha256", digest, Cancel);

        var result = Assert.Single(await BatchVerifier.VerifyAsync([image], cancel: Cancel));

        Assert.Equal(VerificationStatus.Matched, result.Status);
    }

    [Fact]
    public async Task Cancellation_after_one_result_preserves_it_and_cancels_pending_jobs()
    {
        var folder = TestImages.NewDirectory();
        var image = Path.Combine(folder, "disc.iso");
        await File.WriteAllTextAsync(image, "image", Cancel);
        var digest = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(image, Cancel)));
        await File.WriteAllTextAsync(image + ".sha256", digest, Cancel);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var progress = new CallbackProgress(p =>
        {
            if (p.Status == VerificationStatus.Matched) cancel.Cancel();
        });

        var results = await BatchVerifier.VerifyAsync([image, image], progress: progress, cancel: cancel.Token);

        Assert.Equal(VerificationStatus.Matched, results[0].Status);
        Assert.Equal(VerificationStatus.Cancelled, results[1].Status);
    }

    private sealed class CallbackProgress(Action<VerificationProgress> callback) : IProgress<VerificationProgress>
    {
        public void Report(VerificationProgress value) => callback(value);
    }
}
