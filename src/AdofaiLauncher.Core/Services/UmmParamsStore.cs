using System.Xml.Linq;

namespace AdofaiLauncher.Core.Services;

public static class UmmParamsStore
{
    public static string GetParamsXmlPath(string dataDirectoryPath) =>
        Path.Combine(dataDirectoryPath, "Managed", "UnityModManager", "Params.xml");

    public static Dictionary<string, bool> ReadEnabledStates(string dataDirectoryPath)
    {
        var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var path = GetParamsXmlPath(dataDirectoryPath);
        if (!File.Exists(path))
            return result;

        try
        {
            var doc = XDocument.Load(path);
            var modParams = doc.Root?.Element("ModParams");
            if (modParams is null)
                return result;

            foreach (var modEl in modParams.Elements("Mod"))
            {
                var id = modEl.Attribute("Id")?.Value;
                var enabledRaw = modEl.Attribute("Enabled")?.Value;
                if (!string.IsNullOrWhiteSpace(id) && bool.TryParse(enabledRaw, out var enabled))
                    result[id] = enabled;
            }
        }
        catch
        {
            // Return empty map if Params.xml is unreadable; caller preserves file until explicit write.
        }

        return result;
    }

    public static void WriteEnabledState(string dataDirectoryPath, string modId, bool enabled)
    {
        WriteEnabledStates(dataDirectoryPath, new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            [modId] = enabled
        });
    }

    public static void WriteEnabledStates(string dataDirectoryPath, IReadOnlyDictionary<string, bool> states)
    {
        var path = GetParamsXmlPath(dataDirectoryPath);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        XDocument doc;
        if (File.Exists(path))
        {
            try
            {
                doc = XDocument.Load(path);
                if (doc.Root is null)
                    doc = CreateEmptyDocument();
            }
            catch
            {
                doc = CreateEmptyDocument();
            }
        }
        else
        {
            doc = CreateEmptyDocument();
        }

        var root = doc.Root!;
        var modParams = root.Element("ModParams");
        if (modParams is null)
        {
            modParams = new XElement("ModParams");
            root.Add(modParams);
        }

        foreach (var (modId, enabled) in states)
        {
            var existing = modParams.Elements("Mod")
                .FirstOrDefault(e => string.Equals(e.Attribute("Id")?.Value, modId, StringComparison.OrdinalIgnoreCase));

            if (existing is null)
            {
                modParams.Add(new XElement("Mod",
                    new XAttribute("Id", modId),
                    new XAttribute("Enabled", enabled ? "true" : "false")));
            }
            else
            {
                existing.SetAttributeValue("Enabled", enabled ? "true" : "false");
            }
        }

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        doc.Save(tempPath);
        File.Move(tempPath, path, overwrite: true);
    }

    public static void ClearAllModStates(string dataDirectoryPath)
    {
        var path = GetParamsXmlPath(dataDirectoryPath);
        if (!File.Exists(path))
            return;

        try
        {
            var doc = XDocument.Load(path);
            var modParams = doc.Root?.Element("ModParams");
            if (modParams is null || !modParams.HasElements)
                return;

            modParams.RemoveAll();
            var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
            doc.Save(tempPath);
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            // Preserve unreadable Params.xml rather than corrupting UMM settings.
        }
    }

    public static void EnsureDefaultUiFont(string dataDirectoryPath, string fontName = "Malgun Gothic")
    {
        var path = GetParamsXmlPath(dataDirectoryPath);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        XDocument doc;
        if (File.Exists(path))
        {
            try { doc = XDocument.Load(path); if (doc.Root is null) doc = CreateEmptyDocument(); }
            catch { doc = CreateEmptyDocument(); }
        }
        else
        {
            doc = CreateEmptyDocument();
        }

        var root = doc.Root!;
        var fontEl = root.Element("UIFont");
        if (fontEl is null)
            root.Add(new XElement("UIFont", fontName));
        else if (string.IsNullOrWhiteSpace(fontEl.Value) || fontEl.Value.Equals("Arial", StringComparison.OrdinalIgnoreCase))
            fontEl.Value = fontName;

        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        doc.Save(tempPath);
        File.Move(tempPath, path, overwrite: true);
    }

    private static XDocument CreateEmptyDocument() =>
        new(new XDeclaration("1.0", "utf-8", null),
            new XElement("Param",
                new XElement("ModParams")));
}
