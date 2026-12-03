using SmtpEngine.Domain.Exceptions;

namespace SmtpEngine.Domain.Common;

/// <summary>Invariant checks shared by entities and value objects.</summary>
public static class Guard
{
    private const char CarriageReturn = '\r';
    private const char LineFeed = '\n';
    private const char NullChar = '\0';

    public static string NotNullOrWhiteSpace(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new DomainException($"{name} is required.");
        }

        return value;
    }

    public static string MaxLength(string value, int maxLength, string name)
    {
        if (value.Length > maxLength)
        {
            throw new DomainException($"{name} must not exceed {maxLength} characters.");
        }

        return value;
    }

    /// <summary>
    /// CR / LF / NUL inside any value that ends up in an SMTP command or a message header allows
    /// command smuggling or header injection, so they are rejected at the domain boundary.
    /// </summary>
    public static string? NoLineBreaks(string? value, string name)
    {
        if (value is not null && ContainsLineBreakOrNull(value))
        {
            throw new DomainException($"{name} must not contain CR, LF or NUL characters.");
        }

        return value;
    }

    public static bool ContainsLineBreakOrNull(string value) =>
        value.AsSpan().IndexOfAny(CarriageReturn, LineFeed, NullChar) >= 0;

    public static int InRange(int value, int min, int max, string name)
    {
        if (value < min || value > max)
        {
            throw new DomainException($"{name} must be between {min} and {max}.");
        }

        return value;
    }

    public static long Positive(long value, string name)
    {
        if (value <= 0)
        {
            throw new DomainException($"{name} must be greater than zero.");
        }

        return value;
    }

    public static Guid NotEmpty(Guid value, string name)
    {
        if (value == Guid.Empty)
        {
            throw new DomainException($"{name} is required.");
        }

        return value;
    }
}
