using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BlazorBlogs.Mcp;

/// <summary>How tools return texts and dates.</summary>
public static partial class McpText
{
    public const int PartLength = 30_000;
    private const int ListLength = 200;

    // The JSON text of a part may be longer than the part, because quotes, line breaks and
    // emoji are escaped. Both together stay below Mcp:MaxResultChars.
    private const int MaxJsonLength = 50_000;
    private const int MaxSummaryJsonLength = 20_000;
    private const int SummaryLength = 10_000;

    public sealed record Part(string Text, int? NextOffset, int TotalChars);

    /// <summary>A short text for a list.</summary>
    public static string Cut(string text, int length = ListLength) =>
        text is null || text.Length <= length ? text : text[..KeepPairs(text, 0, length)] + "...";

    /// <summary>One part of a long text. NextOffset is null at the end.</summary>
    public static Part GetPart(string text, int offset) => GetPart(text, offset, PartLength, MaxJsonLength);

    /// <summary>A summary that fits into the same result as one part. A longer one is cut.</summary>
    public static Part GetSummary(string text) => GetPart(text, 0, SummaryLength, MaxSummaryJsonLength);

    private static Part GetPart(string text, int offset, int maxLength, int maxJsonLength)
    {
        text ??= "";
        if (offset < 0 || offset > text.Length)
            throw new McpToolException(
                McpErrors.ValidationFailed,
                $"offset must be between 0 and {text.Length}.",
                new { fields = new[] { "offset" } });

        var length = KeepPairs(text, offset, Math.Min(maxLength, text.Length - offset));
        while (JsonEncodedText.Encode(text.AsSpan(offset, length), McpJson.Options.Encoder).Value.Length > maxJsonLength)
            length = KeepPairs(text, offset, length / 2);

        var next = offset + length;
        return new Part(text.Substring(offset, length), next < text.Length ? next : null, text.Length);
    }

    /// <summary>The local time of the server, without an offset.</summary>
    public static string ShowDate(DateTime date) =>
        date.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>Reads a date without an offset as the local time of the server.</summary>
    /// <returns>The local time of the server. Null for no date.</returns>
    public static DateTime? ReadDate(string date, TimeProvider time)
    {
        if (date is null)
            return null;

        // "Roundtrip" tells whether the text has an offset
        if (!DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value)
            || !DateTimeOffset.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var moment))
            throw new McpToolException(
                McpErrors.ValidationFailed,
                "date must look like 2027-01-31T09:30:00, with or without an offset such as +01:00.",
                new { fields = new[] { "date" } });

        return value.Kind == DateTimeKind.Unspecified
            ? value
            : DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(moment, time.LocalTimeZone).DateTime, DateTimeKind.Unspecified);
    }

    /// <summary>An amount of money, for example "1234.50".</summary>
    public static string ShowAmount(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>"jane@example.com" becomes "j***@e***.com".</summary>
    public static string HideAddress(string address)
    {
        var at = address?.LastIndexOf('@') ?? -1;
        if (at < 0)
            return address;

        var domain = address[(at + 1)..];
        var dot = domain.LastIndexOf('.');
        return $"{(at > 0 ? address[..1] : "")}***@{(domain.Length > 0 ? domain[..1] : "")}***{(dot > 0 ? domain[dot..] : "")}";
    }

    /// <summary>Hides every address in a text, for example in a line of the log.</summary>
    public static string HideAddresses(string text) =>
        text is null ? null : AddressPattern().Replace(text, x => HideAddress(x.Value));

    [GeneratedRegex(@"[^\s@<>""'(),;:\[\]]+@[^\s@<>""'(),;:\[\]]+")]
    private static partial Regex AddressPattern();

    // Does not cut an emoji in two
    private static int KeepPairs(string text, int offset, int length) =>
        length > 1 && offset + length < text.Length && char.IsHighSurrogate(text[offset + length - 1]) ? length - 1 : length;
}
