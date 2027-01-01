namespace PrecisionArena.Protocol;

internal static class PayloadChecks
{
    internal const string NullPayload = "null payload";

    internal static string? Count(string name, long value) => value < 0 ? $"{name} must be >= 0" : null;

    internal static string? Span(string name, long value, long minInclusive, long maxExclusive) =>
        value < minInclusive || value >= maxExclusive ? $"{name} out of range" : null;

    internal static string? Text(string name, string? value, int max) =>
        value is null ? $"{name} is null" : OptionalText(name, value, max);

    internal static string? OptionalText(string name, string? value, int max) =>
        value is not null && value.Length > max ? $"{name} too long" : null;

    internal static bool IsPrintableAscii(string? value, int minLength, int maxLength)
    {
        if (value is null || value.Length < minLength || value.Length > maxLength)
            return false;
        foreach (var c in value)
        {
            if (c < ' ' || c > '~')
                return false;
        }
        return true;
    }
}
