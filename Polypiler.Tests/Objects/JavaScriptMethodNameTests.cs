using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Frontends.CSharp;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Objects;

/// <summary>
/// The names of overloads and overrides in JavaScript (#4905), which finds a method by its name alone: an
/// override has the name of what it overrides, whatever stands before it, and a method that a call may ask the
/// same object for has another one. The expected values are those of the C# source built by the C# compiler.
/// </summary>
[TestFixture]
public sealed class JavaScriptMethodNameTests {

  private const string Base = "public class B { public virtual int T() => 1; } ";

  /// <summary>
  /// The types and the body of <c>F(int n)</c> of each program, by its name, and the same program in Kotlin where the C#
  /// frontend refuses a method below one of its name.
  /// </summary>
  internal static readonly IReadOnlyDictionary<string, (string Types, string Body, string? Kotlin)> Programs = new Dictionary<string, (string, string, string?)> {
    ["an overload before the override"] = (Base + "public class D : B { public int T(int x) => 100 + x; public override int T() => 2; }",
      "B b = new D(); return b.T() * 1000 + new D().T(n);",
      "open class B { open fun T(): Int = 1 }\nclass D : B() { fun T(x: Int): Int = 100 + x\n override fun T(): Int = 2 }\nfun F(n: Int): Int { val b: B = D(); return b.T() * 1000 + D().T(n) }"),
    ["the override first"] = (Base + "public class D : B { public override int T() => 2; public int T(int x) => 100 + x; }",
      "B b = new D(); return b.T() * 1000 + new D().T(n);",
      "open class B { open fun T(): Int = 1 }\nclass D : B() { override fun T(): Int = 2\n fun T(x: Int): Int = 100 + x }\nfun F(n: Int): Int { val b: B = D(); return b.T() * 1000 + D().T(n) }"),
    ["an overload before the implementation"] = ("public interface I { int T(); } public class D : I { public int T(int x) => 100 + x; public int T() => 2; }",
      "I i = new D(); return i.T() * 1000 + new D().T(n);", null),
    ["the second overload overridden"] = ("public class B { public virtual int T(int x) => 10 + x; public virtual int T() => 1; } public class D : B { public override int T() => 2; } public class E : D { public override int T(int x) => 20 + x; }",
      "B d = new D(); B e = new E(); return d.T() * 1000 + d.T(n) * 100 + e.T() * 10 + e.T(n);",
      "open class B { open fun T(x: Int): Int = 10 + x\n open fun T(): Int = 1 }\nopen class D : B() { override fun T(): Int = 2 }\nclass E : D() { override fun T(x: Int): Int = 20 + x }\nfun F(n: Int): Int { val d: B = D(); val e: B = E(); return d.T() * 1000 + d.T(n) * 100 + e.T() * 10 + e.T(n) }"),
    ["overloads of an interface"] = ("public interface I { int T(int x); int T(); } public class D : I { public int T() => 2; public int T(int x) => 100 + x; }",
      "I i = new D(); return i.T() * 1000 + i.T(n);", null),
    ["two interfaces"] = ("public interface I { int T(); } public interface J { int T(int x); } public class D : I, J { public int T(int x) => 100 + x; public int T() => 2; }",
      "I i = new D(); J j = new D(); return i.T() * 1000 + j.T(n);", null),
    ["an interface and the one it extends"] = ("public interface I { int T(); } public interface J : I { int T(int x); } public class D : J { public int T(int x) => 100 + x; public int T() => 2; }",
      "J j = new D(); return j.T() * 1000 + j.T(n);", null),
    ["one method of two interfaces"] = ("public interface I { int T(); int T(int x); } public interface J { int T(int x); } public class D : I, J { public int T(int x) => 100 + x; public int T() => 2; }",
      "I i = new D(); J j = new D(); return i.T() * 1000 + j.T(n) + i.T(n);", null),
    ["an overload below the inherited method"] = (Base + "public class D : B { public int T(int x) => 100 + x; }",
      "var d = new D(); return d.T() * 1000 + d.T(n);",
      "open class B { open fun T(): Int = 1 }\nclass D : B() { fun T(x: Int): Int = 100 + x }\nfun F(n: Int): Int { val d = D(); return d.T() * 1000 + d.T(n) }"),
    ["an overload below, called through a base class"] = (Base + "public class D : B { public int T(int x) => 100 + x; } public class E : D { public override int T() => 3; }",
      "B b = new D(); B e = new E(); return b.T() * 1000 + e.T() * 100 + new E().T(n);",
      "open class B { open fun T(): Int = 1 }\nopen class D : B() { fun T(x: Int): Int = 100 + x }\nclass E : D() { override fun T(): Int = 3 }\nfun F(n: Int): Int { val b: B = D(); val e: B = E(); return b.T() * 1000 + e.T() * 100 + E().T(n) }"),
    ["an overload below the implementation"] = ("public interface I { int T(); } public class B : I { public int T() => 1; } public class D : B { public int T(int x) => 100 + x; }",
      "I i = new D(); return i.T() * 1000 + new D().T(n);",
      "interface I { fun T(): Int }\nopen class B : I { override fun T(): Int = 1 }\nclass D : B() { fun T(x: Int): Int = 100 + x }\nfun F(n: Int): Int { val i: I = D(); return i.T() * 1000 + D().T(n) }"),
    ["base calls past an overload"] = (Base + "public class D : B { public int T(int x) => 100 + x; } public class E : D { public override int T() => base.T() + 5; }",
      "return new E().T() * 1000 + new E().T(n);",
      "open class B { open fun T(): Int = 1 }\nopen class D : B() { fun T(x: Int): Int = 100 + x }\nclass E : D() { override fun T(): Int = super.T() + 5 }\nfun F(n: Int): Int { return E().T() * 1000 + E().T(n) }"),
    ["protected overloads, the second overridden"] = ("public class B { protected virtual int T(int x) => 100 + x; protected virtual int T() => 1; public int R() => this.T(); public int S(int x) => this.T(x); } public class D : B { protected override int T() => 2; }",
      "return new D().R() * 1000 + new D().S(n);", null),
    ["a caller replaced below that still runs by super"] = ("public class B { public virtual int T() => 1; public virtual int R() => this.T(); } public class D : B { public int T(int x) => 100 + x; public override int R() => base.R() + 5; }",
      "return new D().R() * 1000 + new D().T(n);",
      "open class B { open fun T(): Int = 1\n open fun R(): Int = this.T() }\nclass D : B() { fun T(x: Int): Int = 100 + x\n override fun R(): Int = super.R() + 5 }\nfun F(n: Int): Int { return D().R() * 1000 + D().T(n) }"),
    ["a caller replaced below"] = ("public class B { public virtual int T() => 1; public virtual int R() => this.T(); } public class D : B { public int T(int x) => 100 + x; public override int R() => 7; }",
      "return new B().R() * 100000 + new D().R() * 1000 + new D().T(n);",
      "open class B { open fun T(): Int = 1\n open fun R(): Int = this.T() }\nclass D : B() { fun T(x: Int): Int = 100 + x\n override fun R(): Int = 7 }\nfun F(n: Int): Int { return B().R() * 100000 + D().R() * 1000 + D().T(n) }"),
    ["overloads bound to their object"] = ("public class B { public virtual int T(int x) => 10 + x; public virtual int T() => 1; } public class D : B { public override int T() => 2; }",
      "B b = new D(); System.Func<int> f = b.T; System.Func<int, int> g = b.T; return f() * 1000 + g(n);", null),
    ["an interface declared before the one it extends"] = ("public interface J : I { int T(int x); } public interface I { int T(); } public class D : J { public int T(int x) => 100 + x; public int T() => 2; }",
      "J j = new D(); return j.T() * 1000 + j.T(n);", null),
    ["siblings and a class of its own"] = ("public class B { public virtual int T() => 1; } public class C : B { public int T(int x) => 100 + x; } public class D : B { public int T(string x) => x.Length; } public class U { public int T() => 4; }",
      "B c = new C(); B d = new D(); var u = new U(); return c.T() * 1000 + new C().T(n) * 100 + d.T() * 10 + new D().T(\"abc\") + u.T();",
      "open class B { open fun T(): Int = 1 }\nclass C : B() { fun T(x: Int): Int = 100 + x }\nclass D : B() { fun T(x: String): Int = x.length }\nclass U { fun T(): Int = 4 }\nfun F(n: Int): Int { val c: B = C(); val d: B = D(); val u = U(); return c.T() * 1000 + C().T(n) * 100 + d.T() * 10 + D().T(\"abc\") + u.T() }"),
    ["a caller replaced below and called by super further below"] = ("public class B { public virtual int T() => 1; public virtual int R() => this.T(); } public class D : B { public int T(int x) => 100 + x; public override int R() => 7; } public class E : D { public override int R() => base.R() + 1; }",
      "return new E().R() * 1000 + new E().T(n);",
      "open class B { open fun T(): Int = 1\n open fun R(): Int = this.T() }\nopen class D : B() { fun T(x: Int): Int = 100 + x\n override fun R(): Int = 7 }\nclass E : D() { override fun R(): Int = super.R() + 1 }\nfun F(n: Int): Int { return E().R() * 1000 + E().T(n) }"),
    ["three levels, the lowest called"] = ("public class B { public virtual int T() => 1; } public class D : B { public int T(int x) => 100 + x; } public class E : D { public override int T() => 3; }",
      "return new E().T() * 1000 + new D().T(n);",
      "open class B { open fun T(): Int = 1 }\nopen class D : B() { fun T(x: Int): Int = 100 + x }\nclass E : D() { override fun T(): Int = 3 }\nfun F(n: Int): Int { val e: E = E(); return e.T() * 1000 + D().T(n) }"),
    ["a method bound to its object"] = (Base + "public class D : B { public int T(int x) => 100 + x; public override int T() => 2; }",
      "B b = new D(); System.Func<int> f = b.T; System.Func<int, int> g = new D().T; return f() * 1000 + g(n);",
      "open class B { open fun T(): Int = 1 }\nclass D : B() { fun T(x: Int): Int = 100 + x\n override fun T(): Int = 2 }\nfun F(n: Int): Int { val b: B = D(); val f: () -> Int = b::T; val g: (Int) -> Int = D()::T; return f() * 1000 + g(n) }"),
    ["static methods beside instance methods"] = ("public class B { public static int S() => 1; public static int S(int x) => 10 + x; public virtual int T() => 2; } public class D : B { public override int T() => 3; }",
      "B b = new D(); return B.S() * 1000 + B.S(n) * 10 + b.T();", null),
    ["an explicit implementation"] = ("public interface I { int T(); } public class D : I { public int T(int x) => 100 + x; int I.T() => 2; }",
      "I i = new D(); return i.T() * 1000 + new D().T(n);", null)
  };

  internal static string Source(string program) => $"public static class Snippet {{ public static int F(int n) {{ {Programs[program].Body} }} }} {Programs[program].Types}";

  private static IrModule Module(IrModule? module, System.Collections.IEnumerable diagnostics)
    => module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, diagnostics.Cast<object>()));

  private static string Emit(IrModule module, string level = "es2022") {
    var profile = JavaScriptProfile.Parse(level);
    var text = LegalizedJavaScript.Emit(module, profile).Single().Content;
    Assert.That(GeneratedJavaScript.Problems(text, profile), Is.Empty, text);
    return text;
  }

  private static IrModule CSharp(string source) {
    var result = CSharpFrontend.Import("Snippet.cs", source);
    return Module(result.Module, result.Diagnostics);
  }

  private static IrModule KotlinModule(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return Module(result.Module, result.Diagnostics);
  }

  private static string Kotlin(string source, string level = "es2022") => Emit(KotlinModule(source), level);

  internal static IrModule Program(string program) => Programs[program].Kotlin is { } source ? KotlinModule(source) : CSharp(Source(program));

  private static string JavaScript(string source) {
    var result = JavaScriptFrontend.Import("snippet.mjs", source);
    return Emit(Module(result.Module, result.Diagnostics));
  }

  private static string[] Methods(string text, string name) => [.. text.Split('\n').Where(line => line.StartsWith("  " + name, StringComparison.Ordinal) && line.EndsWith('{')).Select(line => line.Trim(' ', '{'))];

  [TestCase("an overload before the override", new[] { "T()", "T$(x)", "T()" })]
  [TestCase("the override first", new[] { "T()", "T()", "T$(x)" })]
  [TestCase("an overload before the implementation", new[] { "T$(x)", "T()" })]
  [TestCase("the second overload overridden", new[] { "T(x)", "T$()", "T$()", "T(x)" })]
  [TestCase("an overload below the inherited method", new[] { "T()", "T$(x)" })]
  [TestCase("a caller replaced below that still runs by super", new[] { "T()", "T$(x)" })]
  [TestCase("a caller replaced below", new[] { "T()", "T(x)" })]
  public void AnOverride_HasTheNameOfWhatItOverrides(string program, string[] expected) {
    var text = Emit(Program(program));
    Assert.That(Methods(text, "T"), Is.EqualTo(expected), text);
  }

  /// <summary>A method bound to an object is called as well: the overload below it moves only where a function of the module binds the upper one.</summary>
  [TestCase(false, "T(x)")]
  [TestCase(true, "T$(x)")]
  public void ABoundMethod_CountsAsACall(bool bound, string expected) {
    var module = KotlinModule("open class B { open fun T(): Int = 1 }\nclass D : B() { fun T(x: Int): Int = 100 + x }\nfun make(): B = D()\nfun F(n: Int): Int = D().T(n)");
    if (bound) {
      var type = module.Types.OfType<IrClassType>().Single(type => type.Name == "B");
      var value = new IrBoundMethod(IrType.Function(IrType.I32), new IrCall("make", IrType.Object(type), []), type.Methods.Single(method => method.Name == "T")) { Kind = IrMethodCallKind.Virtual };
      module = module with { Functions = [.. module.Functions, new IrFunction("G", true, value.Type, [], [], new IrBlock([new IrReturn(value)]))] };
    }

    var text = Emit(module);
    Assert.That(Methods(text, "T"), Is.EqualTo(new[] { "T()", expected }), text);
  }

  /// <summary>A JavaScript method with other parameters hides the inherited one (#2371): no call asks its objects for that one, and both keep their name.</summary>
  [Test]
  public void AMethodThatHidesOne_KeepsItsName()
    => Assert.That(Methods(JavaScript("""
      class Base { constructor() { this.v = 1; } step(a) { return a + this.v; } run(a) { return this.step(a); } }
      class Wide extends Base { step(a, b) { return a * b + this.v; } run(a) { return this.step(a, 3); } }
      export function f(a) { return new Base().step(a) * 100 + new Base().run(a) * 10 + new Wide().run(a); }
      """), "step"), Is.EqualTo(new[] { "step(a)", "step(a, b)" }));

  // A field or a property of the class above is found on every object before the method is; one below only on the objects of its class.
  [TestCase("open class B(val t: Int) { fun s(): Int = t }\nclass D(a: Int) : B(a) { fun t(): Int = 5 }\nfun f(a: Int): Int { val d = D(a); return d.t * 100 + d.t() * 10 + d.s() }", "t$()")]
  [TestCase("open class B { fun t(): Int = 5 }\nclass D(val t: Int) : B()\nfun f(a: Int): Int { val d = D(a); return d.t * 100 + d.t() }", "t$()")]
  [TestCase("open class B { fun t(): Int = 5 }\nclass D(val t: Int) : B()\nfun f(a: Int): Int = D(a).t * 100 + B().t()", "t()")]
  public void AMethodBesideAFieldOfItsName_IsFound(string source, string expected) {
    var text = Kotlin(source);
    Assert.That(Methods(text, "t"), Is.EqualTo(new[] { expected }), text);
  }

  /// <summary>JavaScript turns an object into a string with the <c>toString</c> that has no parameters.</summary>
  [Test]
  public void TheToStringWithoutParameters_KeepsItsName()
    => Assert.That(Methods(Kotlin("class D(val q: Int) { fun toString(x: Int): String = \"x$x\"\n  override fun toString(): String = \"d$q\" }\nfun f(a: Int): String = \"${D(a)}\" + D(a).toString(a)"), "toString"),
      Is.EqualTo(new[] { "toString$(x)", "toString()" }));

  /// <summary>The variable of an inlined lambda has the name of the function of its extension in front, whose dot no name of JavaScript has (#4854).</summary>
  [TestCase("class R(val q: Int)\nfun go(b: (Int) -> Int): Int = b(1)\nfun R.g(): Int = go { it + this.q }\nfun f(a: Int): String = \"${R(a).g()}\"")]
  [TestCase("class R(val q: Int) { fun g(): Int = go { it + this.q } }\nfun go(b: (Int) -> Int): Int = b(1)\nfun f(a: Int): String = \"${R(a).g()}\"")]
  [TestCase("fun go(b: (Int) -> Int): Int = b(1)\nfun Int.g(): Int = go { it + this }\nfun f(a: Int): String = \"${a.g()}\"")]
  public void TheVariableOfAnInlinedLambda_IsAnIdentifier(string source) {
    foreach (var level in (string[])["es5", "es2022"])
      Assert.That(Kotlin(source, level), Does.Not.Match(@"(?:let|var) \w+\."));
  }

  /// <summary>Two variables whose names differ in the dot alone stay two.</summary>
  [TestCase("es5", "r_g$1")]
  [TestCase("es2022", "r_g_1")]
  public void VariablesThatDifferInTheDot_AreTwo(string level, string second) {
    var (dotted, plain) = (new IrLocal("r.g", IrType.I32), new IrLocal("r_g", IrType.I32));
    var function = new IrFunction("f", true, IrType.I32, [], [dotted, plain], new IrBlock([
      new IrDeclare(dotted, new IrConst(IrType.I32, 1)), new IrDeclare(plain, new IrConst(IrType.I32, 2)),
      new IrReturn(new IrBinary(IrBinaryOp.Subtract, new IrLocalRef(dotted), new IrLocalRef(plain)))
    ]));
    var text = JavaScriptEmitter.Emit(new IrModule("M", [function]), JavaScriptProfile.Parse(level)).Single().Content;
    Assert.That(text, Does.Contain("r_g = 1;").And.Contain($"{second} = 2;").And.Contain($"r_g - {second}"));
  }

}

/// <summary>The programs of <see cref="JavaScriptMethodNameTests"/> run on node, against the C# compiler's build of their source.</summary>
[TestFixture, Category("EndToEnd")]
public sealed class JavaScriptMethodNameEndToEndTests {

  [TestCase("es5", "cjs")]
  [TestCase("es2015", "esm")]
  [TestCase("es2022", "esm")]
  public void OnNode_EveryProgramGivesTheValueOfDotNet(string level, string format) {
    var directory = Directory.CreateTempSubdirectory("polypiler-methods-").FullName;
    try {
      var extension = format == "cjs" ? "cjs" : "mjs";
      var expected = new List<string>();
      var run = new List<string>();
      foreach (var program in JavaScriptMethodNameTests.Programs.Keys) {
        var source = JavaScriptMethodNameTests.Source(program);
        var file = Path.Combine(directory, $"m{expected.Count}.{extension}");
        File.WriteAllText(file, LegalizedJavaScript.Emit(JavaScriptMethodNameTests.Program(program), JavaScriptProfile.Parse(level, format, null, false)).Single().Content);
        var original = GeneratedCSharp.Compile(source, false).Method("F");
        expected.Add($"{program}: {original.Invoke(null, [5])} {original.Invoke(null, [-3])}");
        run.Add($"try {{ const m = await import({JsonSerializer.Serialize(new Uri(file).AbsoluteUri)}); const f = m.F ?? m.default.F; console.log({JsonSerializer.Serialize(program)} + `: ${{f(5)}} ${{f(-3)}}`); }} catch (e) {{ console.log({JsonSerializer.Serialize(program)} + ': ' + e); }}");
      }

      File.WriteAllLines(Path.Combine(directory, "run.mjs"), run);
      using var node = Process.Start(new ProcessStartInfo("node", [Path.Combine(directory, "run.mjs")]) { RedirectStandardOutput = true })!;
      var output = node.StandardOutput.ReadToEnd();
      node.WaitForExit();
      Assert.That(output.ReplaceLineEndings("\n").TrimEnd().Split('\n'), Is.EqualTo(expected));
    } finally {
      Directory.Delete(directory, true);
    }
  }

}
