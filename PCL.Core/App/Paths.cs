using System;
using System.IO;
using System.Linq;
using PCL.Core.Utils.OS;
using Special = System.Environment.SpecialFolder;

namespace PCL.Core.App;

/// <summary>
/// Application global paths.<br/>
/// <b>NOTE</b>: The behaviors of all path strings depends on <see cref="Path"/> API provided by
/// .NET standard library. You should use <see cref="Path"/> and other APIs relative to it to process
/// any path string from this service, rather than concat paths manually.
/// </summary>
public static class Paths
{
    /// <summary>
    /// The default directory used for relative path combining.
    /// </summary>
    public static string DefaultDirectory => Basics.ExecutableDirectory;

    private static string _data;
    private static string _sharedData;
    private static string _sharedLocalData;
    private static string _temp;
    
    /// <summary>
    /// Per-instance data directory.
    /// </summary>
    public static string Data { get => _data; set => _data = value; }

    /// <summary>
    /// Shared synchronized data directory.
    /// </summary>
    public static string SharedData { get => _sharedData; set => _sharedData = value; }
    
    /// <summary>
    /// Shared synchronized data directory of old versions.<br/>
    /// Keep the value just for migration, DO NOT USE IT.
    /// </summary>
    public static string OldSharedData { get; set; }

    /// <summary>
    /// Shared local data directory, used to put some large files that can be released or downloaded back anytime.
    /// </summary>
    public static string SharedLocalData { get => _sharedLocalData; set => _sharedLocalData = value; }
    
    /// <summary>
    /// Temporary files directory (can be deleted anytime, except when the program is running).
    /// </summary>
    public static string Temp { get => _temp; set => _temp = value; }

    /// <summary>
    /// Get path string relative to a special folder.
    /// </summary>
    /// <param name="folder">the special folder</param>
    /// <param name="relative">the relative path</param>
    /// <returns>the path string relative to the special folder</returns>
    public static string GetSpecialPath(Special folder, string relative)
    {
        var folderPath = Environment.GetFolderPath(folder);
        return Path.Combine(folderPath, relative);
    }

    static Paths()
    {
#if DEBUG
        const string name = "PCL TCS Debug";
        const string legacyName = "PCLCE_Debug";
        const string oldName = ".PCLCEDebug";
#else
        const string name = "PCL TCS";
        const string legacyName = "PCLCE";
        const string oldName = ".PCLCE";
#endif
        // fill paths
        _data = Path.Combine(DefaultDirectory, "PCL");
        var defaultSharedData = GetSpecialPath(Special.ApplicationData, name);
        var defaultSharedLocalData = GetSpecialPath(Special.LocalApplicationData, name);
        var defaultTemp = Path.Combine(Path.GetTempPath(), name);
        _sharedData = defaultSharedData;
        _sharedLocalData = defaultSharedLocalData;
        _temp = defaultTemp;
        OldSharedData = GetSpecialPath(Special.ApplicationData, oldName);
#if DEBUG
        // read environment variables
        EnvironmentInterop.ReadVariable("PCL_PATH", ref _data);
        EnvironmentInterop.ReadVariable("PCL_PATH_SHARED", ref _sharedData);
        EnvironmentInterop.ReadVariable("PCL_PATH_LOCAL", ref _sharedLocalData);
        EnvironmentInterop.ReadVariable("PCL_PATH_TEMP", ref _temp);
#endif
        // 旧版本的数据目录叫 PCLCE，这里搬一次，避免升级后账号、皮肤和缓存丢失
        if (string.Equals(_sharedData, defaultSharedData, StringComparison.OrdinalIgnoreCase))
            MigrateDirectory(GetSpecialPath(Special.ApplicationData, legacyName), _sharedData);
        if (string.Equals(_sharedLocalData, defaultSharedLocalData, StringComparison.OrdinalIgnoreCase))
            MigrateDirectory(GetSpecialPath(Special.LocalApplicationData, legacyName), _sharedLocalData);
        if (string.Equals(_temp, defaultTemp, StringComparison.OrdinalIgnoreCase))
            MigrateDirectory(Path.Combine(Path.GetTempPath(), legacyName), _temp);
        // create directories
        Directory.CreateDirectory(_data);
        Directory.CreateDirectory(_sharedData);
        Directory.CreateDirectory(_sharedLocalData);
        Directory.CreateDirectory(_temp);
    }

    /// <summary>目录里是否有内容（不存在或为空都算没有）。</summary>
    private static bool HasData(string path)
    {
        try
        {
            return Directory.Exists(path) && Directory.EnumerateFileSystemEntries(path).Any();
        }
        catch
        {
            return false;
        }
    }

    /// <summary>把旧目录整个搬到新目录；新目录已经有内容时不动。</summary>
    private static void MigrateDirectory(string oldPath, string newPath)
    {
        try
        {
            if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase)) return;
            if (!HasData(oldPath)) return;
            if (HasData(newPath)) return;
            if (Directory.Exists(newPath)) Directory.Delete(newPath, true);
            Directory.Move(oldPath, newPath);
        }
        catch
        {
            // 迁移失败就按新目录继续，不阻塞启动
        }
    }
}
