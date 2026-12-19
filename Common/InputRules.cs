using System.Text.RegularExpressions;

namespace HemFoundation.Common
{
    /// <summary>
    /// Shared checks for what people type in the public forms, so a mobile
    /// number holds only digits and a name holds no special characters.
    /// Letters of any language (Hindi included) are allowed in names.
    /// </summary>
    public static class InputRules
    {
        // Letters (any script, with their marks), spaces, and . ' - inside a name.
        private static readonly Regex PersonName = new(@"^[\p{L}\p{M}][\p{L}\p{M} .'\-]*$", RegexOptions.Compiled);
        // Organisation / school / branch names may also have digits and & , ( ) /
        private static readonly Regex OrgName = new(@"^[\p{L}\p{M}\p{Nd}][\p{L}\p{M}\p{Nd} .,'&()/\-]*$", RegexOptions.Compiled);
        private static readonly Regex Place = new(@"^[\p{L}\p{M}][\p{L}\p{M} .\-]*$", RegexOptions.Compiled);
        private static readonly Regex Email = new(@"^[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}$", RegexOptions.Compiled);
        private static readonly Regex ShortCode = new(@"^[\p{L}\p{M}\p{Nd} \-/]*$", RegexOptions.Compiled);
        private static readonly Regex Mobile = new(@"^[6-9]\d{9}$", RegexOptions.Compiled);

        /// <summary>
        /// A 10-digit Indian mobile number: spaces and dashes are removed and
        /// a leading +91 / 91 / 0 is dropped. Null when it is not a valid number.
        /// </summary>
        public static string? NormalizeMobile(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return null;
            var v = value.Trim().Replace(" ", "").Replace("-", "");
            if (v.StartsWith("+91")) v = v[3..];
            else if (v.Length == 12 && v.StartsWith("91")) v = v[2..];
            else if (v.Length == 11 && v.StartsWith("0")) v = v[1..];
            return Mobile.IsMatch(v) ? v : null;
        }

        public static bool IsPersonName(string? v, int max = 60) =>
            !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= max && PersonName.IsMatch(v.Trim());

        public static bool IsOrgName(string? v, int max = 150) =>
            !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= max && OrgName.IsMatch(v.Trim());

        public static bool IsPlace(string? v, int max = 80) =>
            !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= max && Place.IsMatch(v.Trim());

        public static bool IsEmail(string? v) =>
            !string.IsNullOrWhiteSpace(v) && v.Trim().Length <= 150 && Email.IsMatch(v.Trim());

        public static bool IsPincode(string? v) =>
            !string.IsNullOrWhiteSpace(v) && Regex.IsMatch(v.Trim(), @"^[1-9]\d{5}$");

        public static bool IsShortCode(string? v, int max = 30) =>
            v == null || (v.Trim().Length <= max && ShortCode.IsMatch(v.Trim()));

        /// <summary>Free text such as an address: no angle brackets (no HTML / script).</summary>
        public static bool IsSafeText(string? v, int max = 300) =>
            v == null || (v.Length <= max && v.IndexOfAny(new[] { '<', '>' }) < 0);
    }
}
