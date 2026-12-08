using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ServerMonitor.Connector.Tests;

/// <summary>
/// The executable behind the package's command-line alias stays a stub in this repository: one source file, no
/// references, and nothing that could reach another process, the network, the environment or a file. The alias in
/// both package manifests points at it, with neutral wording, and the packaged build stages it.
/// </summary>
public sealed class ConnectorBoundaryTests
{
    private const string Alias = "serveralyzer-mcp.exe";
    private const string Executable = "ServerAlyzer.Connector.exe";

    // What the stub must never contain. Each pattern has a sample in ForbiddenSamples, and the mutation test proves
    // the guard reports it when it is planted in the real source.
    private static readonly (string Name, Regex Pattern)[] Forbidden =
    [
        ("pipe", new Regex(@"pipe", RegexOptions.IgnoreCase)),
        ("token", new Regex(@"token", RegexOptions.IgnoreCase)),
        ("mcp", new Regex(@"mcp", RegexOptions.IgnoreCase)),
        ("environment read", new Regex(@"GetEnvironmentVariable|ExpandEnvironmentVariables")),
        ("standard input", new Regex(@"Console\s*\.\s*(In\b|Read|OpenStandardInput)")),
        ("network", new Regex(@"System\s*\.\s*Net|Socket|Http|WebClient|Dns\b")),
        ("process", new Regex(@"System\s*\.\s*Diagnostics|Process\b")),
        ("file system", new Regex(@"System\s*\.\s*IO\s*\.\s*(File|Directory)|\bFile\s*\.|\bDirectory\s*\.|FileStream|Registry")),
        ("native code", new Regex(@"DllImport|LibraryImport|\bextern\b|\bunsafe\b|Marshal\b")),
        ("reflection", new Regex(@"System\s*\.\s*Reflection|Assembly\s*\.\s*Load|Activator\b|Type\s*\.\s*GetType")),
        ("edition", new Regex(@"\bPro\b|licen[cs]e|entitlement", RegexOptions.IgnoreCase)),
    ];

    private static readonly string[] ForbiddenSamples =
    [
        "using System.IO.Pipes; var p = new NamedPipeClientStream(\".\", \"x\");",
        "var t = args[0]; // token",
        "var protocol = \"mcp\";",
        "var v = Environment.GetEnvironmentVariable(\"X\");",
        "var line = Console.ReadLine();",
        "using var c = new System.Net.Sockets.TcpClient();",
        "System.Diagnostics.Process.Start(\"app\");",
        "var text = File.ReadAllText(\"x\");",
        "[DllImport(\"kernel32\")] static extern int Beep(int a, int b);",
        "var a = System.Reflection.Assembly.Load(\"x\");",
        "if (edition == Pro) { }",
    ];

    [Fact]
    public void TheStub_IsOneSourceFile()
    {
        var sources = StubSources().Select(f => Path.GetFileName(f)).ToArray();

        Assert.Equal(["Program.cs"], sources);
    }

    [Fact]
    public void TheStub_HasNothingForbidden()
    {
        var findings = StubSources().SelectMany(f => Scan(File.ReadAllText(f)).Select(n => $"{Path.GetFileName(f)}: {n}")).ToList();

        Assert.Empty(findings);
    }

    [Fact]
    public void TheGuard_ReportsEachForbiddenThing_PlantedInTheRealSource()
    {
        Assert.Equal(Forbidden.Length, ForbiddenSamples.Length);
        var program = File.ReadAllText(StubSources().Single());

        for (var i = 0; i < Forbidden.Length; i++)
        {
            var mutated = program.Replace("    private static int Main()", ForbiddenSamples[i] + "\n    private static int Main()", StringComparison.Ordinal);
            Assert.NotEqual(program, mutated);
            Assert.Contains(Forbidden[i].Name, Scan(mutated));
        }
    }

    [Fact]
    public void TheStubProject_IsALeaf_WithTheFixedExecutableName()
    {
        var project = XDocument.Load(StubProjectPath());
        var names = project.Descendants().Select(e => e.Name.LocalName).ToHashSet();

        Assert.DoesNotContain("ProjectReference", names);
        Assert.DoesNotContain("PackageReference", names);
        Assert.DoesNotContain("Reference", names);
        Assert.DoesNotContain("Compile", names);
        Assert.DoesNotContain("Import", names);
        Assert.Equal("WinExe", Property(project, "OutputType"));
        Assert.Equal(Path.GetFileNameWithoutExtension(Executable), Property(project, "AssemblyName"));
    }

    [Theory]
    [InlineData("Package.appxmanifest")]
    [InlineData("Package.Dev.appxmanifest")]
    public void EachManifest_DeclaresTheOneAlias_OnTheStubExecutable(string manifestName)
    {
        var extension = AliasExtension(manifestName);

        Assert.Equal(Executable, (string?)extension.Attribute("Executable"));
        Assert.Equal("Windows.FullTrustApplication", (string?)extension.Attribute("EntryPoint"));
        var aliases = extension.Descendants().Where(e => e.Name.LocalName == "ExecutionAlias").ToList();
        Assert.Single(aliases);
        Assert.Equal(Alias, (string?)aliases[0].Attribute("Alias"));
    }

    [Theory]
    [InlineData("Package.appxmanifest")]
    [InlineData("Package.Dev.appxmanifest")]
    public void EachManifest_DescribesTheAlias_InNeutralWords(string manifestName)
    {
        var extension = AliasExtension(manifestName);
        var words = extension.DescendantsAndSelf().SelectMany(e => e.Attributes()).Select(a => a.Value)
            .Concat(extension.NodesBeforeSelf().OfType<XComment>().TakeLast(1).Select(c => c.Value));
        var edition = new Regex(@"\b(pro|premium|paid|pago|paga|purchase|compra|licen[cs]e|licen[cç]a|subscription|assinatura)\b",
            RegexOptions.IgnoreCase);

        Assert.All(words, w => Assert.False(edition.IsMatch(w), $"edition wording in the alias entry: {w}"));
    }

    [Fact]
    public void ThePackagedBuild_StagesTheStub_AndChecksItsSubsystem()
    {
        var app = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "ServerMonitor.App", "ServerMonitor.App.csproj"));

        foreach (var file in new[] { ".exe", ".dll", ".deps.json", ".runtimeconfig.json" })
        {
            Assert.Contains($"Link=\"ServerAlyzer.Connector{file}\"", app, StringComparison.Ordinal);
        }
        Assert.Contains("<VerifyPeSubsystem ExecutablePath=\"$(ConnectorPackageStage)ServerAlyzer.Connector.exe\"", app, StringComparison.Ordinal);
        Assert.Contains(@"ServerMonitor.Connector\ServerMonitor.Connector.csproj", app, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Assert-PackageIdentity.ps1")]
    [InlineData("Assert-PackageRuntime.ps1")]
    [InlineData("Assert-DistributionPrivacy.ps1")]
    public void TheReleaseChecks_ExpectTheStubInThePackage(string script)
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), "tools", "release", script));

        Assert.Contains($"'{Executable}'", text, StringComparison.Ordinal);
    }

    internal static List<string> Scan(string source) =>
        Forbidden.Where(f => f.Pattern.IsMatch(source)).Select(f => f.Name).ToList();

    private static XElement AliasExtension(string manifestName)
    {
        var manifest = XDocument.Load(Path.Combine(RepositoryRoot(), "src", "ServerMonitor.App", manifestName));
        var extensions = manifest.Descendants()
            .Where(e => e.Name.LocalName == "Extension" && (string?)e.Attribute("Category") == "windows.appExecutionAlias")
            .ToList();
        Assert.Single(extensions);
        return extensions[0];
    }

    private static string? Property(XDocument project, string name) =>
        project.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value;

    private static string StubProjectPath() =>
        Path.Combine(RepositoryRoot(), "src", "ServerMonitor.Connector", "ServerMonitor.Connector.csproj");

    private static IEnumerable<string> StubSources()
    {
        var directory = Path.GetDirectoryName(StubProjectPath())!;
        var separator = Path.DirectorySeparatorChar;
        return Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{separator}obj{separator}", StringComparison.Ordinal)
                        && !f.Contains($"{separator}bin{separator}", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ServerMonitor.slnx")))
        {
            directory = directory.Parent;
        }
        return directory?.FullName ?? throw new DirectoryNotFoundException("Could not locate ServerMonitor.slnx from test output.");
    }
}
