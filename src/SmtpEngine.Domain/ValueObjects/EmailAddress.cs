using System.Globalization;
using SmtpEngine.Domain.Common;
using SmtpEngine.Domain.Exceptions;

namespace SmtpEngine.Domain.ValueObjects;

/// <summary>
/// An RFC 5321 mailbox (local-part@domain) in its ASCII envelope form.
/// The domain is converted to its IDNA (punycode) form so it is always safe in MAIL FROM / RCPT TO.
/// The local part is restricted to RFC 5322 "dot-atom" characters; quoted local parts and
/// non-ASCII local parts (which need SMTPUTF8) are rejected on purpose.
/// </summary>
public sealed record EmailAddress
{
    private const char AtSign = '@';
    private const char Dot = '.';
    private const char Hyphen = '-';
    private const string AllowedLocalSymbols = "!#$%&'*+-/=?^_`{|}~.";
    private const int MaxDomainLabelLength = 63;

    private static readonly IdnMapping IdnMapping = new();

    private EmailAddress(string localPart, string domain)
    {
        LocalPart = localPart;
        Domain = domain;
        Value = string.Concat(localPart, AtSign.ToString(), domain);
    }

    public string LocalPart { get; }

    public string Domain { get; }

    public string Value { get; }

    public static EmailAddress Parse(string? input)
    {
        if (!TryParse(input, out var address, out var error))
        {
            throw new DomainException(error);
        }

        return address;
    }

    public static bool TryParse(string? input, out EmailAddress address, out string error)
    {
        address = null!;
        if (string.IsNullOrWhiteSpace(input))
        {
            error = "Email address is required.";
            return false;
        }

        var candidate = input.Trim();
        if (Guard.ContainsLineBreakOrNull(candidate))
        {
            error = "Email address must not contain CR, LF or NUL characters.";
            return false;
        }

        if (candidate.Length > DomainLimits.MaxEmailAddressLength)
        {
            error = $"Email address must not exceed {DomainLimits.MaxEmailAddressLength} characters.";
            return false;
        }

        var atIndex = candidate.LastIndexOf(AtSign);
        if (atIndex <= 0 || atIndex == candidate.Length - 1 || candidate.IndexOf(AtSign) != atIndex)
        {
            error = $"'{candidate}' is not a valid email address.";
            return false;
        }

        var local = candidate[..atIndex];
        var domain = candidate[(atIndex + 1)..];

        if (!IsValidLocalPart(local))
        {
            error = $"'{candidate}' has an invalid local part.";
            return false;
        }

        if (!TryNormalizeDomain(domain, out var asciiDomain))
        {
            error = $"'{candidate}' has an invalid domain.";
            return false;
        }

        address = new EmailAddress(local, asciiDomain);
        error = string.Empty;
        return true;
    }

    public override string ToString() => Value;

    private static bool IsValidLocalPart(string local)
    {
        if (local.Length > DomainLimits.MaxLocalPartLength || local[0] == Dot || local[^1] == Dot)
        {
            return false;
        }

        var previousWasDot = false;
        foreach (var c in local)
        {
            var isDot = c == Dot;
            if (isDot && previousWasDot)
            {
                return false;
            }

            if (!char.IsAsciiLetterOrDigit(c) && !AllowedLocalSymbols.Contains(c, StringComparison.Ordinal))
            {
                return false;
            }

            previousWasDot = isDot;
        }

        return true;
    }

    private static bool TryNormalizeDomain(string domain, out string asciiDomain)
    {
        asciiDomain = string.Empty;
        try
        {
            asciiDomain = IdnMapping.GetAscii(domain).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (asciiDomain.Length > DomainLimits.MaxDomainLength)
        {
            return false;
        }

        foreach (var label in asciiDomain.Split(Dot))
        {
            if (label.Length == 0 || label.Length > MaxDomainLabelLength || label[0] == Hyphen || label[^1] == Hyphen)
            {
                return false;
            }

            foreach (var c in label)
            {
                if (!char.IsAsciiLetterOrDigit(c) && c != Hyphen)
                {
                    return false;
                }
            }
        }

        return true;
    }
}
