using PuppeteerSharp;

namespace HemFoundation.Services.HemSampark
{
    /// <summary>
    /// The Chromium that makes HEM Sampark PDFs. Nothing has to be set up on the
    /// server: it is downloaded once into App_Data\Chromium (publish does not
    /// remove App_Data), in the background at start-up or on the first PDF.
    /// A copy in the older {ContentRoot}\Chromium folder is used too.
    /// </summary>
    public static class HemSamparkBrowser
    {
        private static readonly SemaphoreSlim _downloadLock = new(1, 1);

        public static string AppDataFolder(string contentRoot) =>
            Path.Combine(contentRoot, "App_Data", "Chromium");

        private static IEnumerable<string> Folders(string contentRoot) => new[]
        {
            AppDataFolder(contentRoot),
            Path.Combine(contentRoot, "Chromium")
        };

        /// <summary>Path of a downloaded Chromium, or null.</summary>
        public static string? FindDownloaded(string contentRoot)
        {
            foreach (var folder in Folders(contentRoot))
            {
                try
                {
                    if (!Directory.Exists(folder)) continue;
                    var path = new BrowserFetcher(new BrowserFetcherOptions { Path = folder })
                        .GetInstalledBrowsers()
                        .Select(b => b.GetExecutablePath())
                        .FirstOrDefault(File.Exists);
                    if (path != null) return path;
                }
                catch
                {
                    // unreadable folder: try the next one
                }
            }
            return null;
        }

        /// <summary>
        /// Returns a downloaded Chromium, downloading it into App_Data\Chromium
        /// when there is none. Returns null (and logs) when the download fails,
        /// for example when the server has no internet.
        /// </summary>
        public static async Task<string?> EnsureAsync(string contentRoot, ILogger? logger)
        {
            var found = FindDownloaded(contentRoot);
            if (found != null) return found;

            await _downloadLock.WaitAsync();
            try
            {
                found = FindDownloaded(contentRoot);
                if (found != null) return found;

                var folder = AppDataFolder(contentRoot);
                Directory.CreateDirectory(folder);
                logger?.LogInformation("HEM Sampark: downloading Chromium for PDFs into {Folder}", folder);
                var installed = await new BrowserFetcher(new BrowserFetcherOptions { Path = folder }).DownloadAsync();
                var path = installed.GetExecutablePath();
                logger?.LogInformation("HEM Sampark: Chromium ready at {Path}", path);
                return File.Exists(path) ? path : null;
            }
            catch (Exception ex)
            {
                logger?.LogError(ex, "HEM Sampark: Chromium could not be downloaded (PDFs need it once; check the server's internet access)");
                return null;
            }
            finally
            {
                _downloadLock.Release();
            }
        }
    }
}
