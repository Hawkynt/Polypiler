using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// A list that holds numbers or <c>null</c> (#2676): the LT decoders of the Cipher corpus fill a list with <c>null</c> and store a
/// byte into every element later. The list is one of optional integers in the IR; a read under ToNumber makes 0 of <c>null</c> as
/// JavaScript does, and <c>=== null</c> tests the element. A list only <c>null</c> reaches holds optional doubles. The expected values
/// are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptOptionalListTests {

  private const string Source = """
    export function overwritten() { const s = []; s.push(null); s[0] = 5; return s[0] + 1; }
    export function tested() { const s = []; s.push(null); return s[0] === null; }
    export function counted() { const s = []; s.push(null); return s[0] + 1; }
    export function doubled() { const s = []; s.push(null); s.push(4); return s[0] * 2 + s[1]; }
    export function element() { const s = []; s.push(null); s.push(7); return s[0]; }
    /** @param {int32} k */
    export function filled(k) {
      /** @type {uint8[]} */
      const s = [];
      for (let i = 0; i < k; ++i) s.push(null);
      let left = 0;
      for (let i = 0; i < k; ++i) if (s[i] === null) left++;
      for (let i = 1; i < k; ++i) s[i] = (i * 3) & 0xff;
      return s.length * 100 + left * 10 + (k > 0 && s[0] === null ? 1 : 0);
    }
    """;

  /// <summary>Each call with what node gives for it.</summary>
  private static readonly (string Function, int? Argument, object? Expected)[] _calls = [
    ("overwritten", null, 6.0),
    ("tested", null, true),
    ("counted", null, 1.0),
    ("doubled", null, 4.0),
    ("element", null, null),
    ("filled", 0, 0.0),
    ("filled", 1, 111.0),
    ("filled", 3, 331.0)
  ];

  private static IrModule Imported() {
    var result = JavaScriptFrontend.Import("optional.mjs", Source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static object[] Arguments(int? argument) => argument is { } given ? [given] : [];

  /// <summary>Happy path, boundaries and equivalence classes in the interpreter and in C#: a list of no, one and three elements.</summary>
  [Test]
  public void TheInterpreterAndCSharp_ComputeWhatNodeComputes() {
    var module = Imported();
    var compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(module, CSharpProfile.Default)[0].Content, false);
    foreach (var (function, argument, expected) in _calls) {
      Assert.That(IrInterpreter.Call(module, function, Arguments(argument)), Is.EqualTo(expected), $"interpreter {function}({argument})");
      Assert.That(compiled.Method(function).Invoke(null, Arguments(argument)), Is.EqualTo(expected), $"C# {function}({argument})");
    }
  }

  /// <summary>The lists are of optional numbers: of the stated byte, of the integers stored, of doubles where only null reaches.</summary>
  [TestCase("filled", "list<u8?>")]
  [TestCase("overwritten", "list<i32?>")]
  [TestCase("counted", "list<f64?>")]
  public void TheList_IsOfOptionalNumbers(string function, string type)
    => Assert.That(IrTree.Nodes(Imported().Functions.Single(candidate => candidate.Name == function).Body).OfType<IrLocalRef>().Select(local => local.Local.Type.ToString()), Has.Some.EqualTo(type));

  /// <summary>
  /// Boundary: a list of doubles that null reaches stays a list of doubles, as it was before, so a null stored into it is refused; an
  /// absent value that only flows into it, such as the result of <c>pop</c>, keeps working as it did.
  /// </summary>
  [Test]
  public void AListOfDoublesThatNullReaches_StaysRefused()
    => Assert.That(JavaScriptFrontend.Import("halves.mjs", "export function halves() { const s = []; s.push(null); s.push(0.5); return s.length; }").Diagnostics.Select(diagnostic => diagnostic.Message),
      Has.Some.EqualTo("'null' is not supported yet"));

  /// <summary>Python and Perl write the module.</summary>
  [Test]
  public void PythonAndPerl_WriteTheModule() {
    var module = Imported();
    Assert.That(PythonEmitter.Check(IrBlockValues.Lower(module, PythonEmitter.BlockValueForms), PythonProfile.Default), Is.Empty);
    Assert.That(PerlEmitter.Check(module), Is.Empty);
  }

  /// <summary>Rust writes the list as a vector of options (#2812).</summary>
  [Test]
  public void Rust_WritesTheListAsAVectorOfOptions() {
    var (exitCode, _, error, work) = Translate("--to", "rust");
    try {
      Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success), error);
      Assert.That(string.Concat(Directory.GetFiles(Path.Combine(work, "out"), "*.rs", SearchOption.AllDirectories).Select(File.ReadAllText)), Does.Contain("Vec<Option<i32>>"));
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>The Python the command writes computes what node computes.</summary>
  [Test, Category("EndToEnd")]
  public void ThePythonWritten_ComputesWhatNodeComputes() {
    var (exitCode, _, error, work) = Translate("--to", "python");
    try {
      Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success), error);
      var calls = string.Join(", ", _calls.Select(call => $"(\"{call.Function}\", [{call.Argument}])"));
      File.WriteAllText(Path.Combine(work, "out", "run.py"), $$"""
        import optional
        for name, arguments in [{{calls}}]:
            value = getattr(optional, name)(*arguments)
            print("None" if value is None else repr(value) if isinstance(value, bool) else repr(float(value)))
        """);
      Assert.That(Run(OperatingSystem.IsWindows() ? "python" : "python3", Path.Combine(work, "out"), "-B", "run.py"),
        Is.EqualTo(_calls.Select(call => call.Expected switch { null => "None", true => "True", var value => FormattableString.Invariant($"{value:0.0}") })));
    } finally {
      Directory.Delete(work, true);
    }
  }

  /// <summary>The Perl the command writes computes what node computes; <c>null</c> is <c>undef</c>.</summary>
  [Test, Category("EndToEnd")]
  public void ThePerlWritten_ComputesWhatNodeComputes() {
    var (exitCode, _, error, work) = Translate("--to", "perl");
    try {
      Assert.That(exitCode, Is.EqualTo((int)ExitCode.Success), error);
      var calls = string.Join(", ", _calls.Select(call => $"['{call.Function}', [{call.Argument}]]"));
      File.WriteAllText(Path.Combine(work, "out", "run.pl"), $$"""
        use strict;
        use warnings;
        use Optional;
        for my $call ({{calls}}) {
          my $value = Optional->can($call->[0])->(@{$call->[1]});
          print defined $value ? "$value\n" : "undef\n";
        }
        """);
      Assert.That(Run("perl", Path.Combine(work, "out"), "-Ilib", "run.pl"),
        Is.EqualTo(_calls.Select(call => call.Expected switch { null => "undef", true => "1", var value => FormattableString.Invariant($"{value}") })));
    } finally {
      Directory.Delete(work, true);
    }
  }

  private static string[] Run(string program, string directory, params string[] arguments) {
    var start = new ProcessStartInfo(program, arguments) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true };
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    var problem = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, problem);
    return output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
  }

  private static (int ExitCode, string Output, string Error, string Directory) Translate(params string[] options) {
    var work = Directory.CreateTempSubdirectory("polypiler-optional-list-").FullName;
    File.WriteAllText(Path.Combine(work, "optional.mjs"), Source);
    using var output = new StringWriter();
    using var error = new StringWriter();
    var exitCode = Program.Run(["translate", Path.Combine(work, "optional.mjs"), "--from", "javascript", "--output", Path.Combine(work, "out"), .. options], output, error);
    return (exitCode, output.ToString(), error.ToString(), work);
  }

}
