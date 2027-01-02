using System;
using System.Collections.Generic;
using System.CommandLine;
using System.IO;
using System.Linq;
using System.Threading;
using Polypiler.Cli.Checking;
using Polypiler.Core;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;

namespace Polypiler.Cli;

/// <summary>A translation that writes nothing and goes on after a refusal (#4571), for <see cref="CheckCommand"/>.</summary>
public sealed partial class TranslateCommand {

  /// <summary>The options that say what to write, which a check does not take.</summary>
  private static readonly string[] _writing = [Output, DumpIr, TypeReportOption, RemarksOption, ExplainOpt, ExplainTypes];

  /// <summary>The stack of a thread that judges, in bytes: that of the main thread of a process, on which <c>translate</c> runs.</summary>
  private const int JudgeStack = 8 << 20;

  /// <summary>How many functions are worth an import of their own before it is known that one of them is refused.</summary>
  private const int SmallestSet = 16;

  /// <summary>Declares the operands and options of a check: those of a translation but for <see cref="_writing"/>; <c>--to</c> may be left out.</summary>
  /// <param name="command">The command to add the symbols to.</param>
  internal void ConfigureCheck(Command command) {
    command.Arguments.Add(Sources());
    foreach (var option in this.AllOptions().Where(option => !_writing.Contains(option.Name)))
      command.Options.Add(Declared(option));
  }

  /// <summary>Checks a source.</summary>
  /// <param name="parse">The parsed command line, of a command <see cref="ConfigureCheck"/> has declared the symbols of.</param>
  /// <param name="context">The context; it gets the diagnostics of the translation first, so that their exit code is its.</param>
  /// <param name="exitCode">The exit code.</param>
  /// <returns>The report, or <see langword="null"/> where there is nothing to check.</returns>
  internal CheckReport? Check(ParseResult parse, CliContext context, out int exitCode) {
    var options = Given(parse);
    exitCode = (int)ExitCode.UsageError;
    if (!this.Chosen(options, context, out var frontend, out var backend) || (exitCode = Read(Operands(parse), frontend, options, context, out var source)) != (int)ExitCode.Success)
      return null;

    IrModule? module = null;
    var whole = Judged(context, silent => module = Imported(source, frontend, options, silent, out _).Module, source.NameOf, options, backend);
    foreach (var diagnostic in whole.Diagnostics)
      context.Report(diagnostic);

    exitCode = (int)context.Diagnostics.ExitCode;
    if (exitCode == (int)ExitCode.UsageError)
      return null;

    var functions = frontend.ReadsProjects ? CheckedCSharp(source, options, backend, context, whole)
      : module is null ? null
      : module.Functions.Select(function => new CheckedFunction(function.Name, null, 0,
        whole.Translates ? FunctionState.Translates : module.Functions.Count == 1 ? FunctionState.Refused : FunctionState.NotChecked, module.Functions.Count == 1 ? whole.Refusals : [])).ToList();

    // What only a function alone shows, such as what the target refuses behind a refusal of the import.
    var reported = whole.Diagnostics.Select(PlaceOf).ToHashSet();
    foreach (var refusal in (functions ?? []).SelectMany(function => function.Refusals))
      if (reported.Add(PlaceOf(refusal.Diagnostic)))
        context.Report(refusal.Diagnostic);

    return new(frontend.Name, backend?.Name, functions, whole.Refusals);

    static (string, string, string?, int, int) PlaceOf(Diagnostic diagnostic) => (diagnostic.Code, diagnostic.Message, diagnostic.File, diagnostic.Line, diagnostic.Column);
  }

  /// <summary>What came of a translation that wrote nothing.</summary>
  /// <param name="Diagnostics">What it reported.</param>
  /// <param name="Stage">The stage it ended in.</param>
  private sealed record Judgement(IReadOnlyList<Diagnostic> Diagnostics, CheckStage Stage) {

    /// <summary>The errors.</summary>
    public IReadOnlyList<Refusal> Refusals { get; } = [.. Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(diagnostic => new Refusal(Stage, diagnostic))];

    /// <summary>Whether there is nothing against it.</summary>
    public bool Translates => this.Refusals.Count == 0;

  }

  /// <summary>Imports and legalizes something; an exception is the diagnostic <c>translate</c> would end with.</summary>
  private static Judgement Judged(CliContext context, Func<CliContext, IrModule?> import, Func<IrModule, string> nameOf, IReadOnlyDictionary<string, string> options, Backend? backend) {
    var silent = new CliContext(TextWriter.Null, TextWriter.Null, context.CommandLine, DiagnosticsFormat.Text, true, context.WorkingDirectory) { Contributed = context.Contributed };
    var stage = CheckStage.Frontend;
    try {
      if (import(silent) is { } module && backend is not null) {
        stage = CheckStage.Backend;
        IReadOnlyList<Core.Verification.Manifests.ManifestMessage> caveats = [];
        if (Rewritten(nameOf(module), module, options, silent, backend, ref caveats, out _) is { } rewritten)
          Legalized(rewritten.Module, options, silent, backend, null, out _);
      }
    } catch (Exception exception) {
      silent.Report(ExitPolicy.DiagnosticOf(exception));
    }

    return new(silent.Diagnostics.Items, stage);
  }

  /// <summary>
  /// Does numbered pieces of work on threads of their own, as many as there are processors. A piece waits for
  /// threads of the pool, which the parser of C# takes, so that the pool would run out of them.
  /// </summary>
  private static void OnThreads(int count, Action<int> work) {
    var last = -1;
    var threads = Enumerable.Range(0, Math.Min(count, Environment.ProcessorCount)).Select(_ => new Thread(() => {
      for (var index = Interlocked.Increment(ref last); index < count; index = Interlocked.Increment(ref last))
        work(index);
    }, JudgeStack)).ToList();
    threads.ForEach(thread => thread.Start());
    threads.ForEach(thread => thread.Join());
  }

  /// <summary>
  /// Judges each function of C# files as <c>translate --entry</c> would it alone. Functions are judged
  /// together as long as nothing is refused, and a refused set by halves, so that few refusals cost little.
  /// </summary>
  private static List<CheckedFunction> CheckedCSharp(Source source, IReadOnlyDictionary<string, string> options, Backend? backend, CliContext context, Judgement whole) {
    var (files, settings) = CSharpSources(source.Inputs, source.Project, options);
    var functions = new CSharpFunctions(files, settings);
    // What the compiler refuses has no meaning to judge the rest by.
    if (whole.Diagnostics.Any(diagnostic => diagnostic.ExitCode == ExitCode.InvalidSource))
      return [.. functions.All.Select(function => whole.Refusals.Where(refusal => function.Holds(refusal.Diagnostic.File, refusal.Diagnostic.Line, refusal.Diagnostic.Column)).ToList() is { Count: > 0 } own
        ? Found(function, FunctionState.Refused, own)
        : Found(function, FunctionState.NotChecked, []))];

    // A binding belongs to the whole: a function that calls nothing of its library is not refused for it.
    var single = options.Where(option => option.Key != Bind).ToDictionary(StringComparer.Ordinal);
    var refusals = new IReadOnlyList<Refusal>[functions.All.Count];
    var all = Enumerable.Range(0, functions.All.Count).ToList();
    if (whole.Translates) {
      all.ForEach(index => refusals[index] = []);
    } else {
      // A function that needs a refused declaration is refused alone as well, or nearly always; the others hardly ever are.
      var needing = functions.Needing(whole.Refusals.Where(refusal => refusal.Diagnostic.File is not null).Select(refusal => (refusal.Diagnostic.File!, refusal.Diagnostic.Line, refusal.Diagnostic.Column))).ToHashSet();
      var own = all.ToLookup(index => needing.Contains(functions.All[index]));
      List<int[]> sets = [.. own[true].Select(index => new[] { index }), .. own[false].Chunk(Math.Max(SmallestSet, (own[false].Count() + Environment.ProcessorCount - 1) / Environment.ProcessorCount))];
      while (sets.Count > 0) {
        var halves = new int[sets.Count][][];
        OnThreads(sets.Count, set => halves[set] = Judge(sets[set]));
        sets = [.. halves.SelectMany(half => half)];
      }
    }

    var used = Used();
    return [.. functions.All.Select((function, index) => used.Contains(function) ? Found(function, FunctionState.Translates, [])
      : refusals[index].Count > 0 ? Found(function, FunctionState.Refused, refusals[index])
      : Found(function, function.IsGeneric && settings.Instantiations.All(wanted => !function.IsNamed(wanted)) ? FunctionState.NotChecked : FunctionState.Translates, []))];

    // Judges a set, and gives its halves where that says nothing of the single function.
    int[][] Judge(int[] indices) {
      var judgement = Judged(context, silent => {
        var imported = functions.Import([.. indices.Select(index => functions.All[index])]);
        foreach (var diagnostic in imported.Diagnostics)
          silent.Report(diagnostic);

        return imported.Module;
      }, source.NameOf, single, backend);
      if (!judgement.Translates && indices.Length > 1)
        return [indices[..(indices.Length / 2)], indices[(indices.Length / 2)..]];

      foreach (var index in indices)
        refusals[index] = judgement.Refusals;
      return [];
    }

    // Alone, a generic function is lowered for no type at all; a function that translates and needs it says it does.
    HashSet<CSharpFunction> Used() {
      var generic = functions.All.Where(function => function.IsGeneric).ToHashSet();
      var found = new HashSet<CSharpFunction>();
      foreach (var index in all.Where(index => refusals[index].Count == 0 && !functions.All[index].IsGeneric)) {
        if (found.Count == generic.Count)
          break;

        found.UnionWith(functions.NeededBy(functions.All[index]).Where(generic.Contains));
      }

      return found;
    }

    static CheckedFunction Found(CSharpFunction function, FunctionState state, IReadOnlyList<Refusal> refusals) => new(function.Name, function.File, function.Line, state, refusals);
  }

}
