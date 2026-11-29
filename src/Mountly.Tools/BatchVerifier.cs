namespace Mountly.Tools;

public enum VerificationStatus
{
    Pending,
    Running,
    Matched,
    Mismatch,
    NoChecksum,
    Failed,
    Cancelled,
}

public sealed record VerificationResult(string Path, VerificationStatus Status, string Message);
public sealed record VerificationProgress(int Index, VerificationStatus Status, long Done = 0, long Total = 0, string? Message = null);

/// <summary>Sequential verification that continues after a bad or missing image. Manifests must match the file's path.</summary>
public static class BatchVerifier
{
    public static async Task<IReadOnlyList<VerificationResult>> VerifyAsync(IReadOnlyList<string> paths, string? manifest = null,
        IProgress<VerificationProgress>? progress = null, CancellationToken cancel = default)
    {
        var results = new List<VerificationResult>();
        for (var index = 0; index < paths.Count; index++)
        {
            var path = paths[index];
            VerificationResult result;
            if (cancel.IsCancellationRequested)
                result = new(path, VerificationStatus.Cancelled, "Cancelled before verification.");
            else
            {
                var jobIndex = index;
                progress?.Report(new(index, VerificationStatus.Running));
                try
                {
                    if (!File.Exists(path)) throw new FileNotFoundException("Image file was not found.", path);
                    var expected = string.IsNullOrWhiteSpace(manifest) ? FindManifest(path) : manifest;
                    if (expected is null)
                        result = new(path, VerificationStatus.NoChecksum, "No matching checksum found next to the image. Choose a checksum file to verify it.");
                    else
                    {
                        var (algorithm, digest) = Checksums.ResolveExpected(expected, path, requireFileNameMatch: true);
                        var hashes = await Checksums.ComputeAsync(path, [algorithm],
                            new ForwardProgress(p => progress?.Report(new(jobIndex, VerificationStatus.Running, p.Done, p.Total))), cancel).ConfigureAwait(false);
                        var match = new ChecksumMatch(algorithm, digest, hashes[algorithm]);
                        result = match.IsMatch
                            ? new(path, VerificationStatus.Matched, $"{algorithm.Name()} matches ({Path.GetFileName(expected)}).")
                            : new(path, VerificationStatus.Mismatch, $"{algorithm.Name()} mismatch: expected {digest}, got {match.Actual}.");
                    }
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    result = new(path, VerificationStatus.Cancelled, "Cancelled during verification.");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
                {
                    result = new(path, VerificationStatus.Failed, ex.Message);
                }
            }
            results.Add(result);
            progress?.Report(new(index, result.Status, Message: result.Message));
        }
        return results;
    }

    private static string? FindManifest(string path)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var candidates = new[]
        {
            path + ".sha256", path + ".sha1", path + ".md5",
            Path.Combine(folder, "SHA256SUMS"), Path.Combine(folder, "SHA256SUMS.txt"), Path.Combine(folder, "sha256sum.txt"),
            Path.Combine(folder, "SHA1SUMS"), Path.Combine(folder, "MD5SUMS"),
        };
        foreach (var candidate in candidates.Where(File.Exists))
        {
            try
            {
                Checksums.ResolveExpected(candidate, path, requireFileNameMatch: true);
                return candidate;
            }
            catch (FormatException) { /* Another manifest may contain this image. */ }
        }
        return null;
    }

    private sealed class ForwardProgress(Action<(long Done, long Total)> report) : IProgress<(long Done, long Total)>
    {
        public void Report((long Done, long Total) value) => report(value);
    }
}
