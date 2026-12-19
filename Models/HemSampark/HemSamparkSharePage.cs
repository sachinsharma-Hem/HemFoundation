namespace HemFoundation.Models.HemSampark
{
    /// <summary>The public page a shared HEM Sampark link opens.</summary>
    public class HemSamparkSharePage
    {
        public bool Available { get; set; }
        public string Message { get; set; } = "";
        public string Title { get; set; } = "HEM Sampark";
        public string Date { get; set; } = "";
        public int IssueNumber { get; set; }
        public string? HeadingHi { get; set; }
        public string Summary { get; set; } = "";
        public string? MorningMantra { get; set; }
        public string? MorningMantraHi { get; set; }
        public string? ValuesInFocus { get; set; }
        public string? ValuesInFocusHi { get; set; }

        /// <summary>Absolute URLs (link previews in WhatsApp etc. need them).</summary>
        public string PageUrl { get; set; } = "";
        public string? ImageUrl { get; set; }
        public string? PdfUrl { get; set; }
        public string? DownloadUrl { get; set; }
        public string LogoUrl { get; set; } = "";
        public string LoginUrl { get; set; } = "/?samparkLogin=1";
    }
}
