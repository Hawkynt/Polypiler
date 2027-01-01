using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Polypiler.Core;
using Polypiler.Core.Verification.Gates;
using Polypiler.Tooling.Cipher;
using Polypiler.Tooling.Commands;
using Polypiler.Tooling.Toolchains;

namespace Polypiler.Tooling.Corpus;

/// <summary>
/// <c>corpus csharp (&lt;id&gt;... | --all | --folders | --repository &lt;owner/repo&gt;) [--targets csharp,rust,python,perl,go,cpp,jvm,javascript]
/// [--require &lt;target&gt;,...] [--jobs &lt;n&gt;] [--polypiler &lt;path&gt;] [--report &lt;file.md&gt;] [--work &lt;dir&gt;]
/// [--gates &lt;dir&gt; [--commit &lt;sha&gt;]]</c> holds the
/// translations of the entries of <see cref="CSharpCorpusList.RepositoryPath"/> against the original run by
/// <c>dotnet</c> (#2886); <c>--repository</c> takes the entries of one pinned repository (#2980),
/// <c>--folders</c> the whole folders (#4572), for which <c>javascript</c> is a target by default too. It prints
/// the row of every entry and, with <c>--report</c>, writes the table; with <c>--gates</c> it records what every
/// entry reached as evidence of the pair (<see cref="CorpusEvidence"/>, #4575). It fails when an entry cannot be
/// checked, when a target of <c>--require</c> does not pass every case, and when a folder is recorded as
/// passing on a target and no longer does.
/// </summary>
/// <param name="runner">Starts polypiler and the toolchains.</param>
/// <param name="root">The repository root.</param>
public sealed class CSharpCorpusCommand(IProcessRunner runner, string root) {

  /// <summary>The word after <c>corpus</c> the command is invoked by.</summary>
  public const string Verb = "csharp";

  /// <summary>The folder the programs and translations go to below the repository root.</summary>
  public const string Work = "artifacts/corpus-csharp";

  private const string AllTargets = "csharp,rust,python,perl,go,cpp,jvm";

  /// <summary>The names of the targets that have a driver.</summary>
  public static IReadOnlyList<string> Targets { get; } = [.. Names(AllTargets), CSharpCorpusDriver.JavaScriptTarget.Name];

  private static readonly string[] _options = ["--repository", "--targets", "--require", "--jobs", "--polypiler", "--report", "--work", CorpusEvidence.Gates, CorpusEvidence.Commit];

  /// <summary>The source profile of the entries, as <c>spec/languages/csharp</c> names it.</summary>
  public const string Profile = "net10.0";

  /// <summary>Runs the arguments that follow the verb and returns the exit code.</summary>
  public int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error) {
    ArgumentNullException.ThrowIfNull(args);
    ArgumentNullException.ThrowIfNull(output);
    ArgumentNullException.ThrowIfNull(error);
    var ids = new List<string>();
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    var all = false;
    var folders = false;
    for (var index = 0; index < args.Count; ++index) {
      var name = args[index];
      if (name == "--all") {
        all = true;
      } else if (name == "--folders") {
        folders = true;
      } else if (_options.Contains(name)) {
        if (index + 1 == args.Count)
          return Usage(error, $"option '{name}' requires a value");
        options[name] = args[++index];
      } else if (name.StartsWith("--", StringComparison.Ordinal)) {
        return Usage(error, $"unknown option '{name}'");
      } else {
        ids.Add(name);
      }
    }

    var repository = options.GetValueOrDefault("--repository");
    if (new[] { all, folders, ids.Count > 0, repository is not null }.Count(given => given) != 1)
      return Usage(error, "corpus csharp needs one of the entries to check, '--all', '--folders' and '--repository'");

    var names = options.TryGetValue("--targets", out var asked) ? Names(asked) : folders ? [.. Targets] : Names(AllTargets);
    if (names.FirstOrDefault(name => !Targets.Contains(name)) is { } unknown)
      return Usage(error, $"unknown target '{unknown}'");

    var required = Names(options.GetValueOrDefault("--require") ?? "");
    if (required.FirstOrDefault(name => !names.Contains(name)) is { } unchecked_)
      return Usage(error, $"the required target '{unchecked_}' is not checked");

    var jobs = 1;
    if (options.TryGetValue("--jobs", out var count) && (!int.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out jobs) || jobs < 1))
      return Usage(error, $"--jobs needs a number of at least 1, not '{count}'");

    var recorder = CorpusEvidence.Recorder(options, Environment.GetEnvironmentVariable(GateRecorder.CommitVariable), out var problem);
    if (problem is not null)
      return Usage(error, problem);

    try {
      var manifest = CorpusManifest.Load(Path.Combine(root, CorpusManifest.RepositoryPath));
      var list = CSharpCorpusList.Load(root);
      var entries = repository is not null ? Of(repository, list, manifest)
        : all ? list.Entries
        : folders ? list.Folders is { Count: > 0 } listed ? listed : throw CSharpCorpusList.Problem("there is no folder")
        : [.. ids.Distinct().Select(id => list.Entries.Concat(list.Folders ?? []).FirstOrDefault(entry => entry.Id == id) ?? throw CSharpCorpusList.Problem($"there is no entry '{id}'"))];
      var polypiler = CipherCommand.Command(options.GetValueOrDefault("--polypiler") ?? Path.Combine(root, "Polypiler.Cli", "bin", "Release", "net10.0", "polypiler.dll"));
      var harness = new CSharpCorpusHarness(runner, polypiler, manifest, root, Path.GetFullPath(options.GetValueOrDefault("--work") ?? Path.Combine(root, Work))) { KeepIr = recorder is not null };
      IReadOnlyList<KatTarget> targets = [.. names.Select(name => name == CSharpCorpusDriver.JavaScriptTarget.Name ? CSharpCorpusDriver.JavaScriptTarget : KatTarget.Known[name])];
      var rows = Check(harness, entries, targets, jobs, output);
      if (options.TryGetValue("--report", out var report))
        File.WriteAllText(report, Report(File.Exists(report) ? File.ReadAllText(report) : "", rows, targets, repository is not null ? $"--repository {repository}" : all ? "--all" : folders ? "--folders" : string.Join(' ', ids.Distinct()), (chosen, selection) => Header(manifest, chosen, names, selection)));

      if (recorder is not null) {
        var evidence = new CorpusEvidence(recorder, "csharp", Profile, "the original run by dotnet on published and generated inputs", "dotnet");
        foreach (var (target, column) in targets.Select((target, column) => (target, column)))
          evidence.Record(target, [.. rows.Select(row => new CorpusOutcome(row.Entry.Id, $"{Program.Name} corpus {Verb} {row.Entry.Id} --targets {target.Name}", row.Targets[column]))]);
      }

      var failing = rows.Where(row => row.Targets.Any(result => required.Contains(result.Target) && !result.AllPassed)).ToList();
      foreach (var row in failing)
        error.WriteLine($"{Program.Name}: {row.Entry.Id} does not pass every case on every required target");
      var changed = Changed(rows, output, error);
      return failing.Count == 0 && !changed ? Program.Success : Program.Failure;
    } catch (CorpusException exception) {
      foreach (var diagnostic in exception.Diagnostics)
        error.WriteLine(DiagnosticRenderer.ToText(diagnostic));
      return Program.Failure;
    }
  }

  /// <summary>The report of a run: the classes and the folders each have a part of the file, and a run without one of them keeps what the file has (#4572).</summary>
  private static string Report(string before, IReadOnlyList<CSharpCorpusRow> rows, IReadOnlyList<KatTarget> targets, string selection, Func<IReadOnlyList<CSharpCorpusEntry>, string, string> header) {
    var classes = rows.Where(row => !row.Entry.IsFolder).ToList();
    var folders = rows.Where(row => row.Entry.IsFolder).ToList();
    var (kept, section) = CSharpCorpusReport.Split(before);
    if (classes.Count > 0)
      kept = CSharpCorpusReport.Markdown(classes, targets, header([.. classes.Select(row => row.Entry)], selection));
    if (folders.Count > 0)
      section = CSharpCorpusReport.Folders(folders, targets, selection);
    return CSharpCorpusReport.Join(kept, section);
  }

  /// <summary>Names every folder whose state is not the recorded one, and says whether one that passed no longer does.</summary>
  private static bool Changed(IReadOnlyList<CSharpCorpusRow> rows, TextWriter output, TextWriter error) {
    var broken = false;
    foreach (var row in rows)
      foreach (var result in row.Targets) {
        var state = CSharpCorpusEntry.StateOf(result);
        if (row.Entry.States?.GetValueOrDefault(result.Target) is not { } recorded || recorded == state)
          continue;
        broken |= recorded == CSharpCorpusEntry.Passes;
        (recorded == CSharpCorpusEntry.Passes ? error : output).WriteLine($"{Program.Name}: {row.Entry.Id} on {result.Target} is recorded as '{recorded}' in {CSharpCorpusList.RepositoryPath} and is '{state}'");
      }

    return broken;
  }

  /// <summary>Checks the entries side by side; a row is printed as its entry is done. What keeps entries from being checked is reported once all are done.</summary>
  private static CSharpCorpusRow[] Check(CSharpCorpusHarness harness, IReadOnlyList<CSharpCorpusEntry> entries, IReadOnlyList<KatTarget> targets, int jobs, TextWriter output) {
    var rows = new CSharpCorpusRow[entries.Count];
    var problems = new CorpusException?[entries.Count];
    var printing = new object();
    Parallel.For(0, entries.Count, new ParallelOptions { MaxDegreeOfParallelism = jobs }, index => {
      try {
        var row = rows[index] = harness.Check(entries[index], targets);
        lock (printing)
          output.WriteLine($"{row.Entry.Id}: {row.Cases} cases, {row.Vectors} published; {string.Join("; ", row.Targets.Select(result => $"{result.Target} {KatReport.Status(result)}"))}");
      } catch (CorpusException exception) {
        problems[index] = exception;
      }
    });
    var found = problems.OfType<CorpusException>().SelectMany(problem => problem.Diagnostics).ToList();
    return found.Count == 0 ? rows : throw new CorpusException(found);
  }

  /// <summary>The entries whose fixture is pinned in a repository, in the order of the list.</summary>
  private static IReadOnlyList<CSharpCorpusEntry> Of(string repository, CSharpCorpusList list, CorpusManifest manifest)
    => list.Entries.Where(entry => manifest.Fixture(entry.Fixture)?.Repository == repository).ToList() is { Count: > 0 } entries ? entries
      : throw CSharpCorpusList.Problem($"no entry comes from the repository '{repository}'");

  private static string Header(CorpusManifest manifest, IReadOnlyList<CSharpCorpusEntry> entries, IReadOnlyList<string> targets, string selection) {
    var pins = entries.Select(entry => manifest.Fixture(entry.Fixture)!).Select(fixture => fixture.PinOf(manifest.Repository(fixture.Repository)!)).Distinct().ToList();
    return $"""
      # C# corpus: {string.Join(", ", pins.Select(pin => pin.Name).Distinct())}

      Classes of {string.Join(" and ", pins.Select(pin => $"`{pin.Name}` at `{pin.Commit}`"))}, translated from C# and held
      against the unmodified original compiled and run by `dotnet` on the same inputs (#2886): published values, which
      the original has to reproduce first, and generated ones. Written by
      `{Program.Name} corpus {Verb} {selection} --targets {string.Join(',', targets)} --report <file>` from
      `{CSharpCorpusList.RepositoryPath}`.
      """.ReplaceLineEndings("\n");
  }

  private static string[] Names(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

  private static int Usage(TextWriter error, string message) {
    error.WriteLine($"{Program.Name}: error {ToolchainsCommand.UsageCode}: {message}");
    return Program.UsageError;
  }

}
