using System.Text;

namespace XYVR.Core;

public static class XYVRFiles
{
    /// Writes to a temporary file next to the destination, then moves it over the destination.
    /// If the application is killed (e.g. by Windows when the session ends) or the disk is full while writing,
    /// the previous file stays whole instead of being left empty or cut short.
    public static async Task WriteAllTextSafelyAsync(string fileName, string contents, Encoding encoding)
    {
        var temporaryFileName = $"{fileName}.tmp";
        try
        {
            await File.WriteAllTextAsync(temporaryFileName, contents, encoding);
            if (!OperatingSystem.IsWindows() && File.Exists(fileName))
            {
                // Overwriting used to keep the permissions of the file; the moved file must keep them too.
                File.SetUnixFileMode(temporaryFileName, File.GetUnixFileMode(fileName));
            }
            File.Move(temporaryFileName, fileName, true);
        }
        catch
        {
            try { File.Delete(temporaryFileName); }
            catch (Exception) { /* The original exception matters more. */ }
            throw;
        }
    }
}
