using System.Text.Json;
using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;
using AdofaiLauncher.Core.Storage;

namespace AdofaiLauncher.Core.Providers;

public interface IModCatalogProvider
{
    string SourceName { get; }
    Task<OperationResult<IReadOnlyList<ModCatalogItem>>> FetchCatalogAsync(
        string? catalogUrlOverride = null,
        CancellationToken cancellationToken = default);
}

public sealed class JsonModCatalogProvider : IModCatalogProvider
{
    private readonly HttpClient _httpClient;
    private readonly string _bundledCatalogPath;

    public JsonModCatalogProvider(HttpClient httpClient, string bundledCatalogPath)
    {
        _httpClient = httpClient;
        _bundledCatalogPath = bundledCatalogPath;
    }

    public string SourceName => "JSON Catalog";

    public async Task<OperationResult<IReadOnlyList<ModCatalogItem>>> FetchCatalogAsync(
        string? catalogUrlOverride = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            string json;
            string originLabel;

            if (!string.IsNullOrWhiteSpace(catalogUrlOverride))
            {
                var trimmed = catalogUrlOverride.Trim();
                if (File.Exists(trimmed))
                {
                    json = await File.ReadAllTextAsync(trimmed, cancellationToken);
                    originLabel = trimmed;
                }
                else
                {
                    json = await _httpClient.GetStringAsync(trimmed, cancellationToken);
                    originLabel = trimmed;
                }
            }
            else if (File.Exists(_bundledCatalogPath))
            {
                json = await File.ReadAllTextAsync(_bundledCatalogPath, cancellationToken);
                originLabel = CoreStrings.T("built-in catalog", "기본 내장 카탈로그");
            }
            else
            {
                return OperationResult<IReadOnlyList<ModCatalogItem>>.Fail(
                    CoreStrings.T("Could not find mod catalog file or URL.", "모드 카탈로그 파일이나 URL을 찾을 수 없습니다."));
            }

            var doc = JsonSerializer.Deserialize<ModCatalogDocument>(json, JsonStore.Options);
            if (doc is null || doc.Mods is null)
                return OperationResult<IReadOnlyList<ModCatalogItem>>.Fail(
                    CoreStrings.T("Invalid mod catalog JSON format.", "모드 카탈로그 JSON 형식이 올바르지 않습니다."));

            var normalized = doc.Mods
                .Where(m => !string.IsNullOrWhiteSpace(m.Id) && !string.IsNullOrWhiteSpace(m.Name))
                .ToList();

            return OperationResult<IReadOnlyList<ModCatalogItem>>.Ok(normalized,
                CoreStrings.T($"Loaded {normalized.Count} mods from {originLabel}.", $"{originLabel}에서 {normalized.Count}개의 모드를 불러왔습니다."));
        }
        catch (Exception ex)
        {
            return OperationResult<IReadOnlyList<ModCatalogItem>>.Fail(
                CoreStrings.T("Failed to load mod catalog.", "모드 카탈로그를 불러오지 못했습니다."), ex.Message);
        }
    }
}
