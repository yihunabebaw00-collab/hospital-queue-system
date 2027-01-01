namespace HospitalQueueSystem.Services;

/// <summary>
/// Strict image/document upload validator blocking SVG XSS and verifying magic bytes.
/// </summary>
public static class FileValidationHelper
{
    private static readonly HashSet<string> AllowedImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".gif"
    };

    private static readonly HashSet<string> AllowedLabExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".pdf"
    };

    public static async Task<bool> IsValidImageAsync(IFormFile? file, long maxBytes = 5_000_000)
    {
        if (file == null || file.Length == 0 || file.Length > maxBytes)
            return false;

        var ext = Path.GetExtension(file.FileName);
        if (!AllowedImageExtensions.Contains(ext))
            return false;

        return await HasMatchingSignatureAsync(file, ext);
    }

    public static async Task<bool> IsValidLabAttachmentAsync(IFormFile? file, long maxBytes = 10_000_000)
    {
        if (file == null || file.Length == 0 || file.Length > maxBytes)
            return false;

        var ext = Path.GetExtension(file.FileName);
        if (!AllowedLabExtensions.Contains(ext))
            return false;

        return await HasMatchingSignatureAsync(file, ext);
    }

    private static async Task<bool> HasMatchingSignatureAsync(IFormFile file, string ext)
    {
        var header = new byte[12];
        await using var stream = file.OpenReadStream();
        var read = await stream.ReadAsync(header.AsMemory(0, header.Length));
        if (read < 4) return false;

        return ext.ToLowerInvariant() switch
        {
            ".png" => header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47,
            ".jpg" or ".jpeg" => header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF,
            ".gif" => header[0] == 0x47 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x38,
            ".webp" => read >= 12 &&
                       header[0] == 0x52 && header[1] == 0x49 && header[2] == 0x46 && header[3] == 0x46 &&
                       header[8] == 0x57 && header[9] == 0x45 && header[10] == 0x42 && header[11] == 0x50,
            ".pdf" => header[0] == 0x25 && header[1] == 0x50 && header[2] == 0x44 && header[3] == 0x46,
            _ => false
        };
    }
}
