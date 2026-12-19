using System.Security.Cryptography;
using System.Text;

namespace HemFoundation.Services.HemSampark
{
    /// <summary>
    /// Share links for HEM Sampark publications: /hem-sampark/share/{id}/{token}.
    /// The token is an HMAC of the id, so only links handed out by the app open
    /// a publication (ids cannot simply be counted up). The public page still
    /// shows a publication only while it is published and its date has come.
    /// </summary>
    public class HemSamparkShare
    {
        private readonly byte[] _key;

        public HemSamparkShare(IConfiguration config)
        {
            var secret = config["HemSampark:ShareSecret"];
            if (string.IsNullOrWhiteSpace(secret)) secret = config["JwtSettings:Secret"];
            if (string.IsNullOrWhiteSpace(secret)) secret = "hem-sampark-share";
            _key = Encoding.UTF8.GetBytes("hem-sampark-share|" + secret);
        }

        public string Token(int id)
        {
            using var h = new HMACSHA256(_key);
            var hash = h.ComputeHash(Encoding.UTF8.GetBytes("publication:" + id));
            return Convert.ToBase64String(hash, 0, 9).Replace('+', '-').Replace('/', '_');
        }

        public bool IsValid(int id, string? token) =>
            !string.IsNullOrEmpty(token) &&
            CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Token(id)), Encoding.ASCII.GetBytes(token));

        /// <summary>Relative share URL; the page makes it absolute for sharing.</summary>
        public string Url(int id) => $"/hem-sampark/share/{id}/{Token(id)}";
    }
}
