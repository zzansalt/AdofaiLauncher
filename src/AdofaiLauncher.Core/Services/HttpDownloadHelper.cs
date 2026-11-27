using AdofaiLauncher.Core.Localization;
using AdofaiLauncher.Core.Models;

namespace AdofaiLauncher.Core.Services;

public static class HttpDownloadHelper
{
    public static async Task DownloadFileAsync(
        HttpClient httpClient,
        string url,
        string destinationPath,
        string operationName,
        IProgress<DownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        progress?.Report(new DownloadProgress(operationName, 0, null, CoreStrings.T("Connecting...", "다운로드 연결 중...")));

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("AdofaiLauncher/0.1");
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;
        await using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var fileStream = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        var buffer = new byte[81920];
        long totalRead = 0;
        int read;
        while ((read = await contentStream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            totalRead += read;
            progress?.Report(new DownloadProgress(operationName, totalRead, totalBytes, CoreStrings.T("Downloading...", "다운로드 중...")));
        }

        progress?.Report(new DownloadProgress(operationName, totalRead, totalBytes ?? totalRead, CoreStrings.T("Download complete", "다운로드 완료")));
    }
}
