namespace Unchained.Ooxml.Engine;

/// <summary>
///     Thread-safe gate that limits concurrent CPU-bound work (parse/save/export).
///     Shared by PresentationProcessor, SpreadsheetProcessor, etc.
/// </summary>
internal sealed class ProcessorGate : IDisposable
{
    private readonly SemaphoreSlim _semaphore;
    private volatile bool _disposed;

    /// <param name="maxConcurrency">
    ///     The processor's public argument; <see langword="null" /> means <see cref="Environment.ProcessorCount" />.
    /// </param>
    public ProcessorGate(int? maxConcurrency)
    {
        var limit = maxConcurrency ?? Environment.ProcessorCount;
        if (limit < 1)
            throw new ArgumentOutOfRangeException(nameof(maxConcurrency), "Concurrency limit must be at least 1.");

        _semaphore = new SemaphoreSlim(limit, limit);
    }

    /// <summary>Reads <paramref name="stream" /> from its current position to the end.</summary>
    public static async Task<byte[]> ReadAllBytesAsync(Stream stream, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        await stream.CopyToAsync(ms, ct).ConfigureAwait(false);
        return ms.ToArray();
    }

    public async Task<T> RunAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        await _semaphore.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            if (!_disposed)
                _ = _semaphore.Release();
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _semaphore.Dispose();
    }
}
