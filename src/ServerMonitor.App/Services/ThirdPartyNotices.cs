namespace ServerMonitor.App.Services;

/// <summary>SVA-40: the kinds of block the "Licenças de terceiros" dialog draws from the packaged notices file.</summary>
public enum ThirdPartyNoticeBlockKind
{
    /// <summary>A <c>#</c> or <c>##</c> line of the file; <see cref="ThirdPartyNoticeBlock.Level"/> is the number of <c>#</c>.</summary>
    Heading,

    /// <summary>Running text (consecutive lines joined by a space, as Markdown reads them).</summary>
    Paragraph,

    /// <summary>A <c>- **name** rest</c> line: the name in Medium, the copyright and licence (the rest) below it.</summary>
    Entry,

    /// <summary>The inside of a fenced block (the full licence texts), exactly as in the file: line breaks and any
    /// <c>**</c> or backtick inside it kept.</summary>
    Preformatted,

    /// <summary>A plain <c>- Label: text</c> line (no bold name), shown as one line of detail text.</summary>
    Item
}

/// <summary>One block of the notices, already without Markdown markup (no <c>**</c>, backticks or angle brackets).</summary>
public sealed record ThirdPartyNoticeBlock(ThirdPartyNoticeBlockKind Kind, string Text, string Detail = "", int Level = 0);

/// <summary>
/// The notices as the dialog shows them: the parsed <see cref="Blocks"/>, or - when the file has a shape this parser does
/// not expect - the whole file in <see cref="RawText"/>, so nothing is ever dropped.
/// </summary>
public sealed record ThirdPartyNoticesDocument(IReadOnlyList<ThirdPartyNoticeBlock> Blocks, string? RawText)
{
    public bool IsRaw => RawText is not null;
}

/// <summary>
/// SVA-40: reads one packaged notices file (<c>Notices/THIRD-PARTY-NOTICES.md</c> or an additional notices file; there
/// is no second copy in code or resources). Pure: text in, blocks out. It understands two shapes - headings,
/// paragraphs, <c>- **name** — rest</c> entries, plain <c>- Label: text</c> items, inline code, bold,
/// <c>&lt;url&gt;</c> links (kept as plain text) and fenced blocks (kept exactly) - and falls back to the raw text for
/// anything else (an unbalanced <c>**</c> or backtick outside a fence, a <c>*</c> list, an unclosed fence, no entry or
/// item at all), because every line of the file must reach the dialog.
/// </summary>
public static class ThirdPartyNoticesParser
{
    private const string Fence = "```";
    private const string EntryPrefix = "- **";
    private const string EntrySeparator = "— ";

    public static ThirdPartyNoticesDocument Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return TryParse(normalized.Split('\n')) is { } blocks
            ? new ThirdPartyNoticesDocument(blocks, null)
            : new ThirdPartyNoticesDocument([], normalized.TrimEnd('\n'));
    }

    private static List<ThirdPartyNoticeBlock>? TryParse(string[] lines)
    {
        var blocks = new List<ThirdPartyNoticeBlock>();
        var paragraph = new List<string>();
        ThirdPartyNoticeBlock? entry = null;

        void Flush()
        {
            if (paragraph.Count > 0)
            {
                blocks.Add(new ThirdPartyNoticeBlock(ThirdPartyNoticeBlockKind.Paragraph, string.Join(' ', paragraph)));
                paragraph.Clear();
            }

            if (entry is not null)
            {
                blocks.Add(entry);
                entry = null;
            }
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                Flush();
                continue;
            }

            if (trimmed.StartsWith(Fence, StringComparison.Ordinal))
            {
                Flush();
                var close = Array.FindIndex(lines, i + 1, l => l.Trim() == Fence);
                if (close < 0)
                {
                    return null; // unclosed fence
                }

                blocks.Add(new ThirdPartyNoticeBlock(ThirdPartyNoticeBlockKind.Preformatted, string.Join('\n', lines[(i + 1)..close])));
                i = close;
                continue;
            }

            if (Inline(trimmed) is not { } plain)
            {
                return null; // unbalanced bold or inline code
            }

            if (trimmed.StartsWith('#'))
            {
                var level = trimmed.TakeWhile(c => c == '#').Count();
                if (level > 6 || trimmed.Length == level || trimmed[level] != ' ')
                {
                    return null;
                }

                Flush();
                blocks.Add(new ThirdPartyNoticeBlock(ThirdPartyNoticeBlockKind.Heading, Inline(trimmed[(level + 1)..].Trim())!, Level: level));
                continue;
            }

            if (trimmed.StartsWith("* ", StringComparison.Ordinal))
            {
                return null; // neither shape uses "*" lists
            }

            if (trimmed.StartsWith("- ", StringComparison.Ordinal))
            {
                Flush();
                entry = trimmed.StartsWith(EntryPrefix, StringComparison.Ordinal)
                    ? ParseEntry(trimmed)
                    : new ThirdPartyNoticeBlock(ThirdPartyNoticeBlockKind.Item, Inline(trimmed[2..].Trim())!);
                if (entry is null)
                {
                    return null; // a bold name that does not close
                }

                continue;
            }

            if (entry is not null)
            {
                // A wrapped line stays in its entry (the detail) or its item (the text).
                entry = entry.Kind == ThirdPartyNoticeBlockKind.Item
                    ? entry with { Text = entry.Text + " " + plain }
                    : entry with { Detail = entry.Detail.Length == 0 ? plain : entry.Detail + " " + plain };
                continue;
            }

            paragraph.Add(plain);
        }

        Flush();
        return blocks.Any(b => b.Kind is ThirdPartyNoticeBlockKind.Entry or ThirdPartyNoticeBlockKind.Item) ? blocks : null;
    }

    /// <summary>A line that starts with <c>- **</c>: the bold name and the rest. Null when the name does not close.</summary>
    private static ThirdPartyNoticeBlock? ParseEntry(string line)
    {
        var close = line.IndexOf("**", EntryPrefix.Length, StringComparison.Ordinal);
        if (close <= EntryPrefix.Length)
        {
            return null;
        }

        var name = Inline(line[EntryPrefix.Length..close].Trim());
        var rest = line[(close + 2)..].Trim();
        if (rest.StartsWith(EntrySeparator, StringComparison.Ordinal))
        {
            rest = rest[EntrySeparator.Length..];
        }

        return name is { Length: > 0 } && Inline(rest) is { } detail
            ? new ThirdPartyNoticeBlock(ThirdPartyNoticeBlockKind.Entry, name, detail)
            : null;
    }

    /// <summary>Plain text of one line: bold markers and inline-code backticks removed, <c>&lt;url&gt;</c> written as
    /// the bare url (selectable, never clickable). Null when the markers are not balanced.</summary>
    internal static string? Inline(string text)
    {
        var bold = CountOf(text, "**");
        var withoutBold = text.Replace("**", string.Empty, StringComparison.Ordinal);
        if (bold % 2 != 0 || withoutBold.Count(c => c == '`') % 2 != 0)
        {
            return null;
        }

        var plain = withoutBold.Replace("`", string.Empty, StringComparison.Ordinal);
        var builder = new System.Text.StringBuilder(plain.Length);
        for (var i = 0; i < plain.Length; i++)
        {
            if (plain[i] == '<' && plain.IndexOf('>', i + 1) is var end and > 0 && IsAutolink(plain[(i + 1)..end]))
            {
                builder.Append(plain, i + 1, end - i - 1);
                i = end;
                continue;
            }

            builder.Append(plain[i]);
        }

        return builder.ToString();
    }

    private static bool IsAutolink(string inside) =>
        inside.Length > 0 && !inside.Contains(' ', StringComparison.Ordinal)
        && (inside.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || inside.StartsWith("http://", StringComparison.OrdinalIgnoreCase));

    private static int CountOf(string text, string value)
    {
        var count = 0;
        for (var i = text.IndexOf(value, StringComparison.Ordinal); i >= 0; i = text.IndexOf(value, i + value.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
