using Microsoft.AspNetCore.Components.Forms;

namespace Unchained.Studio.Services;

/// <summary>Reads an image picked in one of the insert-picture dialogs.</summary>
internal static class ImageUpload
{
    private const long MaxBytes = 16L * 1024 * 1024;

    /// <summary>Returns the file's bytes and content type, or a message to show when it cannot be used.</summary>
    public static async Task<(byte[]? Bytes, string? ContentType, string? Error)> ReadAsync(IBrowserFile file)
    {
        if (file.Size > MaxBytes)
            return (null, null, $"Image too large ({file.Size / 1024 / 1024} MB). Max 16 MB.");

        try
        {
            using var ms = new MemoryStream();
            await using var stream = file.OpenReadStream(MaxBytes);
            await stream.CopyToAsync(ms);
            return (ms.ToArray(), string.IsNullOrEmpty(file.ContentType) ? GuessContentType(file.Name) : file.ContentType, null);
        }
        catch (Exception ex)
        {
            return (null, null, $"Failed to read file: {ex.Message}");
        }
    }

    private static string GuessContentType(string name) =>
        Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".bmp" => "image/bmp",
            _ => "image/png"
        };
}
