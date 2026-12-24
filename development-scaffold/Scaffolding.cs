using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using XYVR.Core;
using XYVR.Sqlite;

namespace XYVR.Scaffold;

public static class Scaffolding
{
    private const string DefaultAppSaveFolder = "XYVR";
    private const string DefaultSubProfileFolder = "MainProfile";
    
    private static XYVRSqliteContainer _sqlite;

    private static class ScaffoldingFileNames
    {
        internal const string IndividualsJsonFileName = "individuals.json";
        internal const string TagsJsonFileName = "tags.json";
        internal const string ConnectorsJsonFileName = "connectors.json";
        internal const string CredentialsJsonFileName = ".DO_NOT_SHARE__session-cookies.encrypted";
        internal const string ResponseCollectionFileName = "response-collection.jsonl";
        internal const string ResoniteUidFileName = "resonite.uid";
        internal const string ReactAppJsonFileName = "ui-preferences.json";
        internal const string VariousNameCacheFileName = ".cache_world-names.json";
        internal const string ThumbnailCacheFolderName = ".cache_thumbnails";
        internal const string ProfileIllustrationsFolderName = "profile-illustrations";
        internal const string ProfileIllustrationsJsonFileName = "profile-illustrations.json";
    }
    
    internal const string IndividualsTableName = "data_individuals";
    internal const string PreferencesTableName = "data_preferences";
    
    public static string LockfileFilePath => Path.Combine(SavePath(), "XYVRLockfile");
    private static string TagsJsonFilePath => Path.Combine(SavePath(), ScaffoldingFileNames.TagsJsonFileName);
    private static string IndividualsJsonFilePath => Path.Combine(SavePath(), ScaffoldingFileNames.IndividualsJsonFileName);
    private static string ConnectorsJsonFilePath => Path.Combine(SavePath(), ScaffoldingFileNames.ConnectorsJsonFileName);
    private static string CredentialsJsonFilePath => Path.Combine(SavePath(), ScaffoldingFileNames.CredentialsJsonFileName);
    private static string ResponseCollectionFilePath => Path.Combine(SavePath(), ScaffoldingFileNames.ResponseCollectionFileName);
    private static string ResoniteUidFilePath => Path.Combine(SavePath(), ScaffoldingFileNames.ResoniteUidFileName);
    private static string ReactAppJsonFilePath => Path.Combine(SavePath(), ScaffoldingFileNames.ReactAppJsonFileName);
    private static string VariousNameCacheJsonFilePath => Path.Combine(SavePath(), ScaffoldingFileNames.VariousNameCacheFileName);
    private static string ThumbnailCacheFolderPath => Path.Combine(SavePath(), ScaffoldingFileNames.ThumbnailCacheFolderName);
    private static string ProfileIllustrationsFolderPath => Path.Combine(SavePath(), ScaffoldingFileNames.ProfileIllustrationsFolderName);
    private static string ProfileIllustrationsJsonFilePath => Path.Combine(ProfileIllustrationsFolderPath, ScaffoldingFileNames.ProfileIllustrationsJsonFileName);
    
    private static readonly Encoding Encoding = Encoding.UTF8;
    private static readonly JsonSerializerSettings Serializer = NewSerializer();

    public static JsonSerializerSettings NewSerializer()
    {
        return new()
        {
            Converters = { new StringEnumConverter() }
        };
    }

    private static readonly SemaphoreSlim DataCollectionFileLock = new(1, 1);
    private static bool _folderCreated;
    
    private static string _pathLateInit;
    private static string _encryptionKeyForSessionData;
    
    public static string DefaultSavePathAbsolute()
    {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), DefaultAppSaveFolder, DefaultSubProfileFolder);
    }

    public static void DefineSavePathFromArgsOrUseDefault(string[] args)
    {
        DefineSavePath(FindSavePathInArgsOrNull(args) ?? DefaultSavePathAbsolute());
    }

    public static void CreateDirectoriesPertainingToSavePath()
    {
        Directory.CreateDirectory(SavePath());
    }

    private static string? FindSavePathInArgsOrNull(string[] args)
    {
        var watchNext = false;
        foreach (var arg in args)
        {
            if (watchNext)
            {
                var path = arg;
                if (path.StartsWith("\"") && path.EndsWith("\""))
                {
                    path = path.Substring(1, path.Length - 2);
                }

                return path;
            }
            else if (arg.ToLowerInvariant() == "--savepath")
            {
                watchNext = true;
            }
        }

        return null;
    }

    private static string SavePath()
    {
        if (_pathLateInit == null) throw new Exception("SavePath() called before initialization!");
        return _pathLateInit;
    }
    
    public static string ExposeSavePath() => SavePath();

    public static void DefineSavePath(string savePath)
    {
        if (_pathLateInit != null) throw new Exception("SavePath() already defined!");
        _pathLateInit = savePath;
    }

    public static async Task<ImmutableIndividual[]> OpenRepository() => await OpenIfExists<ImmutableIndividual[]>(IndividualsJsonFilePath, IndividualsTableName, () => []);
    public static async Task SaveRepository(IndividualRepository repository) => await SaveTo(repository.Individuals, IndividualsJsonFilePath, IndividualsTableName);
    
    public static async Task<ImmutableTag[]> OpenTags() => await OpenIfExists<ImmutableTag[]>(TagsJsonFilePath, null, () => []);
    public static async Task SaveTags(TagRepository tags) => await SaveTo(tags.Tags, TagsJsonFilePath, null);
    public static async Task<Connector[]> OpenConnectors() => await OpenIfExists<Connector[]>(ConnectorsJsonFilePath, null, () => []);
    public static async Task SaveConnectors(ConnectorManagement management) => await SaveTo(management.Connectors, ConnectorsJsonFilePath, null);
    
    public static async Task<SerializedCredentials> OpenCredentials()
    {
        EnsureRegistryHasEncryptionKeyForSavingSessionData();
        return await OpenIfExists(CredentialsJsonFilePath, null, () => new SerializedCredentials(), _encryptionKeyForSessionData);
    }

    public static async Task SaveCredentials(SerializedCredentials serialized)
    {
        EnsureRegistryHasEncryptionKeyForSavingSessionData();
        await SaveTo(serialized, CredentialsJsonFilePath, null, _encryptionKeyForSessionData);
    }

    public static async Task<ProfileIllustrationStorage> OpenProfileIllustrationStorage()
    {
        Directory.CreateDirectory(ProfileIllustrationsFolderPath);
        var result = await OpenIfExists(ProfileIllustrationsJsonFilePath, null, () => new ProfileIllustrationStorage());
        result.SetPath(ProfileIllustrationsFolderPath);
        result.PreProcess();
        return result;
    }
    
    public static async Task SaveProfileIllustrationStorage(ProfileIllustrationStorage storage) => await SaveTo(storage, ProfileIllustrationsJsonFilePath, null);

    public static VRChatThumbnailCache ThumbnailCache()
    {
        Directory.CreateDirectory(ThumbnailCacheFolderPath);
        return new VRChatThumbnailCache(ThumbnailCacheFolderPath);
    }

    private static async Task<string> GetOrCreateResoniteUID()
    {
        if (File.Exists(ResoniteUidFilePath))
        {
            try
            {
                var text = await File.ReadAllTextAsync(ResoniteUidFilePath, Encoding);
                var result = JsonConvert.DeserializeObject<string>(text, Serializer);
                if (result != null) // May be null if the file somehow got corrupted and became empty.
                {
                    return result;
                }
            }
            catch (Exception e)
            {
                XYVRLogging.ErrorWriteLine(typeof(Scaffolding), e);
                XYVRLogging.ErrorWriteLine(typeof(Scaffolding), "Failed to read Resonite UID file, will generate a new one.");
            }
        }

        var ret = RandomUID__NotCryptographicallySecure();
        await SaveTo(ret, ResoniteUidFilePath, null);
        return ret;
    }
    
    public static async Task<ReactAppPreferences> OpenReactAppPreferences() => await OpenIfExists(ReactAppJsonFilePath, PreferencesTableName, () => new ReactAppPreferences());
    public static async Task SaveReactAppPreferences(ReactAppPreferences serialized) => await SaveTo(serialized, ReactAppJsonFilePath, PreferencesTableName, null);
    
    public static async Task<VariousNameCache> OpenVariousNameCache()
    {
        var result = await OpenIfExists(VariousNameCacheJsonFilePath, null, () => new VariousNameCache());
        result.PreProcess();
        return result;
    }

    public static async Task SaveVariousNameCache(VariousNameCache serialized) => await SaveTo(serialized, VariousNameCacheJsonFilePath, null);

    public static async Task<List<ResponseCollectionTrail>> RebuildTrail()
    {
        if (!File.Exists(ResponseCollectionFilePath)) return [];
        
        var results = new List<ResponseCollectionTrail>();
        
        var lines = await File.ReadAllLinesAsync(ResponseCollectionFilePath, Encoding);
        foreach (var line in lines)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                results.Add(JsonConvert.DeserializeObject<ResponseCollectionTrail>(line, Serializer));
            }
        }

        return results;
    }

    private static async Task<T> OpenIfExists<T>(string fileName, string? tableName, Func<T> defaultGen, string? encryptionKey = null)
    {
        try
        {
            if (File.Exists(fileName))
            {
                var text = await File.ReadAllTextAsync(fileName, Encoding);
                if (encryptionKey != null)
                {
                    text = EncryptionOfSessionData.DecryptString(text, encryptionKey);
                }

                var result = JsonConvert.DeserializeObject<T>(text, Serializer);
                if (result != null) // Deserializing an empty string would return null, which can happen (and DID HAPPEN SEVERAL TIMES in practice) when a file becomes corrupted.
                {
                    return result;
                }
            }
        }
        catch (Exception e)
        {
            XYVRLogging.ErrorWriteLine(typeof(Scaffolding), e);
            XYVRLogging.WriteLine(typeof(Scaffolding), "Failed to read file.");
            if (tableName != null)
            {
                XYVRLogging.WriteLine(typeof(Scaffolding), "Will try to read from SQLite instead.");
            }
        }

        if (tableName != null)
        {
            var sqlResult = _sqlite.GetString(tableName);
            if (sqlResult != null)
            {
                return JsonConvert.DeserializeObject<T>(sqlResult, Serializer)!;
            }
        }

        return defaultGen();
    }

    private static async Task SaveTo(object element, string fileName, string? tableName, string? encryptionKey = null)
    {
        EnsureFolderCreated();
        
        // JSON files are intentionally stored indented, so that it's possible to do a readable text diff on it.
        var serialized = JsonConvert.SerializeObject(element, Formatting.Indented, Serializer);
        if (encryptionKey != null)
        {
            serialized = EncryptionOfSessionData.EncryptString(serialized, encryptionKey);
        }
        
        // Written to a temporary file first, so that a full disk or being killed mid-write does not corrupt the data that already exists.
        await XYVRFiles.WriteAllTextSafelyAsync(fileName, serialized, Encoding);
        if (tableName != null)
        {
            _sqlite.SetString(tableName, serialized);
        }
    }

    /// For the Join button of a server from a server file, where the user's own file names the protocol.
    public static void DANGER_OpenJoinUrl(string url)
    {
        if (ServerFile.JoinUrlOrNull(url) == null) throw new Exception("Not a join URL. This must be caught by the caller, not here!");

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            // SECURITY: URL is an argument to xdg-open. Do not modify the code to pass it to a shell.
            Process.Start("xdg-open", [url]);
        }
    }

    public static void DANGER_OpenUrl(string url)
    {
        var isHttp = url.ToLowerInvariant().StartsWith("https://") || url.ToLowerInvariant().StartsWith("http://");
        if (!isHttp) throw new Exception("URL must be HTTP or HTTPS. This must be caught by the caller, not here!");

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            Process.Start(new ProcessStartInfo
            {
                // SECURITY: Don't allow any URL here. Otherwise, this can cause a RCE.
                FileName = url,
                UseShellExecute = true
            });
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            // SECURITY: URL is an argument to xdg-open. Do not modify the code to pass it to the shell or something, that would enable possible RCEs.
            Process.Start("xdg-open", url);
        }
    }

    public static string RandomUID__NotCryptographicallySecure()
    {
        var randomBytes = new byte[32];
        using (var rng = RandomNumberGenerator.Create())
        {
            rng.GetBytes(randomBytes);
        }
        
        using (var sha256 = SHA256.Create())
        {
            var hashBytes = sha256.ComputeHash(randomBytes);
            return Convert.ToHexString(hashBytes).ToLowerInvariant();
        }
    }

    public static Func<Task<string>> ResoniteUIDLateInitializerFn()
    {
        return async () => await GetOrCreateResoniteUID();
    }

    public static async Task WriteToResponseCollectionFile(ResponseCollectionTrail trail)
    {
        // Caution: Can be called by different threads.

        await DataCollectionFileLock.WaitAsync();
        try
        {
            EnsureFolderCreated();
            var jsonLine = SerializeAsSingleLine(trail);
            await File.AppendAllTextAsync(ResponseCollectionFilePath, jsonLine + Environment.NewLine, Encoding.UTF8);
        }
        finally
        {
            DataCollectionFileLock.Release();
        }
    }

    private static void EnsureFolderCreated()
    {
        if (_folderCreated) return;
        
        Directory.CreateDirectory(SavePath());
        _folderCreated = true;
    }

    private static string SerializeAsSingleLine(ResponseCollectionTrail trail)
    {
        return JsonConvert.SerializeObject(trail, Formatting.None, Serializer);
    }

    public static void EnsureRegistryHasEncryptionKeyForSavingSessionData()
    {
        if (_encryptionKeyForSessionData != null) return;
        
        _encryptionKeyForSessionData = GetOrGenerateAndStoreEncryptionKeyInWindowsRegistry();
    }

    private static string GetOrGenerateAndStoreEncryptionKeyInWindowsRegistry()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            const string registryKeyPath = @"SOFTWARE\XYVR";
            const string registryValueName = "SessionDataEncryptionKey";

            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(registryKeyPath, writable: false))
                {
                    if (key?.GetValue(registryValueName) is string existingKey && !string.IsNullOrEmpty(existingKey))
                    {
                        // Key exists, return it
                        return existingKey;
                    }
                }

                // Key doesn't exist, generate a new one
                var newEncryptionKey = EncryptionOfSessionData.GenerateEncryptionKey();

                // Create/open the registry key for writing
                using (var key = Registry.CurrentUser.CreateSubKey(registryKeyPath))
                {
                    key.SetValue(registryValueName, newEncryptionKey, RegistryValueKind.String);
                }

                return newEncryptionKey;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to access or create encryption key in registry: {ex.Message}", ex);
            }
        }
        else
        {
            var configDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "XYVR");
            var keyFilePath = Path.Combine(configDir, "session-encryption.key");
    
            try
            {
                if (File.Exists(keyFilePath))
                {
                    var existingKey = File.ReadAllText(keyFilePath);
                    if (!string.IsNullOrEmpty(existingKey))
                    {
                        return existingKey;
                    }
                }

                var newEncryptionKey = EncryptionOfSessionData.GenerateEncryptionKey();
        
                Directory.CreateDirectory(configDir);
        
                File.WriteAllText(keyFilePath, newEncryptionKey);
        
                if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux) || RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                {
                    File.SetUnixFileMode(keyFilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }
        
                return newEncryptionKey;
            }
            catch (Exception ex)
            {
                throw new Exception($"Failed to access or create encryption key file: {ex.Message}", ex);
            }
        }
    }

    public static void OpenDatabase()
    {
        if (_pathLateInit == null) throw new InvalidOperationException("OpenDatabase() called before initialization");
        if (_sqlite != null) throw new InvalidOperationException("Database already open");

        _sqlite = new XYVRSqliteContainer(Path.Combine(_pathLateInit, "xyvr.sqlite.db"));
        _sqlite.Open();
        _sqlite.CreateSingularStringStorageTableIfNotExists(IndividualsTableName);
        _sqlite.CreateSingularStringStorageTableIfNotExists(PreferencesTableName);
    }

    public static void CloseDatabase()
    {
        if (_sqlite == null) throw new InvalidOperationException("Database not open");
        
        _sqlite.Close();
        _sqlite = null;
    }
}