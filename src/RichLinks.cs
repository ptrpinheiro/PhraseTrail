using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;

internal static class RichLinks
{
    internal const string RichReview = "Rich content contains a picture, object, table or link. See the saved RTF.";
    const string Start = "<pre style=\"white-space: pre-wrap; font-family: inherit\"><span>";
    static readonly Regex Instructions = new Regex(
        @"\\fldinst\s+HYPERLINK\s+(?:""([^""{}\\\r\n]+)""|([^\s{}""\\]+))\s*\}", RegexOptions.IgnoreCase);

    static string Lf(string s) { return s.Replace("\r\n", "\n").Replace('\r', '\n'); }

    internal static bool TryHtml(Phrase phrase, string assetDirectory, out string html)
    {
        html = null;
        if (phrase.Review == null || phrase.Review.Length != 1 || phrase.Review[0] != RichReview ||
            phrase.RichTextFile == null || !Regex.IsMatch(phrase.RichTextFile, @"^assets/[0-9]+\.rtf$") ||
            phrase.Text.Contains("{#") || phrase.Text.Contains("{{") || phrase.Text.Contains("$|$")) return false;
        string path = Path.Combine(assetDirectory, phrase.RichTextFile);
        if (!File.Exists(path)) return false;
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            string rtf = Encoding.GetEncoding(28591).GetString(bytes);
            if (Regex.IsMatch(rtf, @"\\(?:pict|object|shp|trowd|bin|objdata|filetbl|datastore)\b", RegexOptions.IgnoreCase)) return false;
            var instructions = Instructions.Matches(rtf);
            if (instructions.Count == 0 || instructions.Count != Regex.Matches(rtf, @"\\field\b", RegexOptions.IgnoreCase).Count)
                return false;
            var targets = new List<string>();
            foreach (Match m in instructions)
            {
                string target = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                Uri uri;
                if (target.Contains("{{") || target.Contains("$|$") || target.Any(Char.IsControl) ||
                    !Uri.TryCreate(target, UriKind.Absolute, out uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return false;
                targets.Add(target);
            }
            var doc = new FlowDocument();
            var whole = new TextRange(doc.ContentStart, doc.ContentEnd);
            using (var stream = new MemoryStream(bytes, false)) whole.Load(stream, DataFormats.Rtf);
            string body = Lf(phrase.Text);
            string visible = Lf(whole.Text);
            if (visible != body && visible != body + "\n") return false;
            int at = 0, used = 0;
            var result = new StringBuilder(Start);
            const LogicalDirection forward = LogicalDirection.Forward;
            for (var p = doc.ContentStart; p != null; p = p.GetNextContextPosition(forward))
            {
                if (p.GetPointerContext(forward) != TextPointerContext.ElementStart) continue;
                var link = p.GetAdjacentElement(forward) as Hyperlink;
                if (link == null) continue;
                if (used >= targets.Count || link.NavigateUri == null || link.NavigateUri.OriginalString != targets[used]) return false;
                string before = Lf(new TextRange(doc.ContentStart, link.ContentStart).Text);
                string label = Lf(new TextRange(link.ContentStart, link.ContentEnd).Text);
                if (before.Length < at || label.Length == 0 || !body.StartsWith(before + label, StringComparison.Ordinal)) return false;
                result.Append(WebUtility.HtmlEncode(body.Substring(at, before.Length - at)));
                result.Append("<a href=\"").Append(WebUtility.HtmlEncode(targets[used])).Append("\">");
                result.Append(WebUtility.HtmlEncode(label)).Append("</a>");
                at = before.Length + label.Length;
                used++;
            }
            if (used != targets.Count) return false;
            result.Append(WebUtility.HtmlEncode(body.Substring(at))).Append("</span></pre>");
            html = result.ToString();
            return true;
        }
        catch (ArgumentException) { return false; }
        catch (FormatException) { return false; }
        catch (IOException) { return false; }
        catch (NotSupportedException) { return false; }
    }
}
