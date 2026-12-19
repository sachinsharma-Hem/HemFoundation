using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Memory;

namespace HemFoundation.Services.Security
{
    /// <summary>
    /// Self-hosted picture captcha for the public login / forgot-password /
    /// registration forms. No outside service or key is needed.
    ///
    /// The picture is an SVG drawn from line strokes (no text in it), with each
    /// letter tilted and shaken, and noise lines over it. The answer is not kept
    /// anywhere readable: the token carries an expiry and a random value, signed
    /// together with the answer (HMAC). A token can be used at most twice and
    /// only within 10 minutes (the second use is for "log out the other device
    /// and log in here").
    ///
    /// Settings (appsettings.json, optional):
    ///   "Captcha": { "Enabled": true, "Secret": "..." }
    /// Without a Secret, JwtSettings:Secret is used to sign.
    /// </summary>
    public class CaptchaService
    {
        private const string Chars = "23456789ACDEFHJKLMNPRTUVWXY";
        private const int Length = 5;
        private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
        private const int MaxUses = 2;

        private readonly byte[] _key;
        private readonly IMemoryCache _cache;
        private readonly bool _enabled;

        public CaptchaService(IConfiguration config, IMemoryCache cache)
        {
            _cache = cache;
            _enabled = config.GetValue("Captcha:Enabled", true);
            var secret = config["Captcha:Secret"];
            if (string.IsNullOrWhiteSpace(secret)) secret = config["JwtSettings:Secret"];
            if (string.IsNullOrWhiteSpace(secret))
            {
                // No secret configured: a random one for this run (tokens end at restart).
                secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            }
            _key = SHA256.HashData(Encoding.UTF8.GetBytes("hem-captcha:" + secret));
        }

        public bool Enabled => _enabled;

        public (string Token, string Image) Create()
        {
            var code = new char[Length];
            for (int i = 0; i < Length; i++) code[i] = Chars[RandomNumberGenerator.GetInt32(Chars.Length)];
            var answer = new string(code);

            long expires = DateTimeOffset.UtcNow.Add(Lifetime).ToUnixTimeSeconds();
            string nonce = Base64Url(RandomNumberGenerator.GetBytes(12));
            string head = expires.ToString(CultureInfo.InvariantCulture) + "." + nonce;
            string token = head + "." + Sign(head, answer);

            string svg = Draw(answer);
            string image = "data:image/svg+xml;base64," + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));
            return (token, image);
        }

        /// <summary>Checks the typed code (letters in any case, spaces ignored).</summary>
        public bool Verify(string? token, string? typed, out string message)
        {
            message = "";
            if (!_enabled) return true;

            if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(typed))
            {
                message = "Please type the characters shown in the picture.";
                return false;
            }

            var parts = token.Split('.');
            if (parts.Length != 3 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var expires))
            {
                message = "The picture code has expired. Please type the new one.";
                return false;
            }

            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > expires)
            {
                message = "The picture code has expired. Please type the new one.";
                return false;
            }

            string answer = new string(typed.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();
            string head = parts[0] + "." + parts[1];
            var expected = Encoding.ASCII.GetBytes(Sign(head, answer));
            var given = Encoding.ASCII.GetBytes(parts[2]);
            if (expected.Length != given.Length || !CryptographicOperations.FixedTimeEquals(expected, given))
            {
                message = "The picture code is not correct. Please try again.";
                return false;
            }

            // Each token works at most twice.
            var counter = _cache.GetOrCreate("captcha:" + parts[1], e =>
            {
                e.AbsoluteExpirationRelativeToNow = Lifetime + TimeSpan.FromMinutes(1);
                return new UseCounter();
            })!;
            if (Interlocked.Increment(ref counter.Uses) > MaxUses)
            {
                message = "The picture code has already been used. Please type the new one.";
                return false;
            }
            return true;
        }

        private sealed class UseCounter { public int Uses; }

        private string Sign(string head, string answer)
        {
            using var h = new HMACSHA256(_key);
            return Base64Url(h.ComputeHash(Encoding.UTF8.GetBytes(head + "|" + answer)));
        }

        private static string Base64Url(byte[] b) =>
            Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        // ------------------------------------------------------------------
        // Drawing: every letter is a few strokes on a 4 x 6 grid.
        // ------------------------------------------------------------------
        private static readonly Dictionary<char, float[][]> Strokes = new()
        {
            ['2'] = new[] { new float[] { 0, 1, 1, 0, 3, 0, 4, 1, 4, 2, 0, 6, 4, 6 } },
            ['3'] = new[] { new float[] { 0, 0, 4, 0, 2, 2.5f, 3, 2.5f, 4, 3.5f, 4, 5, 3, 6, 1, 6, 0, 5 } },
            ['4'] = new[] { new float[] { 3, 6, 3, 0, 0, 4, 4, 4 } },
            ['5'] = new[] { new float[] { 4, 0, 0, 0, 0, 2.5f, 3, 2.5f, 4, 3.5f, 4, 5, 3, 6, 0, 6 } },
            ['6'] = new[] { new float[] { 3.5f, 0, 1, 0, 0, 1.5f, 0, 5, 1, 6, 3, 6, 4, 5, 4, 3.6f, 3, 2.8f, 0, 2.8f } },
            ['7'] = new[] { new float[] { 0, 0, 4, 0, 1.5f, 6 } },
            ['8'] = new[] { new float[] { 1, 0, 3, 0, 4, 1, 4, 2, 3, 3, 1, 3, 0, 2, 0, 1, 1, 0 },
                            new float[] { 1, 3, 0, 4, 0, 5, 1, 6, 3, 6, 4, 5, 4, 4, 3, 3 } },
            ['9'] = new[] { new float[] { 4, 3.2f, 1, 3.2f, 0, 2.5f, 0, 1, 1, 0, 3, 0, 4, 1, 4, 4.5f, 2.5f, 6, 0.5f, 6 } },
            ['A'] = new[] { new float[] { 0, 6, 2, 0, 4, 6 }, new float[] { 0.8f, 3.8f, 3.2f, 3.8f } },
            ['C'] = new[] { new float[] { 4, 1, 3, 0, 1, 0, 0, 1, 0, 5, 1, 6, 3, 6, 4, 5 } },
            ['D'] = new[] { new float[] { 0, 0, 0, 6, 2.5f, 6, 4, 4.5f, 4, 1.5f, 2.5f, 0, 0, 0 } },
            ['E'] = new[] { new float[] { 4, 0, 0, 0, 0, 6, 4, 6 }, new float[] { 0, 3, 3, 3 } },
            ['F'] = new[] { new float[] { 4, 0, 0, 0, 0, 6 }, new float[] { 0, 3, 3, 3 } },
            ['H'] = new[] { new float[] { 0, 0, 0, 6 }, new float[] { 4, 0, 4, 6 }, new float[] { 0, 3, 4, 3 } },
            ['J'] = new[] { new float[] { 1, 0, 4, 0 }, new float[] { 3, 0, 3, 5, 2, 6, 1, 6, 0, 5 } },
            ['K'] = new[] { new float[] { 0, 0, 0, 6 }, new float[] { 4, 0, 0, 3.5f }, new float[] { 1.3f, 2.7f, 4, 6 } },
            ['L'] = new[] { new float[] { 0, 0, 0, 6, 4, 6 } },
            ['M'] = new[] { new float[] { 0, 6, 0, 0, 2, 3, 4, 0, 4, 6 } },
            ['N'] = new[] { new float[] { 0, 6, 0, 0, 4, 6, 4, 0 } },
            ['P'] = new[] { new float[] { 0, 6, 0, 0, 3, 0, 4, 1, 4, 2, 3, 3, 0, 3 } },
            ['R'] = new[] { new float[] { 0, 6, 0, 0, 3, 0, 4, 1, 4, 2, 3, 3, 0, 3 }, new float[] { 2, 3, 4, 6 } },
            ['T'] = new[] { new float[] { 0, 0, 4, 0 }, new float[] { 2, 0, 2, 6 } },
            ['U'] = new[] { new float[] { 0, 0, 0, 5, 1, 6, 3, 6, 4, 5, 4, 0 } },
            ['V'] = new[] { new float[] { 0, 0, 2, 6, 4, 0 } },
            ['W'] = new[] { new float[] { 0, 0, 1, 6, 2, 2.5f, 3, 6, 4, 0 } },
            ['X'] = new[] { new float[] { 0, 0, 4, 6 }, new float[] { 4, 0, 0, 6 } },
            ['Y'] = new[] { new float[] { 0, 0, 2, 3, 4, 0 }, new float[] { 2, 3, 2, 6 } },
        };

        private static double Rand(double min, double max) =>
            min + RandomNumberGenerator.GetInt32(0, 10001) / 10000.0 * (max - min);

        private static string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

        private static string Draw(string answer)
        {
            const int W = 170, H = 54;
            var sb = new StringBuilder();
            sb.Append($"<svg xmlns='http://www.w3.org/2000/svg' width='{W}' height='{H}' viewBox='0 0 {W} {H}'>");
            int hue = RandomNumberGenerator.GetInt32(0, 360);
            sb.Append($"<defs><linearGradient id='g' x1='0' y1='0' x2='1' y2='1'><stop offset='0' stop-color='hsl({hue},60%,95%)'/><stop offset='1' stop-color='hsl({(hue + 60) % 360},60%,90%)'/></linearGradient></defs>");
            sb.Append($"<rect width='{W}' height='{H}' rx='8' fill='url(#g)'/>");

            // Background dots and curves.
            for (int i = 0; i < 40; i++)
                sb.Append($"<circle cx='{F(Rand(0, W))}' cy='{F(Rand(0, H))}' r='{F(Rand(0.6, 1.8))}' fill='hsl({RandomNumberGenerator.GetInt32(0, 360)},50%,55%)' opacity='.45'/>");
            for (int i = 0; i < 4; i++)
                sb.Append($"<path d='M{F(Rand(0, 20))} {F(Rand(5, H - 5))} C{F(Rand(30, 70))} {F(Rand(0, H))} {F(Rand(90, 140))} {F(Rand(0, H))} {F(Rand(150, W))} {F(Rand(5, H - 5))}' stroke='hsl({RandomNumberGenerator.GetInt32(0, 360)},45%,55%)' stroke-width='{F(Rand(0.8, 1.6))}' fill='none' opacity='.6'/>");

            // Letters.
            double slot = (W - 20) / (double)answer.Length;
            for (int i = 0; i < answer.Length; i++)
            {
                double sx = Rand(4.2, 5.4), sy = Rand(5.0, 6.0);
                double cx = 10 + slot * i + slot / 2 + Rand(-3, 3);
                double cy = H / 2.0 + Rand(-4, 4);
                double angle = Rand(-0.32, 0.32);
                double cos = Math.Cos(angle), sin = Math.Sin(angle);
                string color = $"hsl({RandomNumberGenerator.GetInt32(0, 360)},65%,{RandomNumberGenerator.GetInt32(22, 36)}%)";
                double width = Rand(2.2, 3.1);

                foreach (var stroke in Strokes[answer[i]])
                {
                    sb.Append("<path d='");
                    for (int p = 0; p < stroke.Length; p += 2)
                    {
                        double x = (stroke[p] - 2 + Rand(-0.22, 0.22)) * sx;
                        double y = (stroke[p + 1] - 3 + Rand(-0.22, 0.22)) * sy;
                        double rx = cx + x * cos - y * sin;
                        double ry = cy + x * sin + y * cos;
                        sb.Append(p == 0 ? "M" : " L").Append(F(rx)).Append(' ').Append(F(ry));
                    }
                    sb.Append($"' stroke='{color}' stroke-width='{F(width)}' fill='none' stroke-linecap='round' stroke-linejoin='round'/>");
                }
            }

            // Lines over the letters.
            for (int i = 0; i < 3; i++)
                sb.Append($"<path d='M0 {F(Rand(8, H - 8))} Q{F(W / 2.0)} {F(Rand(0, H))} {W} {F(Rand(8, H - 8))}' stroke='hsl({RandomNumberGenerator.GetInt32(0, 360)},40%,40%)' stroke-width='{F(Rand(0.9, 1.4))}' fill='none' opacity='.55'/>");

            sb.Append("</svg>");
            return sb.ToString();
        }
    }
}
