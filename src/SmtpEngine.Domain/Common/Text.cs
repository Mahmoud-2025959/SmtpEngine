namespace SmtpEngine.Domain.Common;

public static class Text
{
    public static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : value[..maxLength];

    public static string? TruncateOrNull(string? value, int maxLength) =>
        value is null ? null : Truncate(value, maxLength);
}
