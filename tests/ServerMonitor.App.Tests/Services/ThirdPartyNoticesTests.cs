using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Architecture;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// SVA-40: "Licenças de terceiros" shows the packaged <c>THIRD-PARTY-NOTICES.md</c> - every entry, every non-empty line
/// (the full Hugeicons MIT text included), links as plain text - and the raw text when the file has another shape.
/// </summary>
public sealed partial class ThirdPartyNoticesTests
{
    private static string RealFilePath => Path.Combine(AppSourceTree.AppRoot, "..", "..", "THIRD-PARTY-NOTICES.md");

    private static string RealFile => File.ReadAllText(RealFilePath);

    [Fact]
    public void EveryEntryOfTheRealFile_IsParsed_InOrder()
    {
        var expected = RealFile.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
            .Select(line => EntryName().Match(line))
            .Where(match => match.Success)
            .Select(match => match.Groups[1].Value.Replace("`", string.Empty, StringComparison.Ordinal))
            .ToList();

        var document = ThirdPartyNoticesParser.Parse(RealFile);

        Assert.False(document.IsRaw);
        Assert.True(expected.Count >= 10, $"only {expected.Count} entries in the real file");
        Assert.Equal(expected, document.Blocks.Where(b => b.Kind == ThirdPartyNoticeBlockKind.Entry).Select(b => b.Text));
        Assert.Contains(document.Blocks, b => b.Kind == ThirdPartyNoticeBlockKind.Entry && b.Text.StartsWith("Hugeicons Free", StringComparison.Ordinal));
        Assert.All(document.Blocks.Where(b => b.Kind == ThirdPartyNoticeBlockKind.Entry),
            entry => Assert.Contains("licensed under", entry.Detail, StringComparison.Ordinal));
    }

    [Fact]
    public void NoNonEmptyLineOfTheRealFile_IsLost()
    {
        var document = ThirdPartyNoticesParser.Parse(RealFile);

        Assert.False(document.IsRaw);
        Assert.Equal(SourceWords(RealFile), RenderedWords(document));
    }

    [Fact]
    public void TheFullHugeiconsMitText_IsKeptLineByLine()
    {
        var lines = RealFile.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var open = Array.FindIndex(lines, l => l.StartsWith("```", StringComparison.Ordinal));
        var close = Array.FindIndex(lines, open + 1, l => l.Trim() == "```");
        var licence = string.Join('\n', lines[(open + 1)..close]);

        var block = Assert.Single(ThirdPartyNoticesParser.Parse(RealFile).Blocks, b => b.Kind == ThirdPartyNoticeBlockKind.Preformatted);

        Assert.Equal(licence, block.Text);
        Assert.StartsWith("MIT License\n\nCopyright (c) 2025 Hugeicons\n", block.Text, StringComparison.Ordinal);
        Assert.EndsWith("SOFTWARE.", block.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void LinksAndMarkup_ArePlainSelectableText()
    {
        var blocks = ThirdPartyNoticesParser.Parse(RealFile).Blocks.Where(b => b.Kind != ThirdPartyNoticeBlockKind.Preformatted).ToList();
        var text = string.Join('\n', blocks.Select(b => b.Text + " " + b.Detail));

        Assert.DoesNotContain("**", text, StringComparison.Ordinal);
        Assert.DoesNotContain("`", text, StringComparison.Ordinal);
        Assert.DoesNotContain("<http", text, StringComparison.Ordinal);
        Assert.Contains("https://hugeicons.com", text, StringComparison.Ordinal);
        Assert.Contains("Bundles the SQLite database engine", text, StringComparison.Ordinal);
        var ssh = Assert.Single(blocks, b => b.Text == "SSH.NET 2026.0.0");
        Assert.Equal("Copyright the SSH.NET contributors; licensed under the MIT License. https://github.com/sshnet/SSH.NET", ssh.Detail);
        var bouncy = Assert.Single(blocks, b => b.Text == "Bouncy Castle Cryptography 2.7.0");
        Assert.StartsWith("(transitive dependency of SSH.NET) — Copyright The Legion", bouncy.Detail, StringComparison.Ordinal);
        Assert.Equal(new[] { (1, "Third-party notices"), (2, "Hugeicons Free - MIT License") },
            blocks.Where(b => b.Kind == ThirdPartyNoticeBlockKind.Heading).Select(b => (b.Level, b.Text)));
    }

    [Fact]
    public void WindowsLineEndings_ParseTheSame()
    {
        var unix = ThirdPartyNoticesParser.Parse(RealFile.Replace("\r\n", "\n", StringComparison.Ordinal));
        var windows = ThirdPartyNoticesParser.Parse(RealFile.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", "\r\n", StringComparison.Ordinal));

        Assert.Equal(unix.Blocks, windows.Blocks);
    }

    [Theory]
    [InlineData("# Notices\n\n- **Unclosed name — Copyright X; MIT.\n")]
    [InlineData("# Notices\n\n- Plain item without a bold name\n- **Good 1.0** — Copyright X; MIT.\n")]
    [InlineData("# Notices\n\n* **Star item 1.0** — Copyright X; MIT.\n")]
    [InlineData("# Notices\n\n- **Good 1.0** — Copyright X; MIT.\n\n```text\nMIT License\nno closing fence\n")]
    [InlineData("# Notices\n\nJust prose, no entries at all.\n")]
    [InlineData("#Notices\n\n- **Good 1.0** — Copyright X; MIT.\n")]
    [InlineData("# Notices\n\n- **Good 1.0** — uses `code with no end.\n")]
    [InlineData("<table><tr><td>Good 1.0</td></tr></table>\n")]
    public void AnUnexpectedShape_ShowsTheRawText_WithNothingDropped(string text)
    {
        var document = ThirdPartyNoticesParser.Parse(text);

        Assert.True(document.IsRaw);
        Assert.Empty(document.Blocks);
        Assert.Equal(text.TrimEnd('\n'), document.RawText);
    }

    [Fact]
    public void AWrappedEntryLine_StaysInItsEntry()
    {
        var document = ThirdPartyNoticesParser.Parse("- **Lib 1.0** — Copyright A;\n  licensed under the MIT License.\n\nAfter.\n");

        Assert.Equal(
            new[]
            {
                new ThirdPartyNoticeBlock(ThirdPartyNoticeBlockKind.Entry, "Lib 1.0", "Copyright A; licensed under the MIT License."),
                new ThirdPartyNoticeBlock(ThirdPartyNoticeBlockKind.Paragraph, "After.")
            },
            document.Blocks);
    }

    [Fact]
    public async Task TheReader_ParsesTheFileItIsGiven()
    {
        var logger = new RecordingLogger();

        var document = await new ThirdPartyNoticesReader(logger, RealFilePath).ReadAsync();

        Assert.NotNull(document);
        Assert.False(document.IsRaw);
        Assert.Empty(logger.Messages);
    }

    [Fact]
    public async Task AMissingFile_IsNull_AndOnlyTheExceptionTypeIsLogged()
    {
        var logger = new RecordingLogger();
        var path = Path.Combine(Path.GetTempPath(), "sva40-" + Guid.NewGuid().ToString("N"), "THIRD-PARTY-NOTICES.md");

        var document = await new ThirdPartyNoticesReader(logger, path).ReadAsync();

        Assert.Null(document);
        var message = Assert.Single(logger.Messages);
        Assert.Contains("DirectoryNotFoundException", message, StringComparison.Ordinal);
        Assert.DoesNotContain("sva40-", message, StringComparison.Ordinal);
        Assert.DoesNotContain("THIRD-PARTY", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEmptyFile_IsNull()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "  \n\n");
            var logger = new RecordingLogger();

            Assert.Null(await new ThirdPartyNoticesReader(logger, path).ReadAsync());
            Assert.Single(logger.Messages);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task AnUnexpectedFile_IsReadAsRawText()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "Some notices in another shape.\n");

            var document = await new ThirdPartyNoticesReader(new RecordingLogger(), path).ReadAsync();

            Assert.NotNull(document);
            Assert.Equal("Some notices in another shape.", document.RawText);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TheReader_ReadsThePackagedCopy_OffTheUiThread()
    {
        var code = AppSourceTree.CodeWithoutComments("Services/ThirdPartyNoticesReader.cs");
        var csproj = File.ReadAllText(AppSourceTree.Full("ServerMonitor.App.csproj"));

        Assert.Contains("Task.Run(", code, StringComparison.Ordinal);
        Assert.Contains("AppContext.BaseDirectory", code, StringComparison.Ordinal);
        Assert.Contains("Path.Combine(\"Notices\", \"THIRD-PARTY-NOTICES.md\")", code, StringComparison.Ordinal);
        Assert.Contains("Link=\"Notices\\THIRD-PARTY-NOTICES.md\"", csproj, StringComparison.Ordinal);
        Assert.DoesNotContain("Http", code, StringComparison.Ordinal);
    }

    /// <summary>The words of every non-empty line, outside fence markers, without Markdown markup.</summary>
    private static List<string> SourceWords(string text) =>
        Words(string.Join('\n', text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
            .Where(line => !line.TrimStart().StartsWith("```", StringComparison.Ordinal))));

    private static List<string> RenderedWords(ThirdPartyNoticesDocument document) =>
        Words(document.RawText ?? string.Join('\n', document.Blocks.Select(b => b.Text + " " + b.Detail)));

    private static List<string> Words(string text) =>
        text.Replace("**", string.Empty, StringComparison.Ordinal)
            .Replace("`", string.Empty, StringComparison.Ordinal)
            .Replace("<", string.Empty, StringComparison.Ordinal)
            .Replace(">", string.Empty, StringComparison.Ordinal)
            .Split([' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)
            .Where(word => word is not ("-" or "—") && word.Any(c => c != '#'))
            .ToList();

    [GeneratedRegex(@"^- \*\*(.+?)\*\*")]
    private static partial Regex EntryName();

    private sealed class RecordingLogger : ILogger<ThirdPartyNoticesReader>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception) + (exception is null ? string.Empty : " " + exception));
    }
}
