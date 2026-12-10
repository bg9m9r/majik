using Majik.Codemod;

// The codemod harness (#5367). See README.md.
//
//   dotnet run --project scripts/codemod -- --list
//   dotnet run --project scripts/codemod -- --rewrite <name> --path <folder|file|glob> [--path ...] --dry-run [--diff]
//   dotnet run --project scripts/codemod -- --rewrite <name> --path <folder> [--limit N]
//   dotnet run --project scripts/codemod -- --self-test

const string Usage = """
    usage:
      codemod --list                                   the rewrites there are
      codemod --self-test                              run every rewrite over its fixtures (CI runs this)
      codemod --rewrite <name> --path <p> [--path <p>] [options]

    options:
      --path <p>        a file, a folder or a glob (*, **, ?) of sources to rewrite; repeatable
      --exclude <p>     a file, folder or glob to leave out of the paths; repeatable
      --dry-run         print what would change (per-file counts, the sites left) and write nothing
      --diff            also print the changed lines of each file
      --check           a dry run that exits 1 when anything would still be rewritten
      --limit <N>       rewrite at most N sites, in path order; the rest are listed as left
      --project <dir>   the folder whose sources make the compilation (default: the folder with the .csproj above each path)
      --reference <dll> an extra assembly to bind against; repeatable (the project's own bin/ output is used when built)
    """;

try
{
    var registry = Registry.All;
    var arguments = new Queue<string>(args);
    string? rewrite = null;
    string? project = null;
    int? limit = null;
    bool dryRun = false, diff = false, check = false, list = false, selfTest = false;
    var paths = new List<string>();
    var excludes = new List<string>();
    var references = new List<string>();

    string Value(string flag) => arguments.Count > 0 ? arguments.Dequeue() : throw new UsageException($"{flag} needs a value");
    while (arguments.Count > 0)
    {
        switch (arguments.Dequeue())
        {
            case "--rewrite": rewrite = Value("--rewrite"); break;
            case "--path": paths.Add(Value("--path")); break;
            case "--exclude": excludes.Add(Value("--exclude")); break;
            case "--project": project = Value("--project"); break;
            case "--reference": references.Add(Value("--reference")); break;
            case "--limit": limit = int.TryParse(Value("--limit"), out var n) && n >= 0 ? n : throw new UsageException("--limit needs a number"); break;
            case "--dry-run": dryRun = true; break;
            case "--diff": diff = true; break;
            case "--check": check = true; dryRun = true; break;
            case "--list": list = true; break;
            case "--self-test": selfTest = true; break;
            case "-h" or "--help": Console.WriteLine(Usage); return 0;
            case var other: throw new UsageException($"unknown argument '{other}'");
        }
    }

    if (list)
    {
        foreach (var r in registry) Console.WriteLine($"{r.Name}\t{r.Description}");
        return 0;
    }
    if (selfTest) return SelfTest.Run(registry, Console.Out);
    if (rewrite is null || paths.Count == 0) throw new UsageException("--rewrite and at least one --path are required");

    var report = Runner.Execute(new RunOptions
    {
        RewriteName = rewrite,
        Paths = paths,
        Exclude = excludes,
        Project = project,
        References = references,
        DryRun = dryRun,
        Limit = limit,
    }, registry);
    ReportWriter.Write(Console.Out, report, diff);
    if (report.Errors.Count > 0) return 1;
    return check && report.Rewritten > 0 ? 1 : 0;
}
catch (UsageException e)
{
    Console.Error.WriteLine($"codemod: {e.Message}");
    Console.Error.WriteLine();
    Console.Error.WriteLine(Usage);
    return 2;
}
