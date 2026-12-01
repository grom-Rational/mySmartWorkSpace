using System.IO;
using System.Net.Http;
using System.Text.Json;
using MySmartWorkSpace.Core.Ports;

namespace MySmartWorkSpace.App.Browser;

/// <summary>Downloads a file with the cookies of a browser session (shared by the visible browser and plugin browsers).</summary>
internal static class BrowserDownloads
{
    /// <param name="session">Returns the browser's cookies (DevTools <c>Network.getAllCookies</c> JSON) and its user agent; runs on the browser's thread.</param>
    public static async Task<DownloadedFile> DownloadAsync(string url, Func<Task<(string CookiesJson, string UserAgent)>> session, long maxBytes, CancellationToken ct)
    {
        var uri = new Uri(url, UriKind.Absolute);
        if (uri.IsFile)
        {
            return new DownloadedFile(url, Path.GetFileName(uri.LocalPath), null, await File.ReadAllBytesAsync(uri.LocalPath, ct));
        }

        // Copy the browser's cookies (all domains, so SSO redirects work) into a private HttpClient.
        var (cookiesJson, userAgent) = await session();
        var jar = new System.Net.CookieContainer();
        using (var doc = JsonDocument.Parse(cookiesJson))
        {
            foreach (var c in doc.RootElement.GetProperty("cookies").EnumerateArray())
            {
                try
                {
                    jar.Add(new System.Net.Cookie(
                        c.GetProperty("name").GetString()!,
                        c.GetProperty("value").GetString() ?? string.Empty,
                        c.GetProperty("path").GetString() ?? "/",
                        c.GetProperty("domain").GetString()!));
                }
                catch (System.Net.CookieException)
                {
                    // values with characters .NET rejects are irrelevant for downloads
                }
            }
        }

        using var handler = new HttpClientHandler { CookieContainer = jar, UseCookies = true, AllowAutoRedirect = true };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
        using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Download failed: HTTP {(int)response.StatusCode} {response.ReasonPhrase} ({uri.Host}).");
        }

        var contentType = response.Content.Headers.ContentType?.MediaType;
        if (response.Content.Headers.ContentLength > maxBytes)
        {
            throw new InvalidOperationException($"File is larger than {maxBytes / 1024 / 1024} MB.");
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        if (contentType is "text/html")
        {
            throw new InvalidOperationException("The server returned a web page instead of the file (not signed in, or downloads are blocked for this file).");
        }

        var name = response.Content.Headers.ContentDisposition?.FileNameStar
            ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"')
            ?? Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
        return new DownloadedFile(url, name, contentType, bytes);
    }
}
