using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A branch that throws gives no value (#4462, #4722): it has no owner, is never null and is written as the statement that
/// leaves. A test for null that throws leaves a value that is never null, which needs no <c>Option</c>; a constructor that
/// lets an exception out is made through a <c>Result</c>.
/// </summary>
[TestFixture]
public sealed class ThrownChoiceEmitTests {

  private static IEnumerable<string> Programs => RustThrownChoiceCases.Sources.Keys;

  private static IrModule Import(string source) => CSharpFrontend.Import("thrown.cs", source).Module!;

  private static string Text(string source, RustProfile? profile = null) => RustCrates.ModuleText(RustCrates.Emit(Import(source), profile));

  private static string Program(string name) => Text(RustThrownChoiceCases.Sources[name]);

  [TestCaseSource(nameof(Programs))]
  public void Interpreter_GivesWhatDotNetGives(string program) {
    var module = Import(RustThrownChoiceCases.Sources[program]);
    Assert.That(new[] { 0, 3, 7 }.Select(n => PrototypeFixture.InterpretedOutcome(module, new PrototypeCall("F", [n]))), Is.EqualTo(RustThrownChoiceCases.Expected[program]));
  }

  [Test]
  public void EveryProgram_TranslatesUnderBothTrapPolicies([ValueSource(nameof(Programs))] string program, [Values] RustTrapPolicy policy) {
    var profile = RustProfile.Default.WithTrapPolicy(policy);
    Assert.That(RustCrates.Check(RustCrates.Prepared(Import(RustThrownChoiceCases.Sources[program]), profile), profile), Is.Empty);
  }

  [Test]
  public void AnArrayOrAThrowNothingCatches_IsAPanicInItsBranch()
    => Assert.That(Text("""using System; public static class V { public static byte[] F(int n) => n == 0 ? [] : throw new ArgumentException("n"); }"""),
      Does.Match(@"pub fn f\(n: i32\) -> Vec<u8> \{\s+if n == 0 \{\s+Vec::new\(\)\s+\} else \{\s+panic!\(""\w+""\)\s+\}\s+\}"));

  [Test]
  public void AThrowTheFunctionHandsOn_IsAStatementOfItsBranch()
    => Assert.That(Program("array made"), Does.Match(@"\} else \{\s+return Err\(ply_error\([^;]*\)\);\s+\}"));

  [Test]
  public void AnArrayAConstructorKeepsOrThrows_IsAVectorWithoutAnOption()
    => Assert.That(Program("array kept"), Does.Contain("d: Vec<u8>,").And.Contain("ply_non_null(&d).to_vec()"));

  [Test]
  public void ABorrowedArrayThatIsNoNull_IsLentWithoutADereference([Values("array or null", "array tested")] string program)
    => Assert.That(Program(program), Does.Contain("let b_2: &[i32] = if").Or.Contain("let b: &[i32] = if").And.Not.Contain("*ply_non_null"));

  [Test]
  public void AnObjectOrAThrow_IsNeverNullAfterwards()
    => Assert.That(Program("object or null"), Does.Contain("let c: Rc<Box> = if b.is_none()"));

  [Test]
  public void AStringOrAThrow_IsNeverNullAfterwards()
    => Assert.That(Program("string or null"), Does.Contain("let t: Vec<u16> = if s.is_none()"));

  [Test]
  public void AMakerWhoseConstructorThrows_HandsTheExceptionOn() {
    Assert.That(Program("object kept"), Does.Match(@"-> Result<Rc<Self>, Rc<PlyError>> \{\s+let this = Rc::new\(Self::default\(\)\);\s+this\.init\(r#box\)\?;\s+Ok\(this\)\s+\}"));
    Assert.That(Program("array kept"), Does.Match(@"-> Result<Self, Rc<PlyError>> \{\s+let mut this = Self::default\(\);\s+this\.init\(d\)\?;\s+Ok\(this\)\s+\}"));
  }

  [Test]
  public void AMakerWhoseConstructorThrowsNothing_GivesTheObject()
    => Assert.That(Program("object made"), Does.Contain("pub fn new(v: i32) -> Rc<Self> {").And.Not.Contain("Result<Rc<Self>"));

  [Test]
  public void AMakerUnderTheTrapPolicyResult_HandsATrapOn()
    => Assert.That(Text("""public class H { readonly int _v; public H(int v) { _v = 8 / v; } public int V => _v; } public static class S { public static int F(int n) => new H(n).V; }""", RustProfile.Default.WithTrapPolicy(RustTrapPolicy.Result)),
      Does.Contain("-> Result<Self, Error>").And.Contain("this.init(v)?;").And.Contain("H::new(n)?"));

  [Test]
  public void AFallbackThatLeaves_IsAnArmOfAMatch() {
    Assert.That(Program("number or nothing"), Does.Match(@"match s \{\s+Some\(value\) => value,\s+None => return Err\("));
    Assert.That(Program("number or a call that throws"), Does.Match(@"match s \{\s+Some\(value\) => Some\(value\),\s+None => m\(n\)\?,"));
  }

  [Test]
  public void AFallbackThatStays_IsAClosure()
    => Assert.That(Text("""public static class V { static int H(int n) => n * 2; public static int F(int n) { int? s = n > 3 ? null : n; return s ?? H(n); } }"""), Does.Contain(".unwrap_or_else(|| "));

  [Test]
  public void AViewOrAThrow_IsRefusedByName() {
    var module = Import("""using System; public static class V { static int H(ReadOnlySpan<byte> d) => d[0]; static int G(ReadOnlySpan<byte> d, int n) => H(n > 0 ? d : throw new ArgumentException("n")); public static int F(int n) => G(new byte[] { 1, 3 }, n); }""");
    var problems = RustCrates.Check(RustCrates.Prepared(module));
    Assert.That(problems.Select(problem => problem.Code), Is.All.EqualTo("PLY1550").And.Not.Empty);
    Assert.That(problems[0].Message, Does.Contain("a view of Conditional"));
  }

  /// <summary>A variable given a choice of two that may be null, and whether what it holds still may be: the guard is the variable's own, on the side that throws.</summary>
  [TestCase("x == null ? throw new E(\"x\") : x", false)]
  [TestCase("x != null ? x : throw new E(\"x\")", false)]
  [TestCase("M(n) ?? throw new E(\"x\")", false)]
  [TestCase("x == null ? x : throw new E(\"x\")", true)]
  [TestCase("x != null ? throw new E(\"x\") : x", true)]
  [TestCase("x == null ? throw new E(\"x\") : y", true)]
  [TestCase("x != null ? y : throw new E(\"x\")", true)]
  [TestCase("n > 1 ? throw new E(\"x\") : x", true)]
  [TestCase("M(n) == null ? throw new E(\"x\") : x", true)]
  [TestCase("x == null ? y : x", true)]
  public void AValueTestedForNull_IsNoOptionWhereTheTestThrows(string choice, bool optional) {
    AssertKept("Box", "new Box(n)", "Rc<Box>", choice, optional);
    AssertKept("string", "\"abc\"", "Vec<u16>", choice, optional);
  }

  [TestCase("ReferenceEquals(x, null) ? throw new E(\"x\") : x")]
  [TestCase("ReferenceEquals(null, x) ? throw new E(\"x\") : x")]
  public void AnObjectComparedWithNull_IsNoOptionWhereTheTestThrows(string choice) => AssertKept("Box", "new Box(n)", "Rc<Box>", choice, false);

  private static void AssertKept(string type, string value, string held, string choice, bool optional) {
    var text = Text($$"""
      using System;
      public class E : Exception { public E(string m) : base(m) { } }
      public class Box { public int Value; public Box(int v) => Value = v; }
      public static class S {
        static {{type}}? M(int n) => n > 2 ? null : {{value}};
        static int Use({{type}}? v) => v == null ? 1 : 2;
        static int G({{type}}? x, {{type}}? y, int n) { var kept = {{choice}}; return Use(kept); }
        public static int F(int n) => G(M(n), M(n + 1), n);
      }
      """);
    Assert.That(text, Does.Contain($"let kept: {(optional ? $"Option<{held}>" : held)} ="));
  }

}
