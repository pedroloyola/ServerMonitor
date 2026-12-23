using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using ServerMonitor.App.Services;
using ServerMonitor.App.Tests.Architecture;

namespace ServerMonitor.App.Tests.Services;

/// <summary>
/// SVA-40: "Licenças de terceiros" shows the packaged <c>THIRD-PARTY-NOTICES.md</c> and then each additional notices
/// file - every entry, every non-empty line (the full licence texts included), links as plain text - and, file by file,
/// the raw text when a file has another shape; an unreadable file never hides the others and is never silent.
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
    [InlineData("# Notices\n\n- Used by: **half bold\n")]
    [InlineData("# Notices\n\nOnly prose and a fence.\n\n```text\n**MIT**\n```\n")]
    [InlineData("# Notices\n\n* **Star item 1.0** — Copyright X; MIT.\n")]
    [InlineData("# Notices\n\n- **Good 1.0** — Copyright X; MIT.\n* Star item 2.0\n")]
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

    /// <summary>The second shape: a heading per package, plain "Label: text" items, prose and the fenced licence.</summary>
    private const string SecondShape =
        "# Additional notices\n\n" +
        "These components ship in this package too.\n\n" +
        "## Example.Library 3.1.0\n\n" +
        "- Used by: `src/Example` (signature checks only).\n" +
        "- Package: https://www.nuget.org/packages/Example.Library/3.1.0\n" +
        "- License: MIT (SPDX `MIT`), reproduced below\n  from the package.\n\n" +
        "```text\nMIT License\n\nCopyright (c) 2026 Example\n\n**THE SOFTWARE IS PROVIDED \"AS IS\"**\n  indented line\n```\n\n" +
        "## Other.Package 1.0.0\n\n" +
        "- License: Apache-2.0.\n";

    [Fact]
    public void TheSecondShape_IsFormatted_WithNothingLost_AndTheFenceKeptExactly()
    {
        var document = ThirdPartyNoticesParser.Parse(SecondShape);

        Assert.False(document.IsRaw);
        Assert.Equal(SourceWords(SecondShape), RenderedWords(document));
        Assert.Equal(new[] { (1, "Additional notices"), (2, "Example.Library 3.1.0"), (2, "Other.Package 1.0.0") },
            document.Blocks.Where(b => b.Kind == ThirdPartyNoticeBlockKind.Heading).Select(b => (b.Level, b.Text)));
        Assert.Equal(
            new[]
            {
                "Used by: src/Example (signature checks only).",
                "Package: https://www.nuget.org/packages/Example.Library/3.1.0",
                "License: MIT (SPDX MIT), reproduced below from the package.",
                "License: Apache-2.0."
            },
            document.Blocks.Where(b => b.Kind == ThirdPartyNoticeBlockKind.Item).Select(b => b.Text));
        var licence = Assert.Single(document.Blocks, b => b.Kind == ThirdPartyNoticeBlockKind.Preformatted);
        Assert.Equal("MIT License\n\nCopyright (c) 2026 Example\n\n**THE SOFTWARE IS PROVIDED \"AS IS\"**\n  indented line", licence.Text);
    }

    [Fact]
    public async Task NoAdditionalFile_ReadsTheMainFileAsToday()
    {
        using var folder = new NoticesFolder();
        folder.Write("THIRD-PARTY-NOTICES.md", RealFile);
        folder.Write("LICENSE.txt", "MIT License");
        var logger = new RecordingLogger();

        var notices = await folder.Reader(logger).ReadAsync();

        var document = Assert.Single(notices.Documents);
        Assert.False(notices.HasUnreadableFile);
        Assert.False(document.IsRaw);
        Assert.Equal(ThirdPartyNoticesParser.Parse(RealFile).Blocks, document.Blocks);
        Assert.Empty(logger.Messages);
    }

    [Fact]
    public async Task TwoFiles_AreBothFormatted_MainFileFirst()
    {
        using var folder = new NoticesFolder();
        folder.Write("THIRD-PARTY-NOTICES.Extra.md", SecondShape);
        folder.Write("THIRD-PARTY-NOTICES.md", RealFile);

        var notices = await folder.Reader(new RecordingLogger()).ReadAsync();

        Assert.False(notices.HasUnreadableFile);
        Assert.Equal(2, notices.Documents.Count);
        Assert.All(notices.Documents, d => Assert.False(d.IsRaw));
        Assert.Equal(ThirdPartyNoticesParser.Parse(RealFile).Blocks, notices.Documents[0].Blocks);
        Assert.Equal(ThirdPartyNoticesParser.Parse(SecondShape).Blocks, notices.Documents[1].Blocks);
    }

    [Fact]
    public async Task AnAdditionalFileWithAnotherShape_IsRawAlone_TheMainFileStaysFormatted()
    {
        using var folder = new NoticesFolder();
        folder.Write("THIRD-PARTY-NOTICES.md", RealFile);
        folder.Write("THIRD-PARTY-NOTICES.Extra.md", "<table>Some notices in another shape.</table>\n");

        var notices = await folder.Reader(new RecordingLogger()).ReadAsync();

        Assert.False(notices.HasUnreadableFile);
        Assert.Equal(2, notices.Documents.Count);
        Assert.False(notices.Documents[0].IsRaw);
        Assert.Equal("<table>Some notices in another shape.</table>", notices.Documents[1].RawText);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("locked")]
    public async Task AnUnreadableAdditionalFile_HidesNothingElse_AndIsNeverSilent(string fault)
    {
        using var folder = new NoticesFolder();
        folder.Write("THIRD-PARTY-NOTICES.md", RealFile);
        folder.Write("THIRD-PARTY-NOTICES.B.md", SecondShape);
        var bad = folder.Write("THIRD-PARTY-NOTICES.A.md", fault == "empty" ? " \n\n" : SecondShape);
        using var lockHandle = fault == "locked" ? Unreadable(bad) : null;
        var logger = new RecordingLogger();

        var notices = await folder.Reader(logger).ReadAsync();

        Assert.True(notices.HasUnreadableFile);
        Assert.Equal(2, notices.Documents.Count);
        Assert.Equal(ThirdPartyNoticesParser.Parse(RealFile).Blocks, notices.Documents[0].Blocks);
        Assert.Equal(ThirdPartyNoticesParser.Parse(SecondShape).Blocks, notices.Documents[1].Blocks);
        var message = Assert.Single(logger.Messages);
        Assert.DoesNotContain("THIRD-PARTY", message, StringComparison.Ordinal);
        Assert.DoesNotContain(folder.Path, message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMissingMainFile_StillShowsTheAdditionalFiles_AndSaysSo()
    {
        using var folder = new NoticesFolder();
        folder.Write("THIRD-PARTY-NOTICES.Extra.md", SecondShape);
        var logger = new RecordingLogger();

        var notices = await folder.Reader(logger).ReadAsync();

        Assert.True(notices.HasUnreadableFile);
        Assert.False(Assert.Single(notices.Documents).IsRaw);
        Assert.Contains("FileNotFoundException", Assert.Single(logger.Messages), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AMissingFolder_ShowsTheUnavailableLine_AndOnlyExceptionTypesAreLogged()
    {
        var logger = new RecordingLogger();
        var path = Path.Combine(Path.GetTempPath(), "sva40-" + Guid.NewGuid().ToString("N"), "Notices");

        var notices = await new ThirdPartyNoticesReader(logger, path).ReadAsync();

        Assert.Empty(notices.Documents);
        Assert.True(notices.HasUnreadableFile);
        Assert.Equal(2, logger.Messages.Count);
        Assert.All(logger.Messages, message =>
        {
            Assert.Contains("DirectoryNotFoundException", message, StringComparison.Ordinal);
            Assert.DoesNotContain("sva40-", message, StringComparison.Ordinal);
            Assert.DoesNotContain("THIRD-PARTY", message, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task AdditionalFiles_AreReadInOrdinalNameOrder()
    {
        using var folder = new NoticesFolder();
        folder.Write("THIRD-PARTY-NOTICES.md", RealFile);
        folder.Write("THIRD-PARTY-NOTICES.beta.md", "- **Beta 1.0** — MIT.\n");
        folder.Write("THIRD-PARTY-NOTICES.Zeta.md", "- **Zeta 1.0** — MIT.\n");
        folder.Write("THIRD-PARTY-NOTICES.alpha.md", "- **Alpha 1.0** — MIT.\n");
        folder.Write("THIRD-PARTY-NOTICES.skip.txt", "- **Skipped 1.0** — MIT.\n");

        var notices = await folder.Reader(new RecordingLogger()).ReadAsync();

        Assert.Equal(4, notices.Documents.Count);
        Assert.Equal(new[] { "Zeta 1.0", "Alpha 1.0", "Beta 1.0" }, notices.Documents.Skip(1).Select(d => d.Blocks.Single().Text));
    }

    [Fact]
    public void AdditionalFileNames_AreOrdinal_AndNeverTheMainFile()
    {
        var names = new[]
        {
            "THIRD-PARTY-NOTICES.md", "THIRD-PARTY-NOTICES.b.md", "THIRD-PARTY-NOTICES.B.md", "THIRD-PARTY-NOTICES..md",
            "THIRD-PARTY-NOTICES.a.md", "third-party-notices.c.md", "THIRD-PARTY-NOTICES.d.txt", "LICENSE.txt", "THIRD-PARTY-NOTICES.e.MD"
        };

        Assert.Equal(new[] { "THIRD-PARTY-NOTICES.B.md", "THIRD-PARTY-NOTICES.a.md", "THIRD-PARTY-NOTICES.b.md" },
            ThirdPartyNoticesReader.AdditionalFileNames(names));
    }

    [Fact]
    public void TheReader_ReadsThePackagedCopy_OffTheUiThread()
    {
        var code = AppSourceTree.CodeWithoutComments("Services/ThirdPartyNoticesReader.cs");
        var csproj = File.ReadAllText(AppSourceTree.Full("ServerMonitor.App.csproj"));

        Assert.Contains("Task.Run(", code, StringComparison.Ordinal);
        Assert.Contains("Path.Combine(AppContext.BaseDirectory, \"Notices\")", code, StringComparison.Ordinal);
        Assert.Contains("MainFileName = \"THIRD-PARTY-NOTICES.md\"", code, StringComparison.Ordinal);
        Assert.Contains("Link=\"Notices\\THIRD-PARTY-NOTICES.md\"", csproj, StringComparison.Ordinal);
        Assert.DoesNotContain("Http", code, StringComparison.Ordinal);
    }

    /// <summary>Makes <paramref name="path"/> unreadable: held open with no sharing on Windows, mode 000 elsewhere.</summary>
    private static IDisposable Unreadable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }

        File.SetUnixFileMode(path, UnixFileMode.None);
        return new Restore(() =>
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        });
    }

    private sealed class Restore(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    private sealed class NoticesFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sva40-" + Guid.NewGuid().ToString("N"));

        public NoticesFolder() => Directory.CreateDirectory(Path);

        public string Write(string name, string text)
        {
            var file = System.IO.Path.Combine(Path, name);
            File.WriteAllText(file, text);
            return file;
        }

        public ThirdPartyNoticesReader Reader(RecordingLogger logger) => new(logger, Path);

        public void Dispose() => Directory.Delete(Path, recursive: true);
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
