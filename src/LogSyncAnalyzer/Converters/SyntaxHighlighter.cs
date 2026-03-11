using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace LogSyncAnalyzer.Converters
{
    /// <summary>
    /// Log detay panelinde XML, JSON, HTTP header ve anahtar kelimeleri
    /// renklendirilmiÅŸ olarak gÃ¶steren RichTextBox yardÄ±mcÄ±sÄ±.
    /// </summary>
    public static partial class SyntaxHighlighter
    {
        // ═══════════════════════════════════════════════
        // Renk Paletleri (VS Code Dark+ ve Light+ Standardı)
        // ═══════════════════════════════════════════════

        // Dark+ (Varsayılan)
        private static readonly SolidColorBrush d_XmlTagBrush = new(Color.FromRgb(0x56, 0x9C, 0xD6));    // Mavi
        private static readonly SolidColorBrush d_XmlAttrBrush = new(Color.FromRgb(0x9C, 0xDC, 0xFE));   // Açık Mavi
        private static readonly SolidColorBrush d_StringBrush = new(Color.FromRgb(0xCE, 0x91, 0x78));    // Turuncu
        private static readonly SolidColorBrush d_NumberBrush = new(Color.FromRgb(0xB5, 0xCE, 0xA8));    // Açık Yeşil
        private static readonly SolidColorBrush d_KeyBrush = new(Color.FromRgb(0x9C, 0xDC, 0xFE));       // Açık Mavi (JSON property)
        private static readonly SolidColorBrush d_BoolNullBrush = new(Color.FromRgb(0x56, 0x9C, 0xD6));  // Mavi
        private static readonly SolidColorBrush d_HeaderKeyBrush = new(Color.FromRgb(0x9C, 0xDC, 0xFE)); // Açık Mavi
        private static readonly SolidColorBrush d_UrlBrush = new(Color.FromRgb(0x37, 0x94, 0xFF));       // Link Mavisi
        private static readonly SolidColorBrush d_MethodBrush = new(Color.FromRgb(0xC5, 0x86, 0xC0));    // Mor
        private static readonly SolidColorBrush d_TimeBrush = new(Color.FromRgb(0x6A, 0x99, 0x55));      // Yorum Yeşili
        private static readonly SolidColorBrush d_SeparatorBrush = new(Color.FromRgb(0x80, 0x80, 0x80)); // Gri
        private static readonly SolidColorBrush d_DefaultBrush = new(Color.FromRgb(0xD4, 0xD4, 0xD4));   // Açık Gri

        // Light+
        private static readonly SolidColorBrush l_XmlTagBrush = new(Color.FromRgb(0x00, 0x00, 0xFF));    // Koyu Mavi
        private static readonly SolidColorBrush l_XmlAttrBrush = new(Color.FromRgb(0xFF, 0x00, 0x00));   // Kırmızı
        private static readonly SolidColorBrush l_StringBrush = new(Color.FromRgb(0xA3, 0x15, 0x15));    // Kahverengi
        private static readonly SolidColorBrush l_NumberBrush = new(Color.FromRgb(0x09, 0x86, 0x58));    // Koyu Yeşil
        private static readonly SolidColorBrush l_KeyBrush = new(Color.FromRgb(0xA3, 0x15, 0x15));       // Koyu Kırmızı (JSON property)
        private static readonly SolidColorBrush l_BoolNullBrush = new(Color.FromRgb(0x00, 0x00, 0xFF));  // Koyu Mavi
        private static readonly SolidColorBrush l_HeaderKeyBrush = new(Color.FromRgb(0xFF, 0x00, 0x00)); // Kırmızı
        private static readonly SolidColorBrush l_UrlBrush = new(Color.FromRgb(0x00, 0x00, 0xFF));       // Link Mavisi
        private static readonly SolidColorBrush l_MethodBrush = new(Color.FromRgb(0xAF, 0x00, 0xDB));    // Koyu Mor
        private static readonly SolidColorBrush l_TimeBrush = new(Color.FromRgb(0x00, 0x80, 0x00));      // Koyu Yeşil
        private static readonly SolidColorBrush l_SeparatorBrush = new(Color.FromRgb(0x80, 0x80, 0x80)); // Gri
        private static readonly SolidColorBrush l_DefaultBrush = new(Color.FromRgb(0x00, 0x00, 0x00));   // Siyah

        // ═══════════════════════════════════════════════
        // Dinamik Fırçalar
        // ═══════════════════════════════════════════════
        private static SolidColorBrush XmlTagBrush = d_XmlTagBrush;
        private static SolidColorBrush XmlAttrBrush = d_XmlAttrBrush;
        private static SolidColorBrush StringBrush = d_StringBrush;
        private static SolidColorBrush NumberBrush = d_NumberBrush;
        private static SolidColorBrush KeyBrush = d_KeyBrush;
        private static SolidColorBrush BoolNullBrush = d_BoolNullBrush;
        private static SolidColorBrush HeaderKeyBrush = d_HeaderKeyBrush;
        private static SolidColorBrush UrlBrush = d_UrlBrush;
        private static SolidColorBrush MethodBrush = d_MethodBrush;
        private static SolidColorBrush TimeBrush = d_TimeBrush;
        private static SolidColorBrush SeparatorBrush = d_SeparatorBrush;
        private static SolidColorBrush DefaultBrush = d_DefaultBrush;

        // Regex desenleri (.NET 8 Source Generators)
        [GeneratedRegex(@"(</?[\w:.-]+(?:\s[^>]*)?>)")]
        private static partial Regex XmlTagRegex();

        [GeneratedRegex(@"""([^""]+)""\s*:")]
        private static partial Regex JsonKeyRegex();

        [GeneratedRegex(@":\s*(""[^""]*"")")]
        private static partial Regex JsonStringRegex();

        [GeneratedRegex(@":\s*(-?\d+\.?\d*)\b")]
        private static partial Regex JsonNumberRegex();

        [GeneratedRegex(@":\s*(true|false|null)\b", RegexOptions.IgnoreCase)]
        private static partial Regex JsonBoolNullRegex();

        [GeneratedRegex(@"(https?://\S+)")]
        private static partial Regex UrlPatternRegex();

        [GeneratedRegex(@"\b(GET|POST|PUT|DELETE|PATCH|HEAD|OPTIONS)\b")]
        private static partial Regex HttpMethodRegex();

        [GeneratedRegex(@"^([A-Za-z-]+)\s*:\s*(.+)$", RegexOptions.Multiline)]
        private static partial Regex HeaderLineRegex();

        [GeneratedRegex(@"^(Time|StartTime|EndTime|Duration|TimeOutInterval)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
        private static partial Regex TimeLineRegex();

        [GeneratedRegex(@"^-{3,}.+-{3,}$", RegexOptions.Multiline)]
        private static partial Regex SeparatorLineRegex();

        static SyntaxHighlighter()
        {
            d_XmlTagBrush.Freeze(); d_XmlAttrBrush.Freeze(); d_StringBrush.Freeze();
            d_NumberBrush.Freeze(); d_KeyBrush.Freeze(); d_BoolNullBrush.Freeze();
            d_HeaderKeyBrush.Freeze(); d_UrlBrush.Freeze(); d_MethodBrush.Freeze();
            d_TimeBrush.Freeze(); d_SeparatorBrush.Freeze(); d_DefaultBrush.Freeze();

            l_XmlTagBrush.Freeze(); l_XmlAttrBrush.Freeze(); l_StringBrush.Freeze();
            l_NumberBrush.Freeze(); l_KeyBrush.Freeze(); l_BoolNullBrush.Freeze();
            l_HeaderKeyBrush.Freeze(); l_UrlBrush.Freeze(); l_MethodBrush.Freeze();
            l_TimeBrush.Freeze(); l_SeparatorBrush.Freeze(); l_DefaultBrush.Freeze();
        }

        private static void ApplyTheme(string theme)
        {
            if (theme == "Light")
            {
                XmlTagBrush = l_XmlTagBrush; XmlAttrBrush = l_XmlAttrBrush; StringBrush = l_StringBrush;
                NumberBrush = l_NumberBrush; KeyBrush = l_KeyBrush; BoolNullBrush = l_BoolNullBrush;
                HeaderKeyBrush = l_HeaderKeyBrush; UrlBrush = l_UrlBrush; MethodBrush = l_MethodBrush;
                TimeBrush = l_TimeBrush; SeparatorBrush = l_SeparatorBrush; DefaultBrush = l_DefaultBrush;
            }
            else
            {
                XmlTagBrush = d_XmlTagBrush; XmlAttrBrush = d_XmlAttrBrush; StringBrush = d_StringBrush;
                NumberBrush = d_NumberBrush; KeyBrush = d_KeyBrush; BoolNullBrush = d_BoolNullBrush;
                HeaderKeyBrush = d_HeaderKeyBrush; UrlBrush = d_UrlBrush; MethodBrush = d_MethodBrush;
                TimeBrush = d_TimeBrush; SeparatorBrush = d_SeparatorBrush; DefaultBrush = d_DefaultBrush;
            }
        }

        // Eşleşme arkaplan renkleri
        private static readonly SolidColorBrush[] MatchColors = new SolidColorBrush[]
        {
            new(Color.FromArgb(100, 255, 255, 0)),     // Sarı
            new(Color.FromArgb(100, 255, 165, 0)),     // Turuncu
            new(Color.FromArgb(100, 255, 69, 0)),      // Kırmızımsı Turuncu
            new(Color.FromArgb(100, 220, 20, 60)),     // Kırmızı
            new(Color.FromArgb(100, 139, 0, 0))        // Koyu Kırmızı
        };

        /// <summary>
        /// Verilen metni syntax-highlighted FlowDocument'a dönüştürür.
        /// </summary>
        public static FlowDocument Highlight(string text, List<string>? keywords = null, string syntaxMode = "Auto", string theme = "Dark")
        {
            ApplyTheme(theme);
            var doc = new FlowDocument
            {
                FontFamily = new FontFamily("Cascadia Code, Consolas, Courier New"),
                FontSize = 12,
                Foreground = DefaultBrush,
                PagePadding = new Thickness(8)
            };

            if (string.IsNullOrEmpty(text))
            {
                doc.Blocks.Add(new Paragraph(new Run("Detay yok")));
                return doc;
            }

            // Plain Text modu
            if (syntaxMode == "Plain")
            {
                var plainPara = new Paragraph(new Run(text) { Foreground = DefaultBrush })
                {
                    Margin = new Thickness(0), LineHeight = 18
                };
                doc.Blocks.Add(plainPara);
                return doc;
            }

            var lines = text.Split('\n');
            var para = new Paragraph { Margin = new Thickness(0), LineHeight = 18 };

            foreach (var rawLine in lines)
            {
                string line = rawLine.TrimEnd('\r');

                if (SeparatorLineRegex().IsMatch(line))
                {
                    para.Inlines.Add(new Run(line) { Foreground = SeparatorBrush, FontWeight = FontWeights.Bold });
                    para.Inlines.Add(new LineBreak());
                    continue;
                }

                // XML: forced or auto-detect
                if (syntaxMode == "XML" || (syntaxMode == "Auto" && line.Contains('<') && line.Contains('>') && XmlTagRegex().IsMatch(line)))
                {
                    HighlightXmlLine(para, line);
                    para.Inlines.Add(new LineBreak());
                    continue;
                }

                // JSON: forced or auto-detect
                if (syntaxMode == "JSON" || (syntaxMode == "Auto" && JsonKeyRegex().IsMatch(line)))
                {
                    HighlightJsonLine(para, line);
                    para.Inlines.Add(new LineBreak());
                    continue;
                }

                // URL iÃ§eren satÄ±r
                if (UrlPatternRegex().IsMatch(line))
                {
                    HighlightUrlLine(para, line);
                    para.Inlines.Add(new LineBreak());
                    continue;
                }

                // HTTP Header satÄ±rÄ± (Key: Value)
                var headerMatch = HeaderLineRegex().Match(line);
                if (headerMatch.Success && !TimeLineRegex().IsMatch(line))
                {
                    para.Inlines.Add(new Run(headerMatch.Groups[1].Value) { Foreground = HeaderKeyBrush });
                    para.Inlines.Add(new Run(" : ") { Foreground = SeparatorBrush });
                    para.Inlines.Add(new Run(headerMatch.Groups[2].Value) { Foreground = StringBrush });
                    para.Inlines.Add(new LineBreak());
                    continue;
                }

                // Time satÄ±rÄ±
                if (TimeLineRegex().IsMatch(line))
                {
                    para.Inlines.Add(new Run(line) { Foreground = TimeBrush });
                    para.Inlines.Add(new LineBreak());
                    continue;
                }

                // HTTP Method
                if (HttpMethodRegex().IsMatch(line))
                {
                    HighlightMethodLine(para, line);
                    para.Inlines.Add(new LineBreak());
                    continue;
                }

                // Genel satÄ±r
                para.Inlines.Add(new Run(line) { Foreground = DefaultBrush });
                para.Inlines.Add(new LineBreak());
            }

            ApplyKeywordHighlights(para, keywords);

            doc.Blocks.Add(para);
            return doc;
        }

        private static void ApplyKeywordHighlights(Paragraph para, List<string>? keywords)
        {
            if (keywords == null || keywords.Count == 0 || para.Inlines.Count == 0) return;

            var pattern = string.Join("|", keywords.Select(Regex.Escape));
            var regex = new Regex($"({pattern})", RegexOptions.IgnoreCase);

            var inlines = para.Inlines.ToList();
            para.Inlines.Clear();

            foreach (var inline in inlines)
            {
                if (inline is Run run)
                {
                    int pos = 0;
                    foreach (Match m in regex.Matches(run.Text))
                    {
                        if (m.Index > pos)
                        {
                            para.Inlines.Add(new Run(run.Text[pos..m.Index]) { Foreground = run.Foreground });
                        }

                        int kwIndex = keywords.FindIndex(k => k.Equals(m.Value, StringComparison.OrdinalIgnoreCase));
                        if (kwIndex < 0) kwIndex = 0;
                        var backColor = MatchColors[Math.Min(kwIndex, MatchColors.Length - 1)];

                        para.Inlines.Add(new Run(m.Value)
                        {
                            Foreground = run.Foreground,
                            Background = backColor,
                            FontWeight = FontWeights.Bold
                        });
                        pos = m.Index + m.Length;
                    }

                    if (pos < run.Text.Length)
                    {
                        para.Inlines.Add(new Run(run.Text[pos..]) { Foreground = run.Foreground });
                    }
                }
                else
                {
                    para.Inlines.Add(inline);
                }
            }
        }

        private static void HighlightXmlLine(Paragraph para, string line)
        {
            int pos = 0;
            foreach (Match m in XmlTagRegex().Matches(line))
            {
                if (m.Index > pos)
                    para.Inlines.Add(new Run(line[pos..m.Index]) { Foreground = DefaultBrush });
                para.Inlines.Add(new Run(m.Value) { Foreground = XmlTagBrush });
                pos = m.Index + m.Length;
            }
            if (pos < line.Length)
                para.Inlines.Add(new Run(line[pos..]) { Foreground = DefaultBrush });
        }

        private static void HighlightJsonLine(Paragraph para, string line)
        {
            int pos = 0;
            // JSON key
            foreach (Match m in JsonKeyRegex().Matches(line))
            {
                if (m.Index > pos)
                    para.Inlines.Add(new Run(line[pos..m.Index]) { Foreground = DefaultBrush });
                para.Inlines.Add(new Run("\"") { Foreground = KeyBrush });
                para.Inlines.Add(new Run(m.Groups[1].Value) { Foreground = KeyBrush });
                para.Inlines.Add(new Run("\"") { Foreground = KeyBrush });
                para.Inlines.Add(new Run(" :") { Foreground = SeparatorBrush });
                pos = m.Index + m.Length;
            }

            // Kalan kÄ±smÄ±: deÄŸer renklendirme
            if (pos < line.Length)
            {
                string rest = line[pos..];
                // String deÄŸer
                var strMatch = JsonStringRegex().Match(line, pos);
                var numMatch = JsonNumberRegex().Match(line, pos);
                var boolMatch = JsonBoolNullRegex().Match(line, pos);

                if (strMatch.Success)
                {
                    string before = rest[..Math.Max(0, strMatch.Groups[1].Index - pos)];
                    para.Inlines.Add(new Run(before) { Foreground = DefaultBrush });
                    para.Inlines.Add(new Run(strMatch.Groups[1].Value) { Foreground = StringBrush });
                    int afterIdx = strMatch.Groups[1].Index + strMatch.Groups[1].Length - pos;
                    if (afterIdx < rest.Length)
                        para.Inlines.Add(new Run(rest[afterIdx..]) { Foreground = DefaultBrush });
                }
                else if (numMatch.Success)
                {
                    string before = rest[..Math.Max(0, numMatch.Groups[1].Index - pos)];
                    para.Inlines.Add(new Run(before) { Foreground = DefaultBrush });
                    para.Inlines.Add(new Run(numMatch.Groups[1].Value) { Foreground = NumberBrush });
                    int afterIdx = numMatch.Groups[1].Index + numMatch.Groups[1].Length - pos;
                    if (afterIdx < rest.Length)
                        para.Inlines.Add(new Run(rest[afterIdx..]) { Foreground = DefaultBrush });
                }
                else if (boolMatch.Success)
                {
                    string before = rest[..Math.Max(0, boolMatch.Groups[1].Index - pos)];
                    para.Inlines.Add(new Run(before) { Foreground = DefaultBrush });
                    para.Inlines.Add(new Run(boolMatch.Groups[1].Value) { Foreground = BoolNullBrush, FontWeight = FontWeights.Bold });
                    int afterIdx = boolMatch.Groups[1].Index + boolMatch.Groups[1].Length - pos;
                    if (afterIdx < rest.Length)
                        para.Inlines.Add(new Run(rest[afterIdx..]) { Foreground = DefaultBrush });
                }
                else
                {
                    para.Inlines.Add(new Run(rest) { Foreground = DefaultBrush });
                }
            }
        }

        private static void HighlightUrlLine(Paragraph para, string line)
        {
            int pos = 0;
            foreach (Match m in UrlPatternRegex().Matches(line))
            {
                if (m.Index > pos)
                {
                    string before = line[pos..m.Index];
                    // HTTP method'u yakala
                    var methodMatch = HttpMethodRegex().Match(before);
                    if (methodMatch.Success)
                    {
                        para.Inlines.Add(new Run(before[..methodMatch.Index]) { Foreground = DefaultBrush });
                        para.Inlines.Add(new Run(methodMatch.Value) { Foreground = MethodBrush, FontWeight = FontWeights.Bold });
                        para.Inlines.Add(new Run(before[(methodMatch.Index + methodMatch.Length)..]) { Foreground = DefaultBrush });
                    }
                    else
                    {
                        para.Inlines.Add(new Run(before) { Foreground = DefaultBrush });
                    }
                }
                para.Inlines.Add(new Run(m.Value) { Foreground = UrlBrush });
                pos = m.Index + m.Length;
            }
            if (pos < line.Length)
                para.Inlines.Add(new Run(line[pos..]) { Foreground = DefaultBrush });
        }

        private static void HighlightMethodLine(Paragraph para, string line)
        {
            int pos = 0;
            foreach (Match m in HttpMethodRegex().Matches(line))
            {
                if (m.Index > pos)
                    para.Inlines.Add(new Run(line[pos..m.Index]) { Foreground = DefaultBrush });
                para.Inlines.Add(new Run(m.Value) { Foreground = MethodBrush, FontWeight = FontWeights.Bold });
                pos = m.Index + m.Length;
            }
            if (pos < line.Length)
            {
                string rest = line[pos..];
                var urlMatch = UrlPatternRegex().Match(rest);
                if (urlMatch.Success)
                {
                    if (urlMatch.Index > 0)
                        para.Inlines.Add(new Run(rest[..urlMatch.Index]) { Foreground = DefaultBrush });
                    para.Inlines.Add(new Run(urlMatch.Value) { Foreground = UrlBrush });
                    if (urlMatch.Index + urlMatch.Length < rest.Length)
                        para.Inlines.Add(new Run(rest[(urlMatch.Index + urlMatch.Length)..]) { Foreground = DefaultBrush });
                }
                else
                {
                    para.Inlines.Add(new Run(rest) { Foreground = DefaultBrush });
                }
            }
        }
    }
}
