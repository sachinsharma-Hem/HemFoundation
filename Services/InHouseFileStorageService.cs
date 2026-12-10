using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;

namespace HemFoundation.Services
{
    public class InHouseFileStorageService : IFileStorageService
    {
        private readonly IConfiguration _configuration;
        private readonly IHttpClientFactory _httpClientFactory;

        private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".gif", ".webp",
            ".pdf", ".docx", ".doc", ".xls", ".xlsx", ".csv",
            ".pptx", ".txt", ".mp3", ".wav", ".aac",
            ".mp4", ".mov", ".avi", ".webm"
        };

        public InHouseFileStorageService(
            IConfiguration configuration,
            IHttpClientFactory httpClientFactory)
        {
            _configuration = configuration;
            _httpClientFactory = httpClientFactory;
        }

        public async Task<FileUploadResult?> UploadAsync(
            IFormFile file,
            string folderPath)
        {
            if (file == null || file.Length <= 0)
                throw new ArgumentException("Invalid file.");

            const long maxFileSize = 100L * 1024 * 1024;
            if (file.Length > maxFileSize)
                throw new InvalidOperationException("File exceeds the 100MB limit.");

            var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (string.IsNullOrEmpty(extension) || !AllowedExtensions.Contains(extension))
                throw new InvalidOperationException("Invalid or unsupported file format.");

            if (!await HasValidFileHeaderAsync(file, extension))
                throw new InvalidOperationException("File content does not match the allowed file format.");

            string uploadUrl = _configuration["FileSettings:InHouseUploadUrl"]
                ?? throw new Exception("InHouseUploadUrl is not configured.");

            string safeFolderPath = string.IsNullOrWhiteSpace(folderPath)
                ? "Uploads"
                : folderPath.Trim().TrimStart('/', '\\');

            var safeOriginalName = Path.GetFileName(file.FileName);

            using var content = new MultipartFormDataContent();
            await using var fileStream = file.OpenReadStream();
            using var streamContent = new StreamContent(fileStream);

            streamContent.Headers.ContentType =
                new MediaTypeHeaderValue(file.ContentType ?? "application/octet-stream");

            content.Add(streamContent, "file", safeOriginalName);
            content.Add(new StringContent(safeFolderPath), "folderPath");

            using var request = new HttpRequestMessage(HttpMethod.Post, uploadUrl)
            {
                Content = content
            };
            AddSecurityHeaders(request, safeFolderPath, safeOriginalName);

            var client = _httpClientFactory.CreateClient("InHouseFileStorage");
            var response = await client.SendAsync(request);

            if (!response.IsSuccessStatusCode)
            {
                var error = await response.Content.ReadAsStringAsync();
                throw new Exception($"File upload failed ({(int)response.StatusCode}). {error}");
            }

            var result = await response.Content.ReadFromJsonAsync<FileUploadResult>();

            if (result == null || !result.success)
            {
                throw new Exception(
                    result?.message ?? "In-house file server returned unsuccessful response.");
            }

            return result;
        }

        public async Task<FileDownloadResult?> DownloadAsync(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return null;

            string downloadUrl = _configuration["FileSettings:BaseUrl"]
                ?? throw new Exception("BaseUrl is not configured.");

            var normalizedPath = filePath.StartsWith('/') ? filePath : "/" + filePath;
            var url = $"{downloadUrl.TrimEnd('/')}{normalizedPath}";

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            AddSecurityHeaders(request, normalizedPath, Path.GetFileName(normalizedPath));

            var client = _httpClientFactory.CreateClient("InHouseFileStorage");
            var response = await client.SendAsync(request);

            if (!response.IsSuccessStatusCode)
                return null;

            var bytes = await response.Content.ReadAsByteArrayAsync();
            var contentType = response.Content.Headers.ContentType?.ToString()
                ?? "application/octet-stream";
            var fileName = Path.GetFileName(filePath);

            return new FileDownloadResult
            {
                FileBytes = bytes,
                ContentType = contentType,
                FileName = fileName
            };
        }

        public async Task<bool> DeleteAsync(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return false;

            string deleteUrl = _configuration["FileSettings:InHouseDeleteUrl"]
                ?? throw new Exception("InHouseDeleteUrl is not configured.");

            var url = $"{deleteUrl}?filePath={Uri.EscapeDataString(filePath)}";

            using var request = new HttpRequestMessage(HttpMethod.Delete, url);
            AddSecurityHeaders(request, filePath, Path.GetFileName(filePath));

            var client = _httpClientFactory.CreateClient("InHouseFileStorage");
            var response = await client.SendAsync(request);

            return response.IsSuccessStatusCode;
        }

        private void AddSecurityHeaders(HttpRequestMessage request, string folderOrPath, string fileName)
        {
            string apiKey = _configuration["FileSettings:ApiKey"]
                ?? throw new Exception("File API Key is not configured.");
            string signingSecret = _configuration["FileSettings:SigningSecret"] ?? "";
            string clientDomain = _configuration["FileSettings:ClientDomain"] ?? "www.hemvirtues.in";

            request.Headers.Add("X-API-Key", apiKey);
            request.Headers.Add("X-Client-Domain", clientDomain);

            if (!string.IsNullOrWhiteSpace(signingSecret))
            {
                string timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
                string payloadToSign = $"{timestamp}:{folderOrPath}:{fileName}";
                using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(signingSecret));
                string signature = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(payloadToSign)));

                request.Headers.Add("X-Timestamp", timestamp);
                request.Headers.Add("X-Signature", signature);
            }
        }

        private static async Task<bool> HasValidFileHeaderAsync(IFormFile file, string extension)
        {
            await using var stream = file.OpenReadStream();
            var header = new byte[16];
            int bytesRead = await stream.ReadAsync(header.AsMemory(0, header.Length));
            if (bytesRead == 0) return false;

            // Block Windows PE ("MZ") and Linux ELF executables
            if (bytesRead >= 2 && header[0] == 0x4D && header[1] == 0x5A) return false;
            if (bytesRead >= 4 && header[0] == 0x7F && header[1] == 0x45 && header[2] == 0x4C && header[3] == 0x46) return false;

            return extension switch
            {
                ".jpg" or ".jpeg" => bytesRead >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF,
                ".png" => bytesRead >= 8 && header.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
                ".gif" => bytesRead >= 6 && (header.AsSpan(0, 6).SequenceEqual("GIF87a"u8) || header.AsSpan(0, 6).SequenceEqual("GIF89a"u8)),
                ".pdf" => bytesRead >= 5 && header.AsSpan(0, 5).SequenceEqual("%PDF-"u8),
                ".docx" or ".xlsx" or ".pptx" => bytesRead >= 4 && header.AsSpan(0, 4).SequenceEqual(new byte[] { 0x50, 0x4B, 0x03, 0x04 }),
                ".doc" or ".xls" => bytesRead >= 8 && header.AsSpan(0, 8).SequenceEqual(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }),
                ".txt" or ".csv" => !header.AsSpan(0, bytesRead).Contains((byte)0x00),
                _ => true
            };
        }
    }
}