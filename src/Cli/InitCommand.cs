using System.Text;
using System.Text.RegularExpressions;
using Diffra.Converters;
using Diffra.Engine;
using Diffra.History;
using Diffra.Protocol;
using Diffra.RootFile;

namespace Diffra.Cli;

/// <summary>
/// <c>diffra init</c>: writes a first root file from the files the repository tracks. It proposes only what it can
/// see, and says what each dataset still needs from CI.
/// </summary>
internal static class InitCommand
{
    internal const string Usage = "Usage: init [--project <name>] [-o <file>] [--force]";

    private const string Lines = "lines";

    /// <param name="File">Matches the path of a tracked file.</param>
    /// <param name="From">The glob to read; <c>{0}</c> stands for the matched path.</param>
    /// <param name="Needs">The command whose output it reads, when the repository does not hold the file itself.</param>
    private sealed record Proposal(string File, string Dataset, string Type, string Converter, string From, string? Needs = null);

    // The first match for each dataset wins, so the more telling files come first.
    private static readonly Proposal[] Proposals =
    [
        new(@"\.(cs|fs|vb)proj$", "tests", DatasetCatalog.TestResults, "trx", "artifacts/test-results/*.trx", "dotnet test --logger trx --results-directory artifacts/test-results"),
        new(@"(^|/)vitest\.config\.\w+$", "tests", DatasetCatalog.TestResults, "junit", "artifacts/test-results/*.xml", "vitest run --reporter=junit --outputFile=artifacts/test-results/vitest.xml"),
        new(@"(^|/)jest\.config\.\w+$", "tests", DatasetCatalog.TestResults, "jest", "artifacts/test-results/jest.json", "jest --json --outputFile=artifacts/test-results/jest.json"),
        new(@"(^|/)go\.mod$", "tests", DatasetCatalog.TestResults, "go-test", "artifacts/test-results/go.json", "go test -json ./... > artifacts/test-results/go.json"),
        new(@"(^|/)(pytest\.ini|conftest\.py|pyproject\.toml)$", "tests", DatasetCatalog.TestResults, "junit", "artifacts/test-results/*.xml", "pytest --junit-xml=artifacts/test-results/pytest.xml"),
        new(@"(^|/)(pom\.xml|build\.gradle(\.kts)?)$", "tests", DatasetCatalog.TestResults, "junit", "**/TEST-*.xml", "the build's own test task"),
        new(@"\.(cs|fs|vb)proj$", "coverage", DatasetCatalog.Coverage, "cobertura", "artifacts/test-results/**/coverage.cobertura.xml", "dotnet test --collect:\"XPlat Code Coverage\" --results-directory artifacts/test-results"),
        new(@"(^|/)(vitest|jest)\.config\.\w+$", "coverage", DatasetCatalog.Coverage, "lcov", "coverage/lcov.info", "the test runner's coverage option, with the lcov reporter"),
        new(@"(^|/)go\.mod$", "coverage", DatasetCatalog.Coverage, "go-cover", "artifacts/coverage.out", "go test -coverprofile=artifacts/coverage.out ./..."),
        new(@"(^|/)(pytest\.ini|conftest\.py)$", "coverage", DatasetCatalog.Coverage, "coveragepy", "coverage.json", "coverage json"),
        new(@"\.(cs|fs|vb)proj$", "warnings", DatasetCatalog.Findings, "msbuild", "artifacts/build.log", "dotnet build | tee artifacts/build.log"),
        new(@"(^|/)(\.eslintrc[\w.]*|eslint\.config\.\w+)$", "warnings", DatasetCatalog.Findings, "eslint", "artifacts/eslint.json", "eslint . --format json --output-file artifacts/eslint.json"),
        new(@"(^|/)Cargo\.toml$", "warnings", DatasetCatalog.Findings, "cargo", "artifacts/clippy.json", "cargo clippy --message-format=json > artifacts/clippy.json"),
        new(@"(^|/)ruff\.toml$", "warnings", DatasetCatalog.Findings, "ruff", "artifacts/ruff.json", "ruff check --output-format json --output-file artifacts/ruff.json"),
        new(@"(^|/)tsconfig\.json$", "warnings", DatasetCatalog.Findings, "typescript", "artifacts/tsc.log", "tsc --noEmit | tee artifacts/tsc.log"),
        new(@"(^|/)packages\.lock\.json$", "dependencies", DatasetCatalog.Inventory, "nuget-lock", "**/packages.lock.json"),
        new(@"(^|/)pnpm-lock\.yaml$", "dependencies", DatasetCatalog.Inventory, "pnpm-lock", "**/pnpm-lock.yaml"),
        new(@"(^|/)package-lock\.json$", "dependencies", DatasetCatalog.Inventory, "npm-lock", "**/package-lock.json"),
        new(@"(^|/)yarn\.lock$", "dependencies", DatasetCatalog.Inventory, "yarn-lock", "**/yarn.lock"),
        new(@"(^|/)Cargo\.lock$", "dependencies", DatasetCatalog.Inventory, "cargo-lock", "**/Cargo.lock"),
        new(@"(^|/)go\.mod$", "dependencies", DatasetCatalog.Inventory, "go-mod", "**/go.mod"),
        new(@"(^|/)uv\.lock$", "dependencies", DatasetCatalog.Inventory, "uv-lock", "**/uv.lock"),
        new(@"(^|/)poetry\.lock$", "dependencies", DatasetCatalog.Inventory, "poetry-lock", "**/poetry.lock"),
        new(@"(^|/)Gemfile\.lock$", "dependencies", DatasetCatalog.Inventory, "gemfile-lock", "**/Gemfile.lock"),
        new(@"(^|/)composer\.lock$", "dependencies", DatasetCatalog.Inventory, "composer-lock", "**/composer.lock"),
        new(@"(^|/)(openapi|swagger)[\w.-]*\.(ya?ml|json)$", "api", DatasetCatalog.Contract, "openapi", "{0}"),
        new(@"\.graphqls?$", "graphql", DatasetCatalog.Contract, "graphql", "**/*.graphql"),
        new(@"\.proto$", "protocols", DatasetCatalog.Contract, "protobuf", "**/*.proto"),
        new(@"^\.github/workflows/[^/]+\.ya?ml$", "workflows", DatasetCatalog.Contract, "github-workflows", ".github/workflows/*.yml"),
        new(@"(^|/)CODEOWNERS$", "owners", DatasetCatalog.Contract, "codeowners", "{0}"),
        new(@"(^|/)\.env\.(example|sample|template)$", "settings", DatasetCatalog.Contract, "dotenv", "{0}"),
        new(@"\.(cs|fs|vb|ts|tsx|js|jsx|py|go|rs|java|kt|rb|php|swift|c|cc|cpp|h)$", Lines, DatasetCatalog.Table, Lines, "**/*"),
    ];

    public static int Run(string[] args) => Common.Run(args, Usage, () =>
    {
        var options = Options.Parse(args, ["project", "out"], ["force"]);
        var git = Common.Repository();
        var output = options.Get("out") ?? Path.Combine(git.Directory, RootFileLoader.DefaultFileName);
        if (File.Exists(output) && !options.Has("force"))
        {
            throw new UsageException($"'{output}' is already there. --force replaces it.");
        }

        var tracked = Encoding.UTF8.GetString(git.Run(["ls-files", "-z"])).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var found = Proposals
            .Select(proposal => (Proposal: proposal, Path: Array.Find(tracked, path => Regex.IsMatch(path, proposal.File, RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))))
            .Where(match => match.Path is not null && (match.Proposal.From != "{0}" || match.Path.All(character => char.IsAsciiLetterOrDigit(character) || "/._-".Contains(character, StringComparison.Ordinal))))
            .DistinctBy(match => match.Proposal.Dataset).ToList();
        if (found.Count == 0)
        {
            throw new InvalidDataException("No tracked file says what to measure. 'diffra converters' lists what can be read.");
        }

        var name = options.Get("project") ?? "main";
        var text = Write(name, found.Select(match => (match.Proposal, match.Path!)));
        if (RootFileLoader.Load(text) is { Document: null } invalid)
        {
            throw new UsageException($"The project name '{name}' cannot be used: {invalid.Problems[0].Message}");
        }

        Common.Write(output, text);
        Console.WriteLine($"Wrote {output} with {TextReport.Count(found.Count, "dataset")}.");
        foreach (var need in found.Select(match => match.Proposal).Where(proposal => proposal.Needs is not null))
        {
            Console.WriteLine($"  {need.Dataset} needs: {need.Needs}");
        }

        Console.WriteLine("In each job, run 'diffra record --name <dataset>' after the tool that writes its file, then 'diffra compare' in the last one.");
        return 0;
    });

    private static string Write(string project, IEnumerable<(Proposal Proposal, string Path)> found)
    {
        var text = new StringBuilder("# What Diffra measures here. 'diffra check' says whether it is valid.\n");
        text.Append("schema: ").Append(RootFileLoader.SchemaId).Append("\n\ndatasets:\n");
        var names = new List<string>();
        foreach (var (proposal, path) in found)
        {
            names.Add(proposal.Dataset);
            if (proposal.Needs is { } needs)
            {
                text.Append("  # Needs: ").Append(needs).Append('\n');
            }

            text.Append("  ").Append(proposal.Dataset).Append(":\n    type: ").Append(proposal.Type)
                .Append("\n    from: { ").Append(proposal.Converter).Append(": \"").Append(proposal.From.Replace("{0}", path, StringComparison.Ordinal)).Append("\" }\n");
            if (proposal.Needs is not null)
            {
                // Until the workflow writes the file, a missing dataset should not be reported on every change.
                text.Append("    required: false\n");
            }
        }

        text.Append("\nprojects:\n  ").Append(project).Append(":\n    datasets:\n");
        foreach (var name in names)
        {
            text.Append("      ").Append(name).Append(name == Lines ? ": null # shown, not judged\n" : ": recommended\n");
        }

        return text.ToString();
    }
}
