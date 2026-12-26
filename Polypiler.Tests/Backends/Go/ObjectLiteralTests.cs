using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Objects as struct literals (#3590): constructors that are nothing else, the stores the function that makes an
/// object takes into the literal, what may not move into it, and zeros. What the package computes is compared
/// with .NET by <c>tests/features/lang/go/be-go-object-literals.feature</c>.
/// </summary>
[TestFixture]
public sealed class ObjectLiteralTests {

  private static readonly Lazy<string> _objects = new(() => GoIr.Emit(PrototypeFixture.Import("Objects.cs", GoObjectLiteralCases.Source)));

  private static IrModule Import(string source) => PrototypeFixture.Import("S.cs", source);

  /// <summary>The Go of a class <c>T</c>, which a public function makes with the arguments.</summary>
  private static string Made(string declarations, string arguments = "x")
    => GoIr.Emit(Import($"public class H {{ public static int G; public static int N(int x) {{ G += x; return G; }} }} public static class S {{ public static T F(int x, int y) => new T({arguments}); }} {declarations}"));

  [TestCase("&Size{Min: 8, Max: 32}", TestName = "Go literal: a constructor that stores its parameters")]
  [TestCase("&Area{Size: &Size{Min: a, Max: a * 2}, Step: 3}", TestName = "Go literal: an object in an object")]
  [TestCase("&Area{Step: a}", TestName = "Go literal: null is left out")]
  [TestCase("(&Size{Max: 5}).Max", TestName = "Go literal: an argument that is zero is left out")]
  [TestCase("&Size{Min: logAdd(3), Max: logAdd(4)}", TestName = "Go literal: arguments with effects in their order")]
  [TestCase("NewSwapped(logAdd(1), logAdd(2))", TestName = "Go literal: parameters stored in another order")]
  [TestCase("func NewSwapped(b, a int32) *Swapped {\n\treturn &Swapped{A: a, B: b}\n}", TestName = "Go literal: the function takes the order")]
  [TestCase("func NewTwice(x int32) *Twice {\n\treturn &Twice{A: x, B: x}\n}", TestName = "Go literal: a parameter stored twice")]
  [TestCase("func NewUnused(a, b int32) *Unused {\n\treturn &Unused{A: a}\n}", TestName = "Go literal: a parameter not stored")]
  [TestCase("func NewTotal(a, b int32) *Total {\n\treturn &Total{Sum: a + b}\n}", TestName = "Go literal: a constructor that computes")]
  [TestCase("func NewTraced(x int32) *Traced {\n\tt := &Traced{First: logAdd(x)}\n\tt.Second = logTrace\n\treturn t\n}", TestName = "Go literal: a read behind a call stays behind it")]
  [TestCase("return &Calls{First: logAdd(x), Second: logAdd(x + 1)}", TestName = "Go literal: two calls in their order")]
  [TestCase("o := &Own{A: x + 1}\n\to.B = o.A * 2\n", TestName = "Go literal: a value that reads the object")]
  [TestCase("a := &Again{A: x + 1}\n\ta.A = x + 2\n\ta.B = x\n", TestName = "Go literal: a field stored twice")]
  [TestCase("func NewPart(text, count int32) *Part {\n\tp := &Part{}\n", TestName = "Go literal: the constructor of the base class first")]
  [TestCase("\t_ = &Size{Min: a, Max: logAdd(1)}\n\tNewTotal(a, a)\n", TestName = "Go literal: an object nobody takes")]
  [TestCase("if (&Size{Min: a, Max: 2}).Min == 1 {", TestName = "Go literal: an object in a condition")]
  [TestCase("t2 := &Size{Min: 1, Max: 2}\n\tif t == t2 {", TestName = "Go literal: an object compared in a condition, where Go takes its brace for the block's")]
  [TestCase("func earlyCtor(e *Early, a int32) {\n\te.A = a\n\tif a > 3 {", TestName = "Go literal: a function of its own leaves out the zeros it begins with")]
  [TestCase("func shapeCtor(s *Shape, id int32) {\n\ts.ID = id\n}", TestName = "Go literal: a constructor others call first")]
  public void TheObjects_Contain(string form) => Assert.That(_objects.Value, Does.Contain(form));

  [TestCase("sizeCtor")]
  [TestCase("NewSize")]
  [TestCase("totalCtor")]
  public void AConstructorThatIsALiteral_HasNoFunction(string name) => Assert.That(_objects.Value, Does.Not.Contain(name));

  [Test]
  public void Zeros_AreLeftOut_ButWhatIsNone() {
    var line = _objects.Value.Split('\n').Single(line => line.Contains("&Kinds{"));
    foreach (var left in new[] { "I:", "L:", "D:", "B:", "A:" })
      Assert.That(line, Does.Not.Contain(" " + left).And.Not.Contain("{" + left), left);

    foreach (var kept in new[] { "M: math.Copysign(0", "K: 7" })
      Assert.That(line, Does.Contain(kept));
  }

  /// <summary>The zero of a <c>*big.Int</c> is none: Go would leave the field <c>nil</c>, whether the constructor stores the zero or nothing.</summary>
  [TestCase("this.g = 0n; this.x = x;")]
  [TestCase("this.x = x; this.g = 0n;")]
  public void ABigIntegerThatIsZero_IsInTheLiteral(string body) {
    var imported = JavaScriptFrontend.Import("t.js", $"class T {{ /** @param {{number}} x */ constructor(x) {{ {body} }} }}\n/** @param {{number}} x\n * @returns {{number}} */\nexport function f(x) {{ const t = new T(x); t.g = t.g + 1n; return Number(t.g) + t.x; }}");
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    Assert.That(GoIr.Emit(imported.Module!), Does.Contain("G: plyBig0").And.Contain("&T{"));
  }

  /// <summary>An empty text is the zero of a <c>string</c>, not of the <c>*string</c> of a field that may be <c>null</c>.</summary>
  [TestCase("", "&T{}")]
  [TestCase("class U { constructor(x) { this.n = x + 1; this.s = 'a'; } }\nexport function g() { const u = new U(2); const n = u.n; if (n > 2) u.s = null; return u.s === null; }", "S: &[]string{\"a\"}[0]}")]
  [TestCase("export function g() { return new T(null).s === null; }", "S: &[]string{\"\"}[0]")]
  public void AnEmptyText_IsLeftOutOfAString(string more, string form) {
    var imported = JavaScriptFrontend.Import("t.js", $"class T {{ /** @param {{string}} s */ constructor(s) {{ this.s = s; }} }}\n/** @returns {{number}} */\nexport function f() {{ return new T('').s.length; }}\n{more}");
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    Assert.That(GoIr.Emit(imported.Module!), Does.Contain(form));
  }

  [Test]
  public void AClassWhoseConstructorDoesNothing_IsAnEmptyLiteral()
    => Assert.That(Made("public sealed class T { public int A; }", ""), Does.Contain("return &T{}").And.Not.Contain("NewT").And.Not.Contain("tCtor"));

  /// <summary>Each value of <c>Second</c> stands behind a first one: in the literal where nobody can tell, in a statement where somebody can.</summary>
  [TestCase("x + 1", "H.N(x)", true, TestName = "Go literal: a sum of parameters, then a call")]
  [TestCase("H.G", "H.N(x)", false, TestName = "Go literal: a global, then a call that writes it")]
  [TestCase("H.N(x)", "H.G", false, TestName = "Go literal: a call, then the global it writes")]
  [TestCase("H.G", "H.G + 1", true, TestName = "Go literal: two reads")]
  [TestCase("x / 3", "H.N(x)", false, TestName = "Go literal: a division, then a call")]
  [TestCase("x % 3", "x / 3", true, TestName = "Go literal: two divisions")]
  [TestCase("H.N(H.G)", "x", true, TestName = "Go literal: a call that reads, then a parameter")]
  [TestCase("H.N(H.G)", "H.N(x)", false, TestName = "Go literal: a call that reads, then a call")]
  [TestCase("H.N(x) + H.G", "H.N(x)", false, TestName = "Go literal: a call and a read, then a call")]
  [TestCase("H.N(x)", "H.N(x) + 1", true, TestName = "Go literal: a call, then a call in a sum")]
  [TestCase("-x", "~x", true, TestName = "Go literal: operators")]
  [TestCase("(int)(uint)x", "H.N(x)", true, TestName = "Go literal: a conversion, then a call")]
  [TestCase("System.Math.Max(x, 3)", "H.N(x)", true, TestName = "Go literal: a function of Go, then a call")]
  [TestCase("new int[2].Length", "H.N(x)", false, TestName = "Go literal: a new array, then a call")]
  public void ASecondValue_MovesWhereNobodyCanTell(string first, string second, bool moves) {
    var text = Made($"public sealed class T {{ public int First; public int Second; public T(int x) {{ this.First = {first}; this.Second = {second}; }} }}");
    Assert.That(text, moves ? Does.Contain(", Second: ") : Does.Contain("\tt.Second = "), text);
    Assert.That(text, Does.Contain("&T{First: "));
  }

  [TestCase("System.Func<int>", "() => 3", "H.N(x)", true, TestName = "Go literal: a closure is no call")]
  [TestCase("int", "S.Run(() => x)", "x", false, TestName = "Go literal: a closure in a call")]
  [TestCase("int[]", "new[] { x, x + 1 }", "H.N(x)", true, TestName = "Go literal: elements, then a call")]
  [TestCase("int[]", "H.A", "H.A[x]", true, TestName = "Go literal: a global and an element")]
  [TestCase("int[]", "H.A", "H.N(x)", false, TestName = "Go literal: a global array, then a call")]
  [TestCase("int[]", "new int[x]", "x", true, TestName = "Go literal: a new array, then a parameter")]
  [TestCase("int[]", "new int[x]", "H.N(x)", false, TestName = "Go literal: a new array that may fail, then a call")]
  public void AFirstValueOfAType_MovesWhereNobodyCanTell(string type, string first, string second, bool moves) {
    var text = GoIr.Emit(Import($"public class H {{ public static int G; public static int N(int x) {{ G += x; return G; }} public static int[] A = new int[3]; }} public static class S {{ public static int Run(System.Func<int> f) => f(); public static T F(int x) => new T(x); }} public sealed class T {{ public {type} First; public int Second; public T(int x) {{ this.First = {first}; this.Second = {second}; }} }}"));
    Assert.That(text, moves ? Does.Contain(", Second: ") : Does.Contain("\tt.Second = "), text);
  }

  /// <summary>
  /// The fields of a base class come first in the literal, whatever the order of the stores. The constructor runs none
  /// of the base class (#1388) and stores a zero, its parameter, one more, or what a function gives for it.
  /// A call that gets the address of the parameter may write it, so nothing moves.
  /// </summary>
  [TestCase("Own", "x", "Text", "x + 1", ":= &T{Base: Base{Text: x + 1}, Own: x}")]
  [TestCase("Own", "n(x)", "Text", "x", ":= &T{Base: Base{Text: x}, Own: n(x)}")]
  [TestCase("Own", "n(x)", "Text", "n(x)", ":= &T{Own: n(x)}\n\tt.self = t\n\tt.Text = n(x)\n")]
  [TestCase("Own", "r(&x)", "Text", "x", ":= &T{}\n\tt.self = t\n\tt.Own = r(&x)\n\tt.Text = x\n")]
  [TestCase("Text", "0", "Own", "x", ":= &T{Own: x}\n\tt.self = t\n\treturn t\n")]
  public void TheFieldsOfABaseClass_AreInTheLiteralOfItsStruct(string first, string firstValue, string second, string secondValue, string form) {
    var module = Import("public class Base { public int Text; } public static class S { static int N(int x) => x; public static int F(int x) => N(x) + new Base().Text; }");
    var @base = module.Types.OfType<IrClassType>().Single();
    var type = new IrClassType("T") { IsSealed = true };
    type.Define([new IrField("Own", IrType.I32, false)]);
    type.Inherit(@base, []);
    var constructor = new IrConstructor("T.ctor") { SkipsBase = true };
    type.DefineMembers([constructor], [], [], []);
    var (self, x) = (GoIr.L("this", IrType.Object(type)), GoIr.L("x", IrType.I32));
    var called = module.Functions.Single(function => function.Name.EndsWith('N')).Name;
    IrStmt Store(string field, string value) => new IrFieldStore(GoIr.R(self), type.AllFields.Single(candidate => candidate.Name == field), value switch {
      "0" => GoIr.I(0),
      "x" => GoIr.R(x),
      "x + 1" => GoIr.Bin(IrBinaryOp.Add, GoIr.R(x), GoIr.I(1)),
      "r(&x)" => new IrCall("R", IrType.I32, [new IrRef(GoIr.R(x))]),
      _ => new IrCall(called, IrType.I32, [GoIr.R(x)])
    });
    var given = GoIr.L("p", IrType.I32) with { Mode = IrLocalMode.Ref };
    module = module with {
      Types = [.. module.Types, type],
      Functions = [.. module.Functions, new IrFunction("R", false, IrType.I32, [given], [], GoIr.Block(new IrRefStore(given, GoIr.I(3)), new IrReturn(new IrRefLoad(given)))), new IrFunction(constructor.Function, false, IrType.Void, [self, x], [], GoIr.Block(Store(first, firstValue), Store(second, secondValue)))]
    };
    Assert.That(GoIr.Emit(module), Does.Contain(form));
  }

  [Test]
  public void AnException_IsMadeWithItsMessageAndItsFields() {
    var text = Made("public sealed class T : System.Exception { public int Code; public T(int code) : base(\"bad\") { this.Code = code; } }");
    Assert.That(text, Does.Contain("return &T{message: \"bad\", Code: code}"));
  }

}
