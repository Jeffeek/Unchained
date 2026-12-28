using Microsoft.JSInterop;

namespace Unchained.Studio.Services;

public sealed class FileExportService(IJSRuntime js, ILogger<FileExportService> logger)
{
    public async Task TriggerDownloadAsync(
        byte[] data,
        string fileName,
        string mimeType = "application/octet-stream",
        CancellationToken ct = default
    )
    {
        try
        {
            await js.InvokeVoidAsync(
                    "unchainedStudio.downloadFile",
                    ct,
                    Convert.ToBase64String(data),
                    fileName,
                    mimeType
                )
                .ConfigureAwait(false);
        }
        catch (Exception e)
        {
            logger.LogError(e, "An error occured during downloading the file");
            throw;
        }
    }
}
