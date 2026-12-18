namespace XYVR.Core;

/// Tells the format of a picture from its first bytes. This doesn't say that the rest of it is sound.
public static class ImageHeader
{
    /// Null for anything but PNG (including animated PNG), JPEG, GIF and WebP.
    /// The type that a file claims to be, and its name, are not to be trusted.
    public static string? ContentTypeOrNull(ReadOnlySpan<byte> data)
    {
        if (data.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return "image/png";
        if (data.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return "image/jpeg";
        if (data.StartsWith("GIF87a"u8) || data.StartsWith("GIF89a"u8)) return "image/gif";
        if (data.Length >= 12 && data.StartsWith("RIFF"u8) && data[8..].StartsWith("WEBP"u8)) return "image/webp";
        return null;
    }
}
