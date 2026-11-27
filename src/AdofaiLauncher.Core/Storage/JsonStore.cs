using System.Text.Json;
using AdofaiLauncher.Core.Localization;

namespace AdofaiLauncher.Core.Storage;

public static class JsonStore
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static T LoadOrDefault<T>(string path, int expectedMaxSchemaVersion, Func<T, int> getVersion, Func<T> createDefault)
    {
        if (!File.Exists(path))
            return createDefault();

        var json = File.ReadAllText(path);
        var model = JsonSerializer.Deserialize<T>(json, Options)
            ?? throw new InvalidDataException(CoreStrings.T(
                $"JSON file is empty or invalid: {Path.GetFileName(path)}",
                $"JSON 파일이 비어 있거나 잘못되었습니다: {Path.GetFileName(path)}"));

        var version = getVersion(model);
        if (version <= 0 || version > expectedMaxSchemaVersion)
            throw new InvalidDataException(CoreStrings.T(
                $"Unsupported schema version ({version}) in {Path.GetFileName(path)} (max supported: {expectedMaxSchemaVersion}).",
                $"지원하지 않는 스키마 버전({version})입니다. 파일: {Path.GetFileName(path)} (지원 최대 버전: {expectedMaxSchemaVersion})"));

        return model;
    }

    public static void SaveAtomic<T>(string path, T value)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(value, Options);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, path, overwrite: true);
    }
}
