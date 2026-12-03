namespace SmtpEngine.Application.Security;

/// <summary>
/// Verifies that the declared media type of an attachment matches its actual bytes for formats with a
/// well-known signature (magic number). Blocks e.g. an executable disguised as "image/png".
/// Types without a reliable signature (text/plain, text/csv, ...) are accepted as declared.
/// </summary>
public static class AttachmentContentInspector
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly byte[] JpegSignature = [0xFF, 0xD8, 0xFF];
    private static readonly byte[] Gif87Signature = "GIF87a"u8.ToArray();
    private static readonly byte[] Gif89Signature = "GIF89a"u8.ToArray();
    private static readonly byte[] PdfSignature = "%PDF-"u8.ToArray();
    private static readonly byte[] ZipSignature = [0x50, 0x4B, 0x03, 0x04];
    private static readonly byte[] BmpSignature = "BM"u8.ToArray();
    private static readonly byte[] RiffSignature = "RIFF"u8.ToArray();
    private static readonly byte[] WebpMarker = "WEBP"u8.ToArray();
    private static readonly byte[] WindowsExecutableSignature = "MZ"u8.ToArray();
    private static readonly byte[] ElfSignature = [0x7F, 0x45, 0x4C, 0x46];
    private static readonly byte[] PortableExecutableMarker = [0x50, 0x45, 0x00, 0x00];
    private const int WebpMarkerOffset = 8;
    private const int PeHeaderPointerOffset = 0x3C;
    private const int PeHeaderPointerSize = sizeof(int);

    private static readonly Dictionary<string, Func<byte[], bool>> Rules = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = c => StartsWith(c, PngSignature),
        ["image/jpeg"] = c => StartsWith(c, JpegSignature),
        ["image/jpg"] = c => StartsWith(c, JpegSignature),
        ["image/gif"] = c => StartsWith(c, Gif87Signature) || StartsWith(c, Gif89Signature),
        ["image/bmp"] = c => StartsWith(c, BmpSignature),
        ["image/webp"] = c => StartsWith(c, RiffSignature) && c.AsSpan().Slice(Math.Min(WebpMarkerOffset, c.Length)).StartsWith(WebpMarker),
        ["application/pdf"] = c => StartsWith(c, PdfSignature),
        ["application/zip"] = c => StartsWith(c, ZipSignature),
        ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"] = c => StartsWith(c, ZipSignature),
        ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] = c => StartsWith(c, ZipSignature),
        ["application/vnd.openxmlformats-officedocument.presentationml.presentation"] = c => StartsWith(c, ZipSignature)
    };

    /// <returns>An error message, or null when the content is acceptable.</returns>
    public static string? Inspect(string fileName, string contentType, byte[] content)
    {
        if (IsPortableExecutable(content) || StartsWith(content, ElfSignature))
        {
            return $"Attachment '{fileName}' contains executable content.";
        }

        if (Rules.TryGetValue(contentType, out var matches) && !matches(content))
        {
            return $"Attachment '{fileName}' does not match its declared type '{contentType}'.";
        }

        return null;
    }

    private static bool StartsWith(byte[] content, byte[] signature) => content.AsSpan().StartsWith(signature);

    /// <summary>"MZ" alone is too weak (plain text can start with it); a real PE file also has "PE\0\0" at e_lfanew.</summary>
    private static bool IsPortableExecutable(byte[] content)
    {
        if (!StartsWith(content, WindowsExecutableSignature) || content.Length < PeHeaderPointerOffset + PeHeaderPointerSize)
        {
            return false;
        }

        var peOffset = BitConverter.ToInt32(content, PeHeaderPointerOffset);
        return peOffset > 0 && peOffset <= content.Length - PortableExecutableMarker.Length
            && content.AsSpan(peOffset, PortableExecutableMarker.Length).SequenceEqual(PortableExecutableMarker);
    }
}
