using System.Security.Cryptography;
using System.Text;
using SmtpEngine.Infrastructure.Smtp.Protocol;

namespace SmtpEngine.Infrastructure.Mime;

/// <summary>Composite pattern: a MIME entity is either a leaf (content) or a multipart container of entities.</summary>
public abstract class MimeEntity
{
    private readonly List<string> _headers = [];

    public IReadOnlyList<string> Headers => _headers;

    public MimeEntity AddHeader(string name, string encodedValue)
    {
        _headers.Add(MimeHeaderEncoder.Field(name, encodedValue));
        return this;
    }

    public void WriteTo(MimeWriter writer)
    {
        foreach (var header in _headers)
        {
            writer.WriteLine(header);
        }

        writer.WriteLine(string.Empty);
        WriteBody(writer);
    }

    protected abstract void WriteBody(MimeWriter writer);
}

/// <summary>Single-part entity. Content is always base64 encoded (7-bit safe, binary safe, 76-character lines).</summary>
public sealed class MimeLeaf : MimeEntity
{
    private readonly byte[] _content;

    public MimeLeaf(string contentType, byte[] content)
    {
        _content = content;
        AddHeader(MimeHeader.ContentType, contentType);
        AddHeader(MimeHeader.ContentTransferEncoding, MimeValue.Base64);
    }

    protected override void WriteBody(MimeWriter writer) => writer.WriteBase64(_content);
}

/// <summary>multipart/* container. Each part is introduced by "--boundary" and the last one closed by "--boundary--".</summary>
public sealed class MimeMultipart : MimeEntity
{
    private const string BoundaryPrefix = "=_SmtpEngine_";
    private const string BoundaryDelimiter = "--";

    private readonly List<MimeEntity> _parts = [];

    public MimeMultipart(string multipartType, string? rootType = null)
    {
        // '=' and '_' never occur in base64 output, so this boundary cannot collide with encoded content.
        Boundary = BoundaryPrefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(MimeLimits.BoundaryRandomBytes));
        var contentType = $"{multipartType};\r\n boundary=\"{Boundary}\"";
        if (rootType is not null)
        {
            contentType += $";\r\n type=\"{rootType}\"";
        }

        AddHeader(MimeHeader.ContentType, contentType);
    }

    public string Boundary { get; }

    public IReadOnlyList<MimeEntity> Parts => _parts;

    public MimeMultipart Add(MimeEntity part)
    {
        _parts.Add(part);
        return this;
    }

    protected override void WriteBody(MimeWriter writer)
    {
        foreach (var part in _parts)
        {
            writer.WriteLine(BoundaryDelimiter + Boundary);
            part.WriteTo(writer);
        }

        writer.WriteLine(BoundaryDelimiter + Boundary + BoundaryDelimiter);
    }
}

/// <summary>Accumulates the message bytes with CRLF line endings.</summary>
public sealed class MimeWriter
{
    private readonly MemoryStream _stream = new();

    public void WriteLine(string asciiLine)
    {
        var bytes = Encoding.ASCII.GetBytes(asciiLine + SmtpWire.LineTerminator);
        _stream.Write(bytes);
    }

    public void WriteBase64(byte[] content)
    {
        var base64 = Convert.ToBase64String(content);
        for (var offset = 0; offset < base64.Length; offset += MimeLimits.Base64LineLength)
        {
            WriteLine(base64.Substring(offset, Math.Min(MimeLimits.Base64LineLength, base64.Length - offset)));
        }
    }

    public byte[] ToArray() => _stream.ToArray();
}
