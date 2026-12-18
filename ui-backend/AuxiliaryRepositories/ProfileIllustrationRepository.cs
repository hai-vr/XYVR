using System.Collections.Concurrent;
using ImageMagick;
using XYVR.Core;
using XYVR.Scaffold;

namespace XYVR.UI.Backend.AuxiliaryRepositories;

public class ProfileIllustrationRepository
{
    private readonly ProfileIllustrationStorage _storage;

    // Resizing with ImageMagick is expensive, and the UI requests the same illustrations many times,
    // so the resized illustrations are kept in memory until the illustration of that individual changes.
    private readonly ConcurrentDictionary<string, ProfileIllustration> _resizedCache = new();
    
    public ProfileIllustrationRepository(ProfileIllustrationStorage storage)
    {
        _storage = storage;
    }

    public ProfileIllustrationStorage SerializeStorage()
    {
        return _storage;
    }
    
    public async Task AssignIllustration(string individualGuid, byte[] data)
    {
        var type = ImageHeader.ContentTypeOrNull(data)
                   ?? throw new ArgumentException("Not an accepted picture. It must be a PNG, JPEG, GIF or WebP file.");
        
        await _storage.Store(individualGuid, data, type);
        _resizedCache.TryRemove(individualGuid, out _);
    }

    public bool HasIllustration(string individualGuid)
    {
        return _storage.illustrations.ContainsKey(individualGuid);
    }

    public async Task<ProfileIllustration?> GetOrNull(string individualGuid)
    {
        if (_resizedCache.TryGetValue(individualGuid, out var cached)) return cached;

        var result = await ResizeOrNull(individualGuid);
        if (result != null) _resizedCache[individualGuid] = result;

        return result;
    }

    private async Task<ProfileIllustration?> ResizeOrNull(string individualGuid)
    {
        var (storedType, bytes) = await _storage.RetrieveOrNull(individualGuid);
        if (storedType == null) return null;
        
        // Checked again here, as the file may have been stored before this check existed, or changed on disk.
        var type = ImageHeader.ContentTypeOrNull(bytes);
        if (type == null)
        {
            XYVRLogging.ErrorWriteLine(this, $"The illustration of {individualGuid} is not a PNG, JPEG, GIF or WebP file, it will not be shown.");
            return null;
        }
        
        var value = new ProfileIllustration { individualGuid = individualGuid, data = bytes, type = type };
        if (type == "image/gif") return value;

        try
        {
            return ResizedToPng(value);
        }
        catch (MagickException e)
        {
            XYVRLogging.ErrorWriteLine(this, $"The illustration of {individualGuid} could not be read: {e.Message}");
            return null;
        }
    }

    private static ProfileIllustration ResizedToPng(ProfileIllustration value)
    {
        // ImageMagick is told which decoder to use. Left to itself, it would guess among all the formats it knows.
        var format = value.type switch
        {
            "image/png" => MagickFormat.Png,
            "image/jpeg" => MagickFormat.Jpeg,
            "image/webp" => MagickFormat.WebP,
            _ => throw new ArgumentOutOfRangeException(nameof(value), value.type, null)
        };
        using var image = new MagickImage(value.data, new MagickReadSettings { Format = format });

        uint targetWidth = 150;
        uint targetHeight = 250;
        
        var scaleX = (double)image.Width / targetWidth;
        var scaleY = (double)image.Height / targetHeight;
        var scale = Math.Min(scaleX, scaleY);
        
        uint newWidth;
        uint newHeight;
        // if (scale > 1.0)
        {
            image.FilterType = FilterType.Lanczos;
            newWidth = (uint)(image.Width / scale);
            newHeight = (uint)(image.Height / scale);
            image.Resize(newWidth, newHeight);
        }
        // else
        // {
            // newWidth = image.Width;
            // newHeight = image.Height;
        // }
        
        image.Crop(targetWidth, targetHeight, Gravity.Center);
        
        image.Format = MagickFormat.Png;
            
        return value with
        {
            data = image.ToByteArray(),
            type = "image/png"
        };
    }
}

public record ProfileIllustration
{
    public string individualGuid { get; init; }
    public byte[] data { get; init; }
    public string type { get; init; }
}