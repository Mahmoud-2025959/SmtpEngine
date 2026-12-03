using System.Text;
using System.Text.RegularExpressions;

namespace SmtpEngine.Tests.Support;

/// <summary>
/// Minimal independent MIME reader used only to verify the builder's output: unfolds headers, walks
/// multipart boundaries and decodes base64 bodies / RFC 2047 encoded-words.
/// </summary>
public sealed partial class ParsedMimePart
{
    public Dictionary<string, string> Headers { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> RawHeaderLines { get; } = [];
    public List<ParsedMimePart> Parts { get; } = [];
    public string RawBody { get; private set; } = string.Empty;

    public string ContentType => Headers.TryGetValue("Content-Type", out var v) ? v.Split(';')[0].Trim().ToLowerInvariant() : "text/plain";

    public byte[] DecodedBody => Headers.TryGetValue("Content-Transfer-Encoding", out var cte) && cte.Trim().Equals("base64", StringComparison.OrdinalIgnoreCase)
        ? Convert.FromBase64String(RawBody.Replace("\r\n", string.Empty, StringComparison.Ordinal))
        : Encoding.UTF8.GetBytes(RawBody);

    public string DecodedText => Encoding.UTF8.GetString(DecodedBody);

    public IEnumerable<ParsedMimePart> Descendants() => Parts.SelectMany(p => new[] { p }.Concat(p.Descendants()));

    public static ParsedMimePart Parse(string raw)
    {
        var part = new ParsedMimePart();
        var split = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        var headerBlock = split < 0 ? raw : raw[..split];
        part.RawBody = split < 0 ? string.Empty : raw[(split + 4)..];

        part.RawHeaderLines.AddRange(headerBlock.Split("\r\n"));
        var unfolded = Regex.Replace(headerBlock, "\r\n[ \t]+", " ");
        foreach (var line in unfolded.Split("\r\n"))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                part.Headers[line[..colon]] = line[(colon + 1)..].Trim();
            }
        }

        if (part.ContentType.StartsWith("multipart/", StringComparison.Ordinal))
        {
            var boundary = BoundaryRegex().Match(part.Headers["Content-Type"]).Groups[1].Value;
            var sections = part.RawBody.Split("--" + boundary);
            foreach (var section in sections.Skip(1))
            {
                if (section.StartsWith("--", StringComparison.Ordinal))
                {
                    break;
                }

                part.Parts.Add(Parse(section.TrimStart('\r', '\n').TrimEnd('\r', '\n') + "\r\n"));
            }
        }

        return part;
    }

    public static string DecodeEncodedWords(string value) =>
        EncodedWordRegex().Replace(Regex.Replace(value, @"\?=\s+=\?", "?==?"), m => Encoding.UTF8.GetString(Convert.FromBase64String(m.Groups[1].Value)));

    [GeneratedRegex("boundary=\"([^\"]+)\"")]
    private static partial Regex BoundaryRegex();

    [GeneratedRegex(@"=\?UTF-8\?B\?([A-Za-z0-9+/=]*)\?=", RegexOptions.IgnoreCase)]
    private static partial Regex EncodedWordRegex();
}
