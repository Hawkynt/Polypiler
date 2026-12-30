using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.IR;

namespace Polypiler.Tests.VolatileAccess;

public sealed partial class VolatileTargetTests {

  // ---------------------------------------------------------------- JavaScript (#2051)

  /// <summary>
  /// Which profile writes a volatile access of which element type: integers of up to 32 bits from ES2017, 64-bit
  /// ones from ES2020 with BigInt64Array, never floating point. Test design rows 3, 4 and 5.
  /// </summary>
  [TestCase("es2015", "i32", false)]
  [TestCase("es2017", "i32", true)]
  [TestCase("es2017", "u8", true)]
  [TestCase("es2017", "u16", true)]
  [TestCase("es2017", "i64", false)]
  [TestCase("es2020", "i64", true)]
  [TestCase("es2020", "u64", true)]
  [TestCase("es2022", "f32", false)]
  [TestCase("es2022", "f64", false)]
  [TestCase("es5", "i32", false)]
  public void JavaScript_WritesAVolatileAccessWhereAtomicsTakesTheArray(string level, string element, bool written) {
    var type = _elements.Single(candidate => candidate.ToString() == element);
    var profile = JavaScriptProfile.Parse(level);
    var problems = LegalizedJavaScript.Check(Accessors(type), profile);
    if (!written) {
      Assert.That(problems.Select(problem => $"{problem.Code}: {problem.Message}"),
        Has.Some.EqualTo($"PLY1152: 'volatile access through volatile span<{element}>' cannot be expressed in JavaScript profile '{profile.LevelName}'"));
      return;
    }

    Assert.That(problems, Is.Empty);
    var text = LegalizedJavaScript.Emit(Accessors(type), profile).Single().Content;
    Assert.That(text, Does.Contain("Atomics.load(array, index)").And.Contain("Atomics.store(array, index, value)").And.Contain("$aload(").And.Contain("$astore("));
  }

  /// <summary>The ES5 profile with typed arrays still has no Atomics; the table names both entries from 2017.</summary>
  [Test]
  public void JavaScript_TheTable_HasAtomicsFrom2017() {
    Assert.That(LegalizedJavaScript.Check(Accessors(IrType.I32), JavaScriptProfile.Parse("es5", typedArrays: true)), Has.Some.Property("Code").EqualTo("PLY1152"));
    Assert.That(JavaScriptCapabilities.Standard["Atomics.load"].Since, Is.EqualTo(2017));
    Assert.That(JavaScriptCapabilities.Standard["Atomics.store"].Since, Is.EqualTo(2017));
  }

  /// <summary>The scenarios: send calls Atomics.store twice, the loop of poll reads with Atomics.load.</summary>
  [Test]
  public void JavaScript_ThePollingLoopAndTheTwoStores_UseAtomics() {
    var text = LegalizedJavaScript.Emit(Imported(), JavaScriptProfile.Parse("es2017")).Single().Content;
    var send = Function(text, "send");
    Assert.That(send.Split("$astore(").Length - 1, Is.EqualTo(2), text);
    Assert.That(Function(text, "poll"), Does.Match(@"while \([^\n]*\$aload\(status, 0\)"), text);
  }

  private static string Function(string text, string name) {
    var start = text.IndexOf($"function {name}(", StringComparison.Ordinal);
    var end = text.IndexOf("\n}", start, StringComparison.Ordinal);
    return text[start..end];
  }

  /// <summary>Every integer type round-trips through node, a 64-bit one as a BigInt, and an index outside the view throws.</summary>
  [Test, Category("EndToEnd")]
  public void JavaScript_EachIntegerType_RoundTripsOnNode() {
    var work = Directory.CreateTempSubdirectory("polypiler-volatile-js-").FullName;
    var lines = new List<string>();
    try {
      foreach (var (element, index) in _elements.Where(element => element.IsInteger).Select((element, index) => (element, index))) {
        File.WriteAllText(Path.Combine(work, $"r{index}.mjs"), LegalizedJavaScript.Emit(Accessors(element), JavaScriptProfile.Default).Single().Content);
        var wide = element.Kind is IrTypeKind.I64 or IrTypeKind.U64;
        var storage = element.Kind switch {
          IrTypeKind.I8 => "Int8Array",
          IrTypeKind.U8 => "Uint8Array",
          IrTypeKind.I16 => "Int16Array",
          IrTypeKind.U16 => "Uint16Array",
          IrTypeKind.I32 => "Int32Array",
          IrTypeKind.U32 => "Uint32Array",
          IrTypeKind.I64 => "BigInt64Array",
          _ => "BigUint64Array"
        };
        var value = wide ? "5n" : "5";
        lines.Add($"{{ const m = await import('./r{index}.mjs'); const a = new {storage}(2); m.Poke(a, 1, {value}); let trapped = false; try {{ m.Peek(a, 2); }} catch (e) {{ trapped = true; }} console.log(String(a[1] === {value} && m.Peek(a, 1) === {value} && trapped)); }}");
      }

      File.WriteAllText(Path.Combine(work, "run.mjs"), string.Join("\n", lines));
      var start = new ProcessStartInfo("node", ["run.mjs"]) { WorkingDirectory = work, RedirectStandardOutput = true, RedirectStandardError = true };
      using var process = Process.Start(start)!;
      var output = process.StandardOutput.ReadToEnd();
      var error = process.StandardError.ReadToEnd();
      process.WaitForExit();
      Assert.That(process.ExitCode, Is.Zero, error);
      Assert.That(output.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'), Has.Length.EqualTo(8).And.All.EqualTo("true"));
    } finally {
      Directory.Delete(work, true);
    }
  }

}
