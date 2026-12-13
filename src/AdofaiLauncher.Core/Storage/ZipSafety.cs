using System.IO.Compression;
using System.Security.Cryptography;
using AdofaiLauncher.Core.Localization;

namespace AdofaiLauncher.Core.Storage;

public static class ZipSafety
{
    public static void ExtractZipSafely(string zipPath, string destinationDirectory)
    {
        if (!File.Exists(zipPath))
            throw new FileNotFoundException(CoreStrings.T("ZIP file not found.", "ZIP 파일을 찾을 수 없습니다."), zipPath);

        Directory.CreateDirectory(destinationDirectory);
        var fullDestRoot = Path.GetFullPath(destinationDirectory);
        if (!fullDestRoot.EndsWith(Path.DirectorySeparatorChar))
            fullDestRoot += Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count == 0)
            throw new InvalidDataException(CoreStrings.T("ZIP archive is empty.", "ZIP 아카이브가 비어 있습니다."));

        ValidateArchiveEntries(archive, fullDestRoot);

        foreach (var entry in archive.Entries)
        {
            var destinationPath = GetSafeEntryPath(entry.FullName, fullDestRoot);
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(destinationPath);
                continue;
            }

            var parentDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            entry.ExtractToFile(destinationPath, overwrite: true);
        }
    }

    public static void ValidateArchiveEntries(ZipArchive archive, string fullDestRoot)
    {
        foreach (var entry in archive.Entries)
            _ = GetSafeEntryPath(entry.FullName, fullDestRoot);
    }

    public static string GetSafeEntryPath(string entryFullName, string fullDestRoot)
    {
        if (string.IsNullOrWhiteSpace(entryFullName))
            throw new InvalidDataException(CoreStrings.T("ZIP entry path is empty.", "ZIP 항목 경로가 비어 있습니다."));

        if (Path.IsPathRooted(entryFullName) || entryFullName.StartsWith('\\') || entryFullName.StartsWith('/'))
            throw new InvalidDataException(CoreStrings.T($"Unsafe absolute path in ZIP: {entryFullName}", $"안전하지 않은 절대 경로가 ZIP에 포함되어 있습니다: {entryFullName}"));

        var normalized = entryFullName.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        var fullPath = Path.GetFullPath(Path.Combine(fullDestRoot, normalized));

        if (!fullPath.StartsWith(fullDestRoot, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(fullPath + Path.DirectorySeparatorChar, fullDestRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(CoreStrings.T($"Path traversal (Zip-Slip) detected: {entryFullName}", $"경로 탈출(Zip-Slip)이 감지되었습니다: {entryFullName}"));
        }

        return fullPath;
    }

    public static string ComputeFileSha256(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static string ComputeStreamSha256(Stream stream)
    {
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);

        foreach (var subDir in Directory.GetDirectories(sourceDir))
            CopyDirectory(subDir, Path.Combine(destDir, Path.GetFileName(subDir)));
    }

    public static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }

    public static void ClearDirectoryContents(string directory)
    {
        if (Directory.Exists(directory))
        {
            foreach (var dir in Directory.GetDirectories(directory))
                Directory.Delete(dir, recursive: true);
            foreach (var file in Directory.GetFiles(directory))
                File.Delete(file);
        }

        Directory.CreateDirectory(directory);
    }

    public static bool IsMacOsMetadataPath(string rootDir, string filePath)
    {
        var relative = Path.GetRelativePath(rootDir, filePath);
        var segments = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return segments.Any(s => s.Equals("__MACOSX", StringComparison.OrdinalIgnoreCase) || s.StartsWith("._", StringComparison.Ordinal));
    }
}
