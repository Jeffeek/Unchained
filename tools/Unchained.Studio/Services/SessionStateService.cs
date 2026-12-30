using Unchained.Pdf.Engine;
using Unchained.Pptx.Engine;
using Unchained.Xlsx.Engine;

namespace Unchained.Studio.Services;

public sealed class SessionStateService(
    DocumentProcessor pdfProcessor,
    PresentationProcessor pptxProcessor,
    SpreadsheetProcessor xlsxProcessor,
    RenderingService renderingService
) : IAsyncDisposable
{
    private int _loading; // 0 = idle; 1 = loading; Interlocked flag
    private PdfSessionState? _pdf;
    private PptxSessionState? _pptx;
    private XlsxSessionState? _xlsx;

    internal PdfSessionState? Pdf => _pdf;
    internal PptxSessionState? Pptx => _pptx;
    internal XlsxSessionState? Xlsx => _xlsx;

    public async ValueTask DisposeAsync()
    {
        await ReplaceSessionAsync(ref _pdf).ConfigureAwait(false);
        await ReplaceSessionAsync(ref _pptx).ConfigureAwait(false);
        await ReplaceSessionAsync(ref _xlsx).ConfigureAwait(false);
    }

    /// <summary>Swaps in <paramref name="newState" /> (none when closing) and disposes the previous session.</summary>
    private static Task ReplaceSessionAsync<T>(ref T? state, T? newState = default)
        where T : IAsyncDisposable
    {
        var old = Interlocked.Exchange(ref state, newState!);
        return old is not null ? old.DisposeAsync().AsTask() : Task.CompletedTask;
    }

    /// <summary>Runs <paramref name="load" />, rejecting it while another load is in progress.</summary>
    private async Task RunExclusiveLoadAsync(Func<Task> load)
    {
        if (Interlocked.Exchange(ref _loading, 1) == 1)
            throw new InvalidOperationException("A document load is already in progress.");

        try
        {
            await load().ConfigureAwait(false);
        }
        finally
        {
            _ = Interlocked.Exchange(ref _loading, 0);
        }
    }

    internal Task LoadPdfAsync(
        byte[] bytes,
        string fileName,
        CancellationToken ct = default
    ) =>
        RunExclusiveLoadAsync(async () =>
        {
            var newState = await PdfSessionState.CreateAsync(pdfProcessor, bytes, fileName, ct).ConfigureAwait(false);
            newState.RenderCache = renderingService;
            await ReplaceSessionAsync(ref _pdf, newState).ConfigureAwait(false);
        });

    public Task LoadPdfAsync(
        byte[] bytes,
        string fileName,
        string password,
        CancellationToken ct = default
    ) =>
        RunExclusiveLoadAsync(async () =>
        {
            var newState = await PdfSessionState.CreateEncryptedAsync(pdfProcessor, bytes, password, fileName, ct).ConfigureAwait(false);
            newState.RenderCache = renderingService;
            await ReplaceSessionAsync(ref _pdf, newState).ConfigureAwait(false);
        });

    public Task ClosePdfAsync() => ReplaceSessionAsync(ref _pdf);

    public Task LoadPptxAsync(
        byte[] bytes,
        string fileName,
        CancellationToken ct = default
    ) =>
        RunExclusiveLoadAsync(async () =>
        {
            var newState = await PptxSessionState.CreateAsync(pptxProcessor, bytes, fileName, ct).ConfigureAwait(false);
            await ReplaceSessionAsync(ref _pptx, newState).ConfigureAwait(false);
        });

    public Task ClosePptxAsync() => ReplaceSessionAsync(ref _pptx);

    public Task LoadXlsxAsync(
        byte[] bytes,
        string fileName,
        CancellationToken ct = default
    ) =>
        RunExclusiveLoadAsync(async () =>
        {
            var newState = await XlsxSessionState.CreateAsync(xlsxProcessor, bytes, fileName, ct).ConfigureAwait(false);
            await ReplaceSessionAsync(ref _xlsx, newState).ConfigureAwait(false);
        });

    public Task LoadCsvAsync(
        byte[] bytes,
        string fileName,
        CancellationToken ct = default
    ) =>
        RunExclusiveLoadAsync(async () =>
        {
            using var inStream = new MemoryStream(bytes);
            using var imported = await xlsxProcessor.LoadFromCsvAsync(inStream, cancellationToken: ct).ConfigureAwait(false);
            using var outStream = new MemoryStream();
            await xlsxProcessor.SaveAsync(imported, outStream, cancellationToken: ct).ConfigureAwait(false);

            var name = Path.ChangeExtension(fileName, ".xlsx");
            var newState = await XlsxSessionState.CreateAsync(xlsxProcessor, outStream.ToArray(), name, ct).ConfigureAwait(false);
            await ReplaceSessionAsync(ref _xlsx, newState).ConfigureAwait(false);
        });

    public async Task CreateBlankXlsxAsync(string fileName = "workbook.xlsx")
    {
        var newState = XlsxSessionState.CreateBlank(xlsxProcessor, fileName);
        var old = Interlocked.Exchange(ref _xlsx, newState);
        if (old is not null)
            await old.DisposeAsync().ConfigureAwait(false);
    }

    public Task CloseXlsxAsync() => ReplaceSessionAsync(ref _xlsx);
}
