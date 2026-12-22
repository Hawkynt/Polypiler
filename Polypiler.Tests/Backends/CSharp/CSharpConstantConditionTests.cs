using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Cli;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.CSharp;

/// <summary>
/// A branch on a constant condition (#2624). The IR may hold one, as the JavaScript frontend's <c>if (data == null)</c>
/// for a list nothing absent reaches; written as it stands, the C# compiler reports the branch that never runs as
/// unreachable code (CS0162), which a build with warnings as errors refuses. The emitter writes only the branch that
/// runs. Every file is built for the reference assemblies of its profile without complaint and called; the outcome
/// is the interpreter's.
/// </summary>
[TestFixture]
public sealed class CSharpConstantConditionTests {

  private static readonly IrLocal _p = new("p", IrType.I32);

  private static readonly IrLocal _r = new("r", IrType.I32);

  private static IrConst Int(long value) => new(IrType.I32, value);

  private static IrConst Bool(bool value) => new(IrType.Bool, value ? 1 : 0);

  private static IrBlock Block(params IrStmt[] statements) => new(statements);

  private static IrExpr IsZero(IrExpr value) => new IrBinary(IrBinaryOp.Equal, value, Int(0));

  /// <summary><c>int F(int p)</c> with the local <c>r</c>, declared 0 before the body, returned after it.</summary>
  private static IrModule Function(params IrStmt[] body)
    => new("Constant", [new IrFunction("F", true, IrType.I32, [_p], [_r],
      new IrBlock([new IrDeclare(_r, Int(0)), .. body, new IrReturn(new IrLocalRef(_r))]))]);

  private static IEnumerable<CSharpProfile> Profiles => [CSharpProfile.Net20, CSharpProfile.Net100];

  /// <summary>The module's file for a profile, after the C# compiler built it for the reference assemblies of the profile without complaint.</summary>
  private static string Emitted(IrModule module, CSharpProfile profile) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var text = LegalizedCSharp.Emit(module, profile).Single().Content;
    Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, $"{profile}:\n{text}");
    return text;
  }

  /// <summary>What <c>F(p)</c> returns in the interpreter and in the compiled file, which must agree.</summary>
  private static object Called(IrModule module, string text, int p) {
    var interpreted = IrInterpreter.Call(module, "F", [p]);
    Assert.That(GeneratedCSharp.Compile(text, checkOverflow: true).Method("F").Invoke(null, [p]), Is.EqualTo(interpreted));
    return interpreted!;
  }

  private static IrAssign Set(long value) => new(_r, Int(value));

  /// <summary>Test design, happy path and equivalence classes: a statement <c>if</c> on a constant runs only the branch it takes, and no <c>if</c> is written.</summary>
  private static IEnumerable<TestCaseData> Statements() {
    IEnumerable<TestCaseData> Rows(string name, IrStmt statement, int expected)
      => Profiles.Select(profile => new TestCaseData(statement, expected, profile).SetArgDisplayNames(name, profile.Name));

    return [
      .. Rows("if (false) return", new IrIf(Bool(false), Block(new IrReturn(Int(9))), null), 0),
      .. Rows("if (false) a", new IrIf(Bool(false), Block(Set(1)), null), 0),
      .. Rows("if (true) a else b", new IrIf(Bool(true), Block(Set(1)), Block(Set(2))), 1),
      .. Rows("if (false) a else b", new IrIf(Bool(false), Block(Set(1)), Block(Set(2))), 2),
      .. Rows("if (true) {} else b", new IrIf(Bool(true), Block(), Block(Set(2))), 0)
    ];
  }

  [TestCaseSource(nameof(Statements))]
  public void AnIfOnAConstant_WritesOnlyTheBranchItTakes(IrStmt statement, int expected, CSharpProfile profile) {
    var module = Function(statement);
    var text = Emitted(module, profile);
    Assert.That(text, Does.Not.Contain("if ("));
    Assert.That(Called(module, text, 5), Is.EqualTo(expected));
  }

  /// <summary>Test design, error path: the statements around a constant <c>if</c>, and their effects, stay where they are.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void TheStatementsAroundAConstantIf_KeepTheirEffects(CSharpProfile profile) {
    var module = Function(
      new IrAssign(_r, new IrBinary(IrBinaryOp.Add, new IrLocalRef(_r), new IrLocalRef(_p))),
      new IrIf(Bool(false), Block(new IrReturn(Int(-1))), null),
      new IrAssign(_r, new IrBinary(IrBinaryOp.Multiply, new IrLocalRef(_r), Int(3))));
    Assert.That(Called(module, Emitted(module, profile), 5), Is.EqualTo(15));
  }

  /// <summary>
  /// Test design, boundary: an <c>else if</c> chain whose middle condition is a constant. True, it ends the chain as
  /// a plain <c>else</c>; false, the chain goes on to its <c>else</c>, or has none where there is no other.
  /// </summary>
  private static IEnumerable<TestCaseData> Chains() {
    IEnumerable<TestCaseData> Rows(string name, bool middle, bool last, int[] expected)
      => Profiles.Select(profile => new TestCaseData(middle, last, expected, profile).SetArgDisplayNames(name, profile.Name));

    return [
      .. Rows("else if (true) b else c", true, true, [10, 20]),
      .. Rows("else if (false) b else c", false, true, [10, 30]),
      .. Rows("else if (false) b", false, false, [10, 0]),
      .. Rows("else if (true) b", true, false, [10, 20])
    ];
  }

  [TestCaseSource(nameof(Chains))]
  public void AnElseIfOnAConstant_EndsTheChainWithTheBranchItTakes(bool middle, bool last, int[] expected, CSharpProfile profile) {
    var inner = new IrIf(Bool(middle), Block(Set(20)), last ? Block(Set(30)) : null);
    var module = Function(new IrIf(IsZero(new IrLocalRef(_p)), Block(Set(10)), Block(inner)));
    var text = Emitted(module, profile);
    Assert.That(text.Split("if (").Length - 1, Is.EqualTo(1), text);
    Assert.That(new[] { Called(module, text, 0), Called(module, text, 1) }, Is.EqualTo(expected));
  }

  /// <summary>Test design, equivalence class: a conditional expression on a constant is the operand it takes.</summary>
  [TestCaseSource(nameof(Profiles))]
  public void AConditionalOnAConstant_IsTheOperandItTakes(CSharpProfile profile) {
    var module = Function(
      new IrAssign(_r, new IrConditional(Bool(true), new IrLocalRef(_p), Int(8))),
      new IrAssign(_r, new IrBinary(IrBinaryOp.Add, new IrLocalRef(_r), new IrConditional(Bool(false), Int(100), Int(1)))));
    var text = Emitted(module, profile);
    Assert.That(text, Does.Not.Contain(" ? "));
    Assert.That(Called(module, text, 5), Is.EqualTo(6));
  }

  /// <summary>
  /// Acceptance: the example of #2624, a never-null list tested for null, translates to C# that compiles without
  /// complaint at every profile and gives the value <c>node</c> gives, <c>f(5) = 5</c>.
  /// </summary>
  [TestCaseSource(nameof(Profiles))]
  public void ANeverNullListTestedForNull_CompilesWithoutCS0162(CSharpProfile profile) {
    var directory = Directory.CreateTempSubdirectory("polypiler-2624-");
    try {
      var source = Path.Combine(directory.FullName, "h.js");
      File.WriteAllText(source, """
        export class H {
          constructor() { this.total = 0; }
          /** @param {uint8[]} data @returns {void} */
          Add(data) { if (data == null) return; this.total += data.length; }
        }
        /** @param {number} n @returns {number} */
        export function f(n) { const h = new H(); const l = []; for (let i = 0; i < n; i++) l.push(i); h.Add(l); return h.total; }
        """);
      using var error = new StringWriter();
      var output = Path.Combine(directory.FullName, "out");
      var status = Program.Run(["translate", source, "--from", "javascript", "--to", "csharp", "--profile", profile.Name, "--output", output], TextWriter.Null, error);
      Assert.That((status, error.ToString()), Is.EqualTo(((int)ExitCode.Success, "")));
      var text = File.ReadAllText(Directory.GetFiles(output, "*.cs").Single());
      Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
      Assert.That(GeneratedCSharp.Compile(text, checkOverflow: true).Outcome(new PrototypeCall("f", [5.0])), Is.EqualTo(PrototypeFixture.Show(5.0)));
    } finally {
      directory.Delete(recursive: true);
    }
  }

}
