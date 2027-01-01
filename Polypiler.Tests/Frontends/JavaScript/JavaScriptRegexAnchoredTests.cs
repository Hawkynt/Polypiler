using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// <c>replace</c> with a regular expression anchored at one end (#2854): <c>=+$</c> strips the padding of Base32, <c>^perk[-_]?</c>
/// a prefix. A walk from the anchored end takes what each atom may. The expected texts are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptRegexAnchoredTests {

  private const string Source = """
    export function padding(s) { return s.replace(/=+$/, ''); }
    export function prefix(s) { return s.replace(/^perk[-_]?/, ''); }
    export function prefixCase(s) { return s.replace(/^perk[-_]?/i, ''); }
    export function emptyEnd(s) { return s.replace(/=*$/, 'x'); }
    export function emptyEndAll(s) { return s.replace(/=*$/g, 'x'); }
    export function bounded(s) { return s.replace(/={1,2}$/, 'x'); }
    export function exactly(s) { return s.replace(/={2}$/, 'x'); }
    export function emptyStart(s) { return s.replace(/^x?/g, '-'); }
    export function runStart(s) { return s.replace(/^a*/g, '-'); }
    export function boundedAll(s) { return s.replace(/={0,2}$/g, 'x'); }
    export function lineEnd(s) { return s.replace(/.*$/, '$$'); }
    export function never(s) { return s.replace(/[^\s\S]$/, '!'); }
    """;

  private static ImportResult _imported = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _imported = JavaScriptFrontend.Import("anchored.mjs", Source);
    Assert.That(_imported.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", _imported.Diagnostics));
    Assert.That(IrVerifier.Verify(_imported.Module!), Is.Empty);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_imported.Module!, CSharpProfile.Default)[0].Content, false);
  }

  /// <summary>
  /// Happy path, boundaries and equivalence classes: padding stripped, none, only padding, padding inside, the empty subject; a
  /// prefix with and without its separator, one not at the start, the flag <c>i</c>; an atom that may match nothing at the end, with
  /// and without <c>g</c>; a count with a bound, on it, inside and outside; an empty match at the start; a class of no unit.
  /// </summary>
  [TestCase("padding", "MZXW6===", "MZXW6")]
  [TestCase("padding", "MZ=XW", "MZ=XW")]
  [TestCase("padding", "", "")]
  [TestCase("padding", "===", "")]
  [TestCase("padding", "A=", "A")]
  [TestCase("prefix", "perk-x", "x")]
  [TestCase("prefix", "perkx", "x")]
  [TestCase("prefix", "xperk", "xperk")]
  [TestCase("prefix", "per", "per")]
  [TestCase("prefix", "perk", "")]
  [TestCase("prefixCase", "PERK_y", "y")]
  [TestCase("emptyEnd", "a==", "ax")]
  [TestCase("emptyEndAll", "a==", "axx")]
  [TestCase("emptyEndAll", "ab", "abx")]
  [TestCase("emptyEndAll", "", "x")]
  [TestCase("bounded", "a===", "a=x")]
  [TestCase("bounded", "a=", "ax")]
  [TestCase("bounded", "a", "a")]
  [TestCase("exactly", "a=", "a=")]
  [TestCase("exactly", "a==", "ax")]
  [TestCase("emptyStart", "ab", "-ab")]
  [TestCase("emptyStart", "xab", "-ab")]
  [TestCase("runStart", "aab", "-b")]
  [TestCase("runStart", "", "-")]
  [TestCase("boundedAll", "a===", "a=xx")]
  [TestCase("boundedAll", "a", "ax")]
  [TestCase("lineEnd", "a\nb", "a\n$")]
  [TestCase("lineEnd", "a\n", "a\n$")]
  [TestCase("never", "ab", "ab")]
  public void Replace_IsWhatNodeGives(string function, string subject, string expected) {
    Assert.That(IrInterpreter.Call(_imported.Module!, function, [subject]), Is.EqualTo(expected));
    Assert.That(_compiled.Method(function).Invoke(null, [subject]), Is.EqualTo(expected));
  }

  /// <summary>The Python and the Perl written give node's texts for padding, prefixes and an empty match after a run.</summary>
  [Test, Category("EndToEnd")]
  public void PythonAndPerlWritten_GiveWhatNodeGives() {
    (string Function, string Subject, string Node)[] calls = [
      ("padding", "MZXW6===", "MZXW6"), ("padding", "MZ=XW", "MZ=XW"), ("padding", "", ""), ("padding", "===", ""),
      ("prefix", "perk-x", "x"), ("prefix", "perkx", "x"), ("prefix", "xperk", "xperk"), ("prefix", "per", "per"), ("prefixCase", "PERK_y", "y"),
      ("emptyEndAll", "a==", "axx"), ("boundedAll", "a===", "a=xx"), ("emptyStart", "xab", "-ab")
    ];
    var expected = string.Concat(calls.Select(call => call.Node + ";"));
    var module = _imported.Module!;
    var directory = Directory.CreateTempSubdirectory("ply-anchored-").FullName;
    try {
      var python = PythonEmitter.Emit(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default)[0].Content;
      File.WriteAllText(Path.Combine(directory, "run.py"), $"{python}\nprint({string.Join(" + ", calls.Select(call => $"{Snake(call.Function)}('{call.Subject}') + ';'"))})\n");
      Assert.That(Run(directory, OperatingSystem.IsWindows() ? "python" : "python3", "run.py"), Is.EqualTo(expected), "Python");

      foreach (var file in PerlEmitter.Emit(module)) {
        var path = Path.Combine(directory, file.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, file.Content);
      }

      File.WriteAllText(Path.Combine(directory, "run.pl"), $"use strict; use lib 'lib'; use Anchored; print {string.Join(" . ", calls.Select(call => $"Anchored::{Snake(call.Function)}('{call.Subject}') . ';'"))};\n");
      Assert.That(Run(directory, "perl", "run.pl"), Is.EqualTo(expected), "Perl");
    } finally {
      Directory.Delete(directory, true);
    }
  }

  /// <summary>The name both backends give a function, <c>prefix_case</c> for <c>prefixCase</c>.</summary>
  private static string Snake(string name) => string.Concat(name.Select(letter => char.IsUpper(letter) ? "_" + char.ToLowerInvariant(letter) : letter.ToString()));

  private static string Run(string directory, string program, string script) {
    var start = new ProcessStartInfo(program, [script]) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error.Result);
    return output.Trim();
  }

  /// <summary>Two calls of one anchored pattern share one function of the module; with <c>^</c> the flag <c>g</c> shares it too.</summary>
  [Test]
  public void SamePattern_SharesItsFunction() {
    var module = JavaScriptFrontend.Import("shared.mjs", "export function f(s) { return s.replace(/^a/, '') + s.replace(/^a/g, '') + s.replace(/a$/, '') + s.replace(/a$/g, ''); }").Module!;
    Assert.That(module.Functions.Count(function => function.Name.StartsWith("$replaceAnchored", System.StringComparison.Ordinal)), Is.EqualTo(3));
  }

  /// <summary>The atoms <see cref="RegexOperations.Anchored"/> reads, and the patterns it leaves to others.</summary>
  [TestCase("=+$", "", true, 1)]
  [TestCase("^perk[-_]?", "", false, 5)]
  [TestCase("^(?:ab)", "", null, 0)]
  [TestCase("a", "", null, 0)]
  [TestCase("a$b", "", null, 0)]
  [TestCase("^a+?", "", null, 0)]
  [TestCase("^a?a", "", null, 0)]
  [TestCase("^a??", "", null, 0)]
  [TestCase("^a?b?a", "", null, 0)]
  [TestCase("^a?A", "i", null, 0)]
  [TestCase("^a?A", "", false, 2)]
  [TestCase("^a{2}a", "", false, 2)]
  [TestCase("^(a+)+", "", null, 0)]
  [TestCase("^(a)?", "", false, 1)]
  [TestCase("^", "", null, 0)]
  [TestCase("^$", "", null, 0)]
  [TestCase("^a?b", "", false, 2)]
  public void Anchored_ReadsTheAtoms(string pattern, string flags, bool? atEnd, int atoms) {
    var read = RegexOperations.Anchored(pattern, flags);
    Assert.That(read?.AtEnd, Is.EqualTo(atEnd));
    Assert.That(read?.Atoms.Count ?? 0, Is.EqualTo(atoms));
  }

}
