using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Kotlin;
using Polypiler.Core.Backends.Msil;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Backends.Rust.Syntax;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Core.Optimize.Target;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// <c>Math.random</c>, <c>performance.now</c> and <c>Date.now</c> (#2574): the random number is the host
/// operation <see cref="IrHostOp.Random"/>, an <c>f64</c> in [0, 1) that moves the state of its source;
/// <c>performance.now</c> is the monotonic clock in milliseconds and <c>Date.now</c> the wall clock in
/// whole milliseconds since 1970 (ECMA-262 21.3.2.27 and 21.4.3.1, W3C High Resolution Time). C# and
/// JavaScript write them, Python as <c>random.random()</c>, <c>time.perf_counter_ns()</c> and <c>time.time_ns()</c>
/// (#2585), Rust with helpers of its standard library (#2584), Perl as <c>rand()</c> and through
/// <c>Time::HiRes</c> (#2586), PowerBASIC with <c>RND</c>, <c>TIMER</c> and <c>DATE$</c> (#2587); a backend
/// without the host refuses them by a diagnostic.
/// </summary>
[TestFixture]
public sealed class JavaScriptRandomAndClockTests {

  private const string Source = """
    export function draw() { return Math.random(); }
    export function same() { return Math.random() === Math.random(); }
    export function waste() { Math.random(); return 1; }
    export function now() { return performance.now(); }
    export function elapsed() { const a = performance.now(); const b = performance.now(); return b - a; }
    export function wall() { return Date.now(); }
    """;

  /// <summary>2026-01-02T03:04:05.25Z plus 999 999 ns: the whole milliseconds are 1767323045250.</summary>
  private const long Wall = 1767323045250999999;

  private static IrModule Imported(string source = Source) {
    var result = JavaScriptFrontend.Import("random.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static FixedHost Host(int seed = 0) => new([], new Dictionary<string, string>()) { RandomSeed = seed, WallClock = Wall, MonotonicClock = 1_500_000 };

  private static double[] Draws(FixedHost host, int count) {
    var instance = IrInterpreter.InstantiateHosted(Imported(), host);
    return [.. Enumerable.Range(0, count).Select(_ => (double)instance.Call("draw", [])!)];
  }

  private static int RandomsIn(IrModule module, string function)
    => IrTree.Nodes(module.Functions.Single(candidate => candidate.Name == function).Body).OfType<IrHost>().Count(operation => operation.Op == IrHostOp.Random);

  /// <summary>Happy path and boundaries: every draw is at least 0 and below 1, never 1; the draws differ.</summary>
  [Test]
  public void Interpreter_DrawsFromTheHalfOpenUnitInterval() {
    var draws = Draws(Host(), 1000);
    Assert.That(draws, Has.All.GreaterThanOrEqualTo(0.0).And.All.LessThan(1.0));
    Assert.That(draws.Distinct().Count(), Is.GreaterThan(990));
  }

  /// <summary>Equivalence classes: the same seed draws the same numbers, another seed others.</summary>
  [Test]
  public void Interpreter_DrawsWhatTheSeedGives() {
    var seven = Draws(Host(7), 8);
    Assert.That(Draws(Host(7), 8), Is.EqualTo(seven));
    Assert.That(Draws(Host(8), 8), Is.Not.EqualTo(seven));
  }

  /// <summary>Error path: without a host the interpreter refuses the draw rather than invent a number.</summary>
  [Test]
  public void Interpreter_WithoutAHost_RefusesTheDraw()
    => Assert.That(() => IrInterpreter.Instantiate(Imported()).Call("draw", []), Throws.Exception.With.Message.Contains("no host"));

  /// <summary>The clocks: performance.now in fractional milliseconds, Date.now in whole ones; two readings of a fixed clock are equal.</summary>
  [Test]
  public void Interpreter_ReadsTheClocksInMilliseconds() {
    var instance = IrInterpreter.InstantiateHosted(Imported(), Host());
    Assert.That((instance.Call("now", []), instance.Call("elapsed", []), instance.Call("wall", [])), Is.EqualTo(((object)1.5, (object)0.0, (object)1767323045250.0)));
  }

  /// <summary>The operation: an f64 without operands, which reads and moves the random source and is never free of effects.</summary>
  [Test]
  public void TheOperation_IsAnEffectfulF64WithoutOperands() {
    var draw = IrHost.Of(IrHostOp.Random);
    Assert.That((draw.Type, IrHostOperations.OperandsOf(IrHostOp.Random).Count, IrHostOperations.Name(IrHostOp.Random)), Is.EqualTo((IrType.F64, 0, "HostRandom")));
    Assert.That(IrPurity.IsSideEffectFreeNode(draw), Is.False);
    var effects = IrHostEffects.Of(draw);
    Assert.That((effects.Reads.Single(), effects.Writes.Single()), Is.EqualTo((IrResources.Of(IrResourceKind.Random), IrResources.Of(IrResourceKind.Random))));
  }

  /// <summary>Error path of the verifier: a draw with an operand, or of another type.</summary>
  [Test]
  public void TheVerifier_RefusesADrawWithAnOperandOrOfAnotherType() {
    static IReadOnlyList<string> Problems(IrHost operation)
      => [.. IrVerifier.Verify(new IrModule("M", [new IrFunction("f", true, IrType.Void, [], [], new IrBlock([new IrExprStmt(operation), new IrReturn(null)]))])).Select(problem => problem.Message)];
    Assert.That(Problems(new IrHost(IrHostOp.Random, IrType.F64, [new IrConst(IrType.I32, 1)])), Has.Some.Contains("HostRandom takes 0 operands, not 1"));
    Assert.That(Problems(new IrHost(IrHostOp.Random, IrType.I64, [])), Has.Some.Contains("HostRandom has the type i64, expected f64"));
  }

  /// <summary>The module format keeps the draw.</summary>
  [Test]
  public void TheModuleFormat_KeepsTheDraw()
    => Assert.That(RandomsIn(IrModuleFormat.Read(IrModuleFormat.Write(Imported())), "same"), Is.EqualTo(2));

  /// <summary>The optimizer neither merges two draws nor drops one whose value is unused.</summary>
  [Test]
  public void TheOptimizer_KeepsEveryDraw() {
    var optimized = Optimizer.Run(Imported(), new OptimizerOptions()).Module;
    Assert.That((RandomsIn(optimized, "same"), RandomsIn(optimized, "waste")), Is.EqualTo((2, 1)));
  }

  /// <summary>Error path of the frontend: an argument to a function that takes none is refused by name.</summary>
  [TestCase("export function f() { return Math.random(1); }", "Math.random with 1 arguments")]
  [TestCase("export function f() { return performance.now(1); }", "performance.now with 1 arguments")]
  [TestCase("export function f() { return Date.now(1, 2); }", "Date.now with 2 arguments")]
  public void AnArgument_IsRefused(string source, string refusal) {
    var result = JavaScriptFrontend.Import("arity.mjs", source);
    Assert.That(result.Module, Is.Null);
    Assert.That(string.Join("\n", result.Diagnostics), Does.Contain(refusal));
  }

  /// <summary>Equivalence class: a binding of the file named performance or Date is no clock.</summary>
  [Test]
  public void ABindingOfTheFile_IsNoClock() {
    var module = Imported("class Clock { now() { return 3; } }\nexport function f() { const performance = new Clock(); return performance.now(); }");
    Assert.That(module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrHost>(), Is.Empty);
  }

  /// <summary>
  /// JavaScript writes the language's own random number and the clock helpers, on every level; the draw
  /// needs nothing beyond the capability table.
  /// </summary>
  [TestCase("es5")]
  [TestCase("es2022")]
  public void JavaScript_WritesMathRandom(string level) {
    var profile = JavaScriptProfile.Parse(level, "cjs", null);
    Assert.That(LegalizedJavaScript.Check(Imported(), profile), Is.Empty);
    var text = LegalizedJavaScript.Emit(Imported(), profile).Single().Content;
    Assert.That(text, Does.Contain("Math.random()").And.Contain("$clockMono").And.Contain("$clockWall"));
    var draw = LegalizedJavaScript.Emit(DrawOnly(), profile).Single().Content;
    Assert.That(GeneratedJavaScript.Problems(draw, profile), Is.Empty, draw);
  }

  /// <summary>C# draws through one shared source; the compiled draws lie in [0, 1) and differ, the clocks run.</summary>
  [Test]
  public void CSharp_DrawsFromTheSharedSource() {
    var text = LegalizedCSharp.Emit(Imported(), CSharpProfile.Net100)[0].Content;
    Assert.That(text, Does.Contain("HostRandom.Next()").And.Contain("NextDouble()").And.Contain("HostClock.Monotonic()"));
    var compiled = GeneratedCSharp.Compile(text, false);
    var draws = Enumerable.Range(0, 200).Select(_ => (double)compiled.Method("draw").Invoke(null, [])!).ToArray();
    Assert.That(draws, Has.All.GreaterThanOrEqualTo(0.0).And.All.LessThan(1.0));
    Assert.That(draws.Distinct().Count(), Is.GreaterThan(190));
    Assert.That((double)compiled.Method("wall").Invoke(null, [])!, Is.GreaterThan(1.7e12));
  }

  private static IEnumerable<CSharpProfile> CSharpProfiles => [CSharpProfile.Net20, CSharpProfile.Net100];

  /// <summary>Boundaries of the profiles: the oldest and the newest compiler accept the draw.</summary>
  [TestCaseSource(nameof(CSharpProfiles))]
  [Category("Slow")]
  public void CSharp_TheOldestAndNewestProfile_AcceptTheDraw(CSharpProfile profile) {
    var text = LegalizedCSharp.Emit(Imported(), profile)[0].Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
  }

  private static string Python(PythonCapabilities? capabilities = null) {
    var module = PythonEmitter.Legalize(Imported(), () => PrecomputedImplementations.Module, PythonProfile.Default, FloatMode.Accurate, capabilities);
    Assert.That(PythonEmitter.Check(module, PythonProfile.Default, capabilities), Is.Empty);
    return PythonEmitter.Emit(module, PythonProfile.Default, capabilities).Single().Content;
  }

  /// <summary>#2585: Python draws with <c>random</c> and reads the clocks of <c>time</c>, each imported once, in every profile.</summary>
  [Test]
  public void Python_DrawsWithRandom_AndReadsTheClocksOfTime() {
    var text = Python();
    Assert.That(text, Does.Contain("\nimport random\n").And.Contain("\nimport time\n"));
    Assert.That(text, Does.Contain("random.random()").And.Contain("time.perf_counter_ns()").And.Contain("time.time_ns()"));
    Assert.That(text.Split("random.random()").Length - 1, Is.EqualTo(4), "draw, both of same, waste");
    foreach (var name in new[] { PythonCapabilities.Random, PythonCapabilities.MonotonicClock, PythonCapabilities.WallClock })
      Assert.That(PythonProfile.Names.Select(PythonProfile.Parse).All(profile => PythonCapabilities.Standard.Has(name, profile)), Is.True, name);
  }

  /// <summary>Error path: a table whose profile lacks one of them refuses the module by name, never by an internal error.</summary>
  [TestCase(PythonCapabilities.Random)]
  [TestCase(PythonCapabilities.MonotonicClock)]
  [TestCase(PythonCapabilities.WallClock)]
  public void Python_AProfileWithoutTheOperation_RefusesByName(string missing) {
    var table = new PythonCapabilities(PythonCapabilities.Standard.Entries.Select(entry => entry.Name == missing ? entry with { Since = 99 } : entry));
    var module = PythonEmitter.Legalize(Imported(), () => PrecomputedImplementations.Module, PythonProfile.Default, FloatMode.Accurate, table);
    var problems = PythonEmitter.Check(module, PythonProfile.Default, table);
    Assert.That(problems.Select(problem => problem.Code), Has.None.EqualTo("PLY0001"));
    Assert.That(problems.Select(problem => problem.Message), Has.Some.Contains("Host"));
  }

  /// <summary>The program Python runs: a thousand draws in [0, 1), two readings of the monotonic clock in order, the wall clock within a second.</summary>
  [Test, Category("EndToEnd")]
  public void Python_TheProgram_DrawsAndReadsAsJavaScriptDoes() {
    var script = Python() + """


      import time as _host
      draws = [draw() for _ in range(1000)]
      print(all(0.0 <= value < 1.0 for value in draws), len(set(draws)) > 1, elapsed() >= 0.0, now() >= 0.0)
      print(abs(wall() - _host.time() * 1000.0) < 1000.0, waste(), same())
      """;
    var start = new ProcessStartInfo("python3", ["-I", "-c", script]) { RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    var error = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error + "\n" + script);
    Assert.That(output.ReplaceLineEndings("\n"), Is.EqualTo("True True True True\nTrue 1 False\n"), script);
  }

  private static string Rust(RustProfile profile, RustCapabilities? capabilities = null) {
    var module = RustEmitter.Legalize(Imported(), () => PrecomputedImplementations.Module, profile, capabilities);
    Assert.That(RustEmitter.Check(module, profile, capabilities), Is.Empty, profile.Name);
    return RustEmitter.Emit(module, profile, capabilities, TargetPassOptions.Default, null).Files.Single(file => file.Path == "src/random.rs").Content;
  }

  /// <summary>#2584: Rust draws with SplitMix64 in an atomic static and reads Instant and SystemTime, with no crate.</summary>
  [Test]
  public void Rust_DrawsAndReadsTheClocksWithTheStandardLibrary() {
    var text = Rust(RustProfile.Default);
    Assert.That(text, Does.Contain("fn ply_random() -> f64").And.Contain("fn ply_monotonic_clock() -> i64").And.Contain("fn ply_wall_clock() -> i64"));
    Assert.That(text, Does.Contain("static PLY_RANDOM_STATE: std::sync::atomic::AtomicU64 = std::sync::atomic::AtomicU64::new(0);")
      .And.Contain("static PLY_MONOTONIC_START: std::sync::OnceLock<std::time::Instant> = std::sync::OnceLock::new();").And.Contain("std::time::UNIX_EPOCH"));
    Assert.That(text.Split("ply_random()").Length - 1, Is.EqualTo(5), "the helper, draw, both of same, waste");
    Assert.That(RustSyntaxReader.Read(text).Items, Is.Not.Empty);
  }

  /// <summary>Boundaries: each operation from the Rust that has what it needs - SystemTime 1.8, so every profile down to rust2018 at 1.31; AtomicU64 1.34; OnceLock 1.70 - so rust2021 at its 1.56 refuses the monotonic clock and a later rust-version takes it.</summary>
  [TestCase(RustCapabilities.HostWallClock, "1.31", true)]
  [TestCase(RustCapabilities.HostRandom, "1.33", false)]
  [TestCase(RustCapabilities.HostRandom, "1.34", true)]
  [TestCase(RustCapabilities.HostMonotonicClock, "1.69", false)]
  [TestCase(RustCapabilities.HostMonotonicClock, "1.70", true)]
  public void Rust_EachOperationNeedsItsRelease(string capability, string version, bool has) {
    Assert.That(RustProfile.TryParse("rust2021", version, out var profile, out _) || RustProfile.TryParse("rust2018", version, out profile, out _), Is.True);
    Assert.That(RustCapabilities.Default.Has(capability, profile!), Is.EqualTo(has));
  }

  /// <summary>Error path: a profile without an operation refuses the module by name, never by an internal error.</summary>
  [TestCase(RustCapabilities.HostRandom)]
  [TestCase(RustCapabilities.HostMonotonicClock)]
  [TestCase(RustCapabilities.HostWallClock)]
  public void Rust_AProfileWithoutTheOperation_RefusesByName(string missing) {
    var table = RustCapabilities.Default.With(missing, null);
    var module = RustEmitter.Legalize(Imported(), () => PrecomputedImplementations.Module, RustProfile.Default, table);
    var problems = RustEmitter.Check(module, RustProfile.Default, table);
    Assert.That(problems.Select(problem => problem.Code), Has.None.EqualTo("PLY0001"));
    Assert.That(problems.Select(problem => problem.Message), Has.Some.Contains("'Host'"));
  }

  /// <summary>The program rustc builds at every profile that has the three: a thousand draws in [0, 1), two readings of the monotonic clock in order, the wall clock within a second.</summary>
  [Test, Category("EndToEnd")]
  public void Rust_TheProgram_DrawsAndReadsAsJavaScriptDoes() {
    RustProfile.TryParse("rust2021", "1.70", out var rust2021, out _);
    foreach (var profile in new[] { rust2021!, RustProfile.Rust2024 }) {
      var module = RustEmitter.Legalize(Imported(), () => PrecomputedImplementations.Module, profile);
      var files = RustEmitter.Emit(module, profile, null, TargetPassOptions.Default, null).Files;
      var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ply-rs-random-" + System.Guid.NewGuid().ToString("N"));
      try {
        foreach (var file in files) {
          var path = System.IO.Path.Combine(directory, file.Path);
          System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
          System.IO.File.WriteAllText(path, file.Content);
        }

        var library = System.IO.Path.Combine(directory, "librandom.rlib");
        Run("rustc", directory, "--edition", profile.Edition.ToString(System.Globalization.CultureInfo.InvariantCulture), "--crate-type", "lib", "--crate-name", "random", "-D", "warnings", "-o", library, "src/lib.rs");
        System.IO.File.WriteAllText(System.IO.Path.Combine(directory, "main.rs"), """
          use random::random::*;
          fn main() {
              let draws: Vec<f64> = (0..1000).map(|_| draw()).collect();
              let first = draws[0];
              println!("{} {} {} {}", draws.iter().all(|value| (0.0..1.0).contains(value)), draws.iter().any(|value| *value != first), elapsed() >= 0.0, now() >= 0.0);
              let host = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).unwrap().as_millis() as f64;
              println!("{} {} {}", (wall() - host).abs() < 1000.0, waste(), same());
          }
          """);
        Run("rustc", directory, "--edition", profile.Edition.ToString(System.Globalization.CultureInfo.InvariantCulture), "--extern", "random=" + library, "-o", "driver", "main.rs");
        Assert.That(Run(System.IO.Path.Combine(directory, "driver"), directory).ReplaceLineEndings("\n"), Is.EqualTo("true true true true\ntrue 1 false\n"), profile.Name);
      } finally {
        if (System.IO.Directory.Exists(directory))
          System.IO.Directory.Delete(directory, true);
      }
    }
  }

  private static string Run(string program, string directory, params string[] arguments) {
    var start = new ProcessStartInfo(program, arguments) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, program + ": " + error.Result + output);
    return output;
  }

  private static string Perl(PerlProfile profile) {
    var module = PerlEmitter.Legalize(Imported(), () => PrecomputedImplementations.Module, profile);
    Assert.That(PerlEmitter.Check(module, profile), Is.Empty, profile.Name);
    return PerlEmitter.Emit(module, profile).Single(file => file.Path.EndsWith(".pm", System.StringComparison.Ordinal)).Content;
  }

  /// <summary>#2586: Perl draws with rand and reads the clocks of Time::HiRes, in nanoseconds, from Perl 5.8 on.</summary>
  [TestCase("perl/5.8")]
  [TestCase("perl/5")]
  public void Perl_DrawsWithRand_AndReadsTheClocksOfTimeHiRes(string name) {
    var text = Perl(PerlProfile.Parse(name));
    Assert.That(text, Does.Contain("Time::HiRes::clock_gettime(Time::HiRes::CLOCK_MONOTONIC())").And.Contain("Time::HiRes::gettimeofday()"));
    Assert.That(text.Split("rand()").Length - 1, Is.EqualTo(4), "draw, both of same, waste");
    Assert.That(PerlProfile.Parse(name).HasHighResolutionTime, Is.True);
  }

  /// <summary>Error path: Perl 5.6, which has no Time::HiRes in its core, refuses the clocks by name and still draws.</summary>
  [Test]
  public void Perl56_RefusesTheClocksByName_AndStillDraws() {
    var module = PerlEmitter.Legalize(Imported(), () => PrecomputedImplementations.Module, PerlProfile.Perl56);
    var problems = PerlEmitter.Check(module, PerlProfile.Perl56);
    Assert.That(problems.Select(problem => problem.Code), Has.None.EqualTo("PLY0001"));
    Assert.That(problems.Select(problem => problem.Message), Has.Some.Contains("MonotonicClock").And.Some.Contains("WallClock").And.None.Contains("Random"));
    Assert.That(PerlEmitter.Check(PerlEmitter.Legalize(DrawOnly(), () => PrecomputedImplementations.Module, PerlProfile.Perl56), PerlProfile.Perl56), Is.Empty);
  }

  /// <summary>The program perl runs: a thousand draws in [0, 1), two readings of the monotonic clock in order, the wall clock within a second.</summary>
  [Test, Category("EndToEnd")]
  public void Perl_TheProgram_DrawsAndReadsAsJavaScriptDoes() {
    var module = PerlEmitter.Legalize(Imported(), () => PrecomputedImplementations.Module, PerlProfile.Default);
    var files = PerlEmitter.Emit(module, PerlProfile.Default);
    var directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ply-pl-random-" + System.Guid.NewGuid().ToString("N"));
    try {
      foreach (var file in files) {
        var path = System.IO.Path.Combine(directory, file.Path);
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, file.Content);
      }

      var pm = files.Single(file => file.Path.EndsWith(".pm", System.StringComparison.Ordinal)).Path;
      var package = System.IO.Path.GetFileNameWithoutExtension(pm);
      var folder = System.IO.Path.GetDirectoryName(pm)!.Replace('\\', '/');
      var script = $$"""
        use strict; use warnings; use lib '{{folder}}'; use {{package}}; require Time::HiRes;
        my @draws = map { {{package}}::draw() } 1 .. 1000;
        my %seen = map { $_ => 1 } @draws;
        print join(' ', (grep { $_ < 0 || $_ >= 1 } @draws) ? 0 : 1, keys(%seen) > 1 ? 1 : 0, {{package}}::elapsed() >= 0 ? 1 : 0, {{package}}::now() >= 0 ? 1 : 0), "\n";
        print join(' ', abs({{package}}::wall() - Time::HiRes::time() * 1000) < 1000 ? 1 : 0, {{package}}::waste(), {{package}}::same() ? 1 : 0), "\n";
        """;
      var start = new ProcessStartInfo(Polypiler.Tests.Backends.Perl.PerlTool.Executable, ["-e", script]) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
      using var process = Process.Start(start)!;
      var error = process.StandardError.ReadToEndAsync();
      var output = process.StandardOutput.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error.Result + "\n" + string.Join("\n", files.Select(file => file.Content)));
      Assert.That(output.ReplaceLineEndings("\n"), Is.EqualTo("1 1 1 1\n1 1 0\n"));
    } finally {
      if (System.IO.Directory.Exists(directory))
        System.IO.Directory.Delete(directory, true);
    }
  }

  private static string PowerBasic(PowerBasicProfile profile) {
    var module = PowerBasicEmitter.Legalize(Imported(), () => PrecomputedImplementations.Module, profile);
    Assert.That(PowerBasicEmitter.Check(module, profile), Is.Empty, profile.Name);
    return PowerBasicEmitter.Emit(module, profile, TargetPassOptions.Default).Files.Single().Content;
  }

  /// <summary>#2587: every PowerBASIC profile draws with RND, seeded once from TIMER, and reads both clocks from TIMER and DATE$.</summary>
  [TestCase("powerbasic/pb35")]
  [TestCase("powerbasic/pb36")]
  public void PowerBasic_DrawsWithRnd_AndReadsTheClocksOfDos(string name) {
    var text = PowerBasic(PowerBasicProfile.Parse(name)).ReplaceLineEndings("\n");
    Assert.That(text, Does.Contain("FUNCTION PlyRandom#()\n  STATIC seeded AS INTEGER\n  IF seeded = 0 THEN\n    RANDOMIZE TIMER\n"));
    Assert.That(text, Does.Contain("FUNCTION PlyMonotonic&&()\n  STATIC last AS EXT, days AS EXT\n").And.Contain("FUNCTION PlyWallClock&&()").And.Contain("d = DATE$"));
    Assert.That(text.Split("PlyRandom#").Length - 1, Is.EqualTo(7), "declare, header, return, draw, both of same, waste");
  }

  /// <summary>The helpers read back into the tree they were printed from: STATIC and RANDOMIZE are statements of the reader.</summary>
  [Test]
  public void PowerBasic_TheHostHelpers_RoundTrip() {
    var text = PowerBasic(PowerBasicProfile.Default).ReplaceLineEndings("\n");
    var start = text.IndexOf("\nFUNCTION PlyRandom#()", System.StringComparison.Ordinal) + 1;
    var end = text.IndexOf("END FUNCTION", start, System.StringComparison.Ordinal) + "END FUNCTION".Length;
    var procedure = Polypiler.Core.Backends.PowerBasic.Syntax.PbSyntaxReader.Procedures(text[start..end]).Single();
    Assert.That(procedure.Body[0], Is.TypeOf<Polypiler.Core.Backends.PowerBasic.Syntax.PbLocal>().With.Property("IsStatic").True);
    Assert.That(((Polypiler.Core.Backends.PowerBasic.Syntax.PbIf)procedure.Body[1]).Branches[0].Body[0], Is.TypeOf<Polypiler.Core.Backends.PowerBasic.Syntax.PbRandomize>());
    Assert.That(Polypiler.Core.Backends.PowerBasic.Printing.PbPrinter.Print(procedure).ReplaceLineEndings("\n"), Is.EqualTo(text[start..end] + "\n"));
  }

  private static IrModule DrawOnly() => Imported("export function draw() { return Math.random(); }");

  /// <summary>Error path: a backend without the host refuses the draw by a diagnostic, never by an internal error.</summary>
  [Test]
  public void OtherBackends_RefuseTheDrawByADiagnostic() {
    var refusals = new Dictionary<string, IReadOnlyList<Diagnostic>> {
      ["kotlin"] = KotlinEmitter.Check(DrawOnly(), KotlinProfile.Default),
      ["msil"] = MsilEmitter.Check(DrawOnly())
    };
    foreach (var (backend, problems) in refusals) {
      Assert.That(problems, Is.Not.Empty, backend);
      Assert.That(problems.Select(problem => problem.Code), Has.None.EqualTo("PLY0001"), backend);
      Assert.That(problems.Select(problem => problem.Message), Has.Some.Contains("Host"), backend);
    }
  }

}
