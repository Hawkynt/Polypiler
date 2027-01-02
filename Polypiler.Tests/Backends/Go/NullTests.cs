using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Strings and arrays that may be <c>null</c> in Go (#2965): a <c>*string</c> only where the module gives or
/// tests <c>null</c>, and a check of an array only where nothing before it proves the array is one.
/// <c>be-go-null.feature</c> compares what the packages compute with .NET and node.
/// </summary>
[TestFixture]
public sealed class NullTests {

  private const string Check = "plyNotNilUint8s";

  private static readonly IrType _bytes = IrType.Array(IrType.U8);
  private static readonly IrLocal _text = new("s", IrType.String);
  private static readonly IrLocal _other = new("o", IrType.String);
  private static readonly IrLocal _data = new("d", _bytes);

  private static IrExpr Read(IrLocal local) => new IrLocalRef(local);

  private static IrExpr IsNull(IrExpr value) => new IrIsNull(value);

  private static IrExpr Length(IrExpr array) => new IrArrayLength(array);

  private static IrExpr Number(int value) => new IrConst(IrType.I32, value);

  private static IrStmt Return(IrExpr value) => new IrReturn(value);

  private static IrBlock Block(params IrStmt[] statements) => new(statements);

  private static IrExpr Equal(IrExpr left, IrExpr right) => new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [left, right]);

  private static IrFunction Function(string name, IrType result, IrLocal[] parameters, IrLocal[] locals, params IrStmt[] body) => new(name, true, result, parameters, locals, new IrBlock(body));

  private static string Emit(params IrFunction[] functions) => GoIr.Emit(new("M", functions));

  private static string CSharp(string source) => GoIr.Emit(PrototypeFixture.Import("S.cs", source));

  /// <summary>The Go of the body of a C# function of an array and a number, beside a function that may give <c>null</c>.</summary>
  private static string Body(string body) => CSharp($"public static class S {{ static byte[] Make(int n) {{ if (n == 0) return null; return new byte[n]; }} public static int F(byte[] d, int n) {{ {body} }} }}").Split("func F(")[1];

  private static string JavaScript(string source) {
    var imported = JavaScriptFrontend.Import("m.js", source);
    Assert.That(imported.Module, Is.Not.Null, string.Join("; ", imported.Diagnostics));
    return GoIr.Emit(imported.Module!);
  }

  private static string[] Problems(params IrFunction[] functions) => [.. GoEmitter.Check(new("M", functions), GoProfile.Default).Select(problem => $"{problem.Code}: {problem.Message}")];

  [TestCase("if (d == null || d.Length == 0) return -1; return d.Length;")]
  [TestCase("if (d != null && d.Length > 1) return d.Length; return 0;")]
  [TestCase("if (!(d == null)) return d.Length; return 0;")]
  [TestCase("if (d == null) { return 0; } else { n = 1; } return d.Length;")]
  [TestCase("return d == null ? 0 : d.Length;")]
  [TestCase("while (d == null) d = new byte[n]; return d.Length;")]
  [TestCase("if (d == null) d = new byte[n]; return d.Length;")]
  [TestCase("if (d == null) return 0; var sum = 0; for (var i = 0; i < d.Length; ++i) { if (i == n) continue; sum += d.Length; } return sum;")]
  [TestCase("if (d == null) n = 1; var first = d[0]; return first + d.Length;")]
  [TestCase("if (d == null) n = 1; d[0] = 1; return d.Length;")]
  [TestCase("if (d == null) return 0; switch (n) { case 1: n = d.Length; break; default: n = 2; break; } return d.Length + n;")]
  [TestCase("if (d == null) return 0; do { n += d.Length; } while (n < 5); return d.Length;")]
  [TestCase("if ((d != null && n > 1) == false || d == null) return 0; return d.Length;")]
  [TestCase("if (d == null) throw new System.Exception(\"none\"); return d.Length;")]
  public void AnArrayATestProves_IsMeasuredAsItIs(string body) {
    var text = Body(body);
    Assert.That(text, Does.Contain("len(d)"));
    Assert.That(text, Does.Not.Contain(Check));
  }

  [TestCase("if (d == null) n = 1; return d.Length;", 1)]
  [TestCase("if (d == null && n == 1) return 0; return d.Length;", 1)]
  [TestCase("if (d != null || n == 1) return d.Length; return 0;", 1)]
  [TestCase("if (d == null) return 0; d = Make(n); return d.Length;", 1)]
  [TestCase("if (d == null) return 0; var sum = 0; while (sum < 9) { sum += d.Length; d = Make(n); } return sum;", 1)]
  [TestCase("if (d == null) return 0; for (var i = 0; i < 3; ++i) { n += d.Length; if (n > 9) break; d = Make(n); } return d.Length;", 2)]
  [TestCase("do { if (d == null) break; n = d.Length; } while (n < 5); return d.Length;", 1)]
  [TestCase("if (d == null) return 0; switch (n) { case 1: d = Make(1); break; default: n = 2; break; } return d.Length;", 1)]
  [TestCase("var e = n == 1 ? d : null; return e.Length;", 1)]
  public void AnArrayNothingProves_IsChecked(string body, int checks) => Assert.That(Body(body).Split($"len({Check}(").Length - 1, Is.EqualTo(checks));

  /// <summary>A text nobody uses may be null (#4690): its effect is that of the pointer, which nothing reads through.</summary>
  [Test]
  public void TextNobodyUses_IsNotReadThroughItsPointer()
    => Assert.That(CSharp("public static class S { static string M(int n) => n == 0 ? null : \"m\"; public static int F(int n) { M(n); return n; } }"), Does.Contain("\n\tm(n)\n").And.Not.Contain("*m(n)"));

  [Test]
  public void TextNobodyUses_OfAFieldAndAnArm() {
    var text = JavaScript("""
      class A {
        /** @param {string} name */
        constructor(name) { this.name = null; if (name !== "") this.name = name; }
        /** @returns {string} */
        read() { return this.name; }
      }
      /** @param {number} n @returns {number} */
      export function f(n) { const a = new A("x"); n > 1 ? a.read() : a.name; return n; }
      """);
    Assert.That(text, Does.Contain("\t\ta.Read()\n\t} else {\n\t\t_ = a.Name\n\t}\n").And.Not.Contain("*a."));
  }

  [Test]
  public void AnArrayTheModuleNeitherGivesNorTestsForNull_IsTakenForOne()
    => Assert.That(Body("return d.Length;"), Does.Contain("return int32(len(d))"));

  [Test]
  public void TheCheck_PanicsWithTheTextOfTheTrap()
    => Assert.That(CSharp("public static class S { static byte[] Make() => null; public static int F() => Make().Length; }"),
      Does.Contain("return int32(len(plyNotNilUint8s(make_())))").And.Contain("func plyNotNilUint8s(a []uint8) []uint8 {\n\tif a == nil {\n\t\tpanic(\"null reference\")\n\t}\n\treturn a\n}"));

  /// <summary>The check is named after the elements (#3089), which are no number of Go's.</summary>
  [Test]
  public void AnArrayOfBigIntsThatMayBeNull_HasACheckOfItsOwn() {
    var (make, array) = (new IrFunction("make", false, IrType.Array(IrType.BigInt), [], [], new IrBlock([new IrReturn(new IrNull(IrType.Array(IrType.BigInt)))])), IrType.Array(IrType.BigInt));
    var length = GoIr.Function("f", IrType.I32, [], new IrReturn(new IrArrayLength(new IrCall("make", array, []))));
    Assert.That(GoIr.Emit(new IrModule("M", [make, length])), Does.Contain("return int32(len(plyNotNilBigInts(make_())))"));
  }

  /// <summary>Collections as elements (#3088): the name of the check says of what they are.</summary>
  [TestCase("list", "plyNotNilListOfInt32s")]
  [TestCase("map", "plyNotNilMapOfInt32ToStrings")]
  [TestCase("set", "plyNotNilSetOfInt32s")]
  public void AnArrayOfCollectionsThatMayBeNull_HasACheckOfItsOwn(string kind, string check) {
    var type = IrType.Array(kind switch {
      "list" => IrType.List(IrType.I32),
      "map" => IrType.Map(IrType.I32, IrType.String, MapOrder.Insertion),
      _ => IrType.Set(IrType.I32, MapOrder.Insertion)
    });
    var make = new IrFunction("make", false, type, [], [], new IrBlock([new IrReturn(new IrNull(type))]));
    var length = GoIr.Function("f", IrType.I32, [], new IrReturn(new IrArrayLength(new IrCall("make", type, []))));
    Assert.That(GoIr.Emit(new IrModule("M", [make, length])), Does.Contain($"return int32(len({check}(make_())))"));
  }

  [Test]
  public void AViewOfAnArrayThatMayBeNull_IsChecked() {
    // The C# frontend asks for null itself, as .NET views it as nothing (#4427); a view of the IR is of an array that is there.
    var bytes = IrType.Array(IrType.U8);
    var v = new IrLocal("v", IrType.ReadOnlySpan(IrType.U8));
    var make = new IrFunction("make", false, bytes, [], [], new IrBlock([new IrReturn(new IrNull(bytes))]));
    var length = Function("f", IrType.I32, [], [v], new IrDeclare(v, new IrIntrinsic(IrIntrinsicOp.ViewOf, v.Type, [new IrCall("make", bytes, [])])),
      new IrReturn(new IrIntrinsic(IrIntrinsicOp.ViewLength, IrType.I32, [new IrLocalRef(v)])));
    Assert.That(GoIr.Emit(new IrModule("M", [make, length])), Does.Contain("v := plyNotNilUint8s(make_())"));
  }

  [Test]
  public void AFieldAConstructorLeavesUnset_MayBeNull_AndOneEveryConstructorSetsMayNot() {
    var text = CSharp("""
      public class Box {
        public byte[] Set; public byte[] Chained; public byte[] Unset;
        public Box(byte[] a) { Set = a; Chained = new byte[2]; }
        public Box() : this(new byte[1]) { Unset = new byte[3]; }
        public int Sizes() => Set.Length * 100 + Chained.Length * 10 + Unset.Length;
      }
      public static class S { public static int F() => new Box().Sizes(); }
      """);
    Assert.That(text, Does.Contain("return int32(len(b.Set))*100 + int32(len(b.Chained))*10 + int32(len(plyNotNilUint8s(b.Unset)))"));
  }

  /// <summary>A constructor sets a field itself or through the constructor it begins with; a store to another field, to another object or under a condition does not count.</summary>
  [TestCase("public Box(int n) { this.data = new byte[n]; } public Box() : this(3) { }", 0)]
  [TestCase("public Box(int n) { this.size = n; } public Box() : this(3) { }", 1)]
  [TestCase("public Box(int n) { this.data = new byte[n]; } public Box(Box other) { other.data = new byte[1]; }", 1)]
  [TestCase("public Box(int n) { this.data = new byte[n]; } public Box() { S.Touch(3); this.size = 1; }", 1)]
  [TestCase("public Box(int n) { if (n > 0) this.data = new byte[n]; }", 1)]
  public void AFieldSetThroughAnotherConstructor_IsSet(string constructors, int checks) {
    var text = CSharp($"public class Box {{ public byte[] data; public int size; {constructors} public int Size() {{ return this.data.Length; }} }} public static class S {{ public static int Touch(int n) {{ return n; }} public static int F() {{ return new Box(2).Size(); }} }}");
    Assert.That(text.Split($"len({Check}(").Length - 1, Is.EqualTo(checks), text);
  }

  [Test]
  public void AFieldIsKnownUntilACallOrAStore() {
    var text = CSharp("""
      public class Box {
        public byte[] Key;
        void Touch() { Key = null; }
        public int Twice() { if (Key == null) return 0; return Key.Length + Key.Length; }
        public int Called() { if (Key == null) return 0; Touch(); return Key.Length; }
        public int Stored(Box other) { if (Key == null) return 0; other.Key = null; return Key.Length; }
        public int Made() { Key = new byte[2]; return Key.Length; }
        public int Looped() { if (Key == null) return 0; var n = 0; while (n < 5) { n += Key.Length; Key = null; } return n; }
      }
      public static class S { public static int F() => new Box().Twice(); }
      """);
    string Of(string method) => text.Split($") {method}(")[1].Split("\n}")[0];
    Assert.That(Of("Twice"), Does.Contain("int32(len(b.Key)) + int32(len(b.Key))"));
    Assert.That(Of("Made"), Does.Contain("return int32(len(b.Key))"));
    foreach (var method in new[] { "Called", "Stored", "Looped" })
      Assert.That(Of(method), Does.Contain("len(plyNotNilUint8s(b.Key))"), method);
  }

  [Test]
  public void AVariableALambdaReads_IsNeverKnown() {
    var signature = IrType.Function(IrType.Void);
    var clear = new IrLocal("clear", signature);
    var lambda = new IrLambda(signature, [_data], [], [], Block(new IrAssign(_data, new IrNull(_bytes))));
    var reader = new IrLambda(IrType.Function(IrType.I32), [_data], [], [], Block(Return(Length(Read(_data)))));
    var text = Emit(Function("f", IrType.I32, [_data], [clear],
      new IrDeclare(clear, lambda), new IrExprStmt(new IrInvoke(IrType.I32, reader, [])),
      new IrIf(IsNull(Read(_data)), Block(Return(Number(0))), null), new IrExprStmt(new IrInvoke(IrType.Void, Read(clear), [])), Return(Length(Read(_data)))));
    Assert.That(text, Does.Contain("return int32(len(plyNotNilUint8s(d)))\n}"));
  }

  [Test]
  public void ANullStringParameter_IsAPointer_AndOneNothingGivesNullIsNot() {
    var text = Emit(
      Function("tested", IrType.String, [_text], [], new IrIf(IsNull(Read(_text)), Block(Return(new IrStrConst("none"))), null), Return(Read(_text))),
      Function("plain", IrType.String, [_text], [], Return(Read(_text))),
      Function("give", IrType.String, [_text], [], Return(new IrCall("tested", IrType.String, [Read(_text)]))));
    Assert.That(text, Does.Contain("func Tested(s *string) string {\n\tif s == nil {\n\t\treturn \"none\"\n\t}\n\treturn *s\n}"));
    Assert.That(text, Does.Contain("func Plain(s string) string {").And.Contain("return Tested(new(s))"));
  }

  [Test]
  public void EqualityOfStrings_IsNullSafe() {
    var known = Function("known", IrType.Bool, [_text, _other], [], Return(new IrBinary(IrBinaryOp.LogicalAnd, IsNull(Read(_text)), IsNull(Read(_other)))));
    string Of(IrExpr value) => Emit(known with { Name = "f", Body = Block(new IrIf(new IrBinary(IrBinaryOp.LogicalAnd, IsNull(Read(_text)), IsNull(Read(_other))), Block(Return(new IrConst(IrType.Bool, 1))), null), Return(value)) }).Split("return true\n\t}\n\t")[1].Split("\n}")[0];
    IrExpr Not(IrExpr value) => new IrUnary(IrUnaryOp.LogicalNot, value);
    var constant = new IrStrConst("a");
    Assert.Multiple(() => {
      Assert.That(Of(Equal(Read(_text), Read(_other))), Is.EqualTo("return plyEqualText(s, o)"));
      Assert.That(Of(Not(Equal(Read(_text), Read(_other)))), Is.EqualTo("return !plyEqualText(s, o)"));
      Assert.That(Of(Equal(Read(_text), constant)), Is.EqualTo("return s != nil && *s == \"a\""));
      Assert.That(Of(Not(Equal(constant, Read(_text)))), Is.EqualTo("return s == nil || *s != \"a\""));
      Assert.That(Of(Equal(Read(_text), new IrNull(IrType.String))), Is.EqualTo("return s == nil"));
      Assert.That(Of(Not(Equal(new IrNull(IrType.String), Read(_text)))), Is.EqualTo("return s != nil"));
      Assert.That(Of(new IrReferenceEquals(new IrNull(IrType.String), Read(_text))), Is.EqualTo("return s == nil"));
      Assert.That(Of(new IrReferenceEquals(Read(_text), new IrNull(IrType.String))), Is.EqualTo("return s == nil"));
      Assert.That(Of(IsNull(new IrNull(IrType.String))), Is.EqualTo("return true"));
      Assert.That(Of(Not(Equal(new IrNull(IrType.String), new IrNull(IrType.String)))), Is.EqualTo("return false"));
      Assert.That(Of(IsNull(constant)), Is.EqualTo("return false"));
      Assert.That(Of(Equal(constant, new IrStrConst("b"))), Is.EqualTo("return \"a\" == \"b\""));
    });
  }

  [Test]
  public void TheOtherStringOfAnEquality_IsEvaluatedForNullToo() {
    var text = JavaScript("""
      let calls = 0;
      /** @returns {string} */ function next() { ++calls; return 'a'; }
      /** @param {number} n @returns {string} */ function maybe(n) { return n > 1 ? null : 'a'; }
      export function f(n) { const s = maybe(n | 0); return s === next(); }
      """);
    Assert.That(text, Does.Contain("t := next()\n\treturn s != nil && *s == t"));
  }

  [Test]
  public void TestingAStringThatNeverIsNull_KeepsWhatEvaluatingItDoes() {
    var made = new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [Read(_other), Read(_other)]);
    var element = new IrLocal("e", IrType.String);
    var list = new IrLocal("l", IrType.List(IrType.String));
    var loop = new IrForEachCollection(Read(list), EnumerationMode.Live, element, null, Block(new IrIf(IsNull(Read(element)), Block(Return(new IrConst(IrType.Bool, 0))), null)));
    Assert.That(Emit(Function("f", IrType.Bool, [_other], [], Return(IsNull(made)))), Does.Contain("_ = o + o\n\treturn false"));
    Assert.That(Emit(Function("f", IrType.Bool, [list], [element], loop, Return(new IrConst(IrType.Bool, 1)))), Does.Contain("range *l {\n\t\t_ = e\n\t\tif false {"));
  }

  [Test]
  public void AConditionalOfStrings_IsAPointerOnlyWhereAnArmMayBeNull() {
    var condition = new IrLocal("c", IrType.Bool);
    var choice = new IrConditional(Read(condition), Read(_text), new IrStrConst("x"));
    var test = new IrIf(IsNull(Read(_text)), Block(Return(new IrStrConst("none"))), null);
    Assert.That(Emit(Function("f", IrType.String, [condition, _text], [], test, Return(new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [choice, choice])))), Does.Contain("t := \"x\"\n\tif c {\n\t\tt = *s\n\t}"));
    var open = Emit(Function("f", IrType.Bool, [condition, _text], [], new IrWriteLine(choice), Return(new IrBinary(IrBinaryOp.LogicalOr, IsNull(Read(_text)), IsNull(choice)))));
    Assert.That(open, Does.Contain("*string").And.Contain("fmt.Println("));
  }

  [Test]
  public void WritingANullString_WritesAnEmptyLine() {
    var text = Emit(Function("f", IrType.Void, [_text], [], new IrWriteLine(Read(_text)), new IrIf(IsNull(Read(_text)), Block(new IrReturn(null)), null), new IrWriteLine(Read(_text))));
    Assert.That(text, Does.Contain("var t string\n\tif s != nil {\n\t\tt = *s\n\t} else {\n\t\tt = \"\"\n\t}\n\tfmt.Println(t)").And.Contain("fmt.Println(*s)"));
  }

  [Test]
  public void AStringThatMayBeNull_IsRefusedWhereGoHoldsAString() {
    var test = new IrExprStmt(IsNull(Read(_text)));
    var element = new IrCollection(IrCollectionOp.ListOf, IrType.List(IrType.String), [Read(_text)]);
    const string Refusal = "PLY2151: operation 'a string that may be null where Go holds a string' cannot be emitted as Go in profile 'go1.27' (function 'f')";
    Assert.That(Problems(Function("f", element.Type, [_text], [], test, Return(element))), Is.EqualTo(new[] { Refusal }));
    Assert.That(Problems(Function("f", IrType.Optional(IrType.String), [_text], [], test, Return(new IrSome(Read(_text))))), Is.EqualTo(new[] { Refusal }));
    Assert.That(Problems(Function("f", element.Type, [_text], [], new IrIf(IsNull(Read(_text)), Block(Return(new IrNull(element.Type))), null), Return(element))), Is.Empty, "the test proves it");
  }

  /// <summary>A parameter one function value of a type may be given null for is a pointer in all of them (#4921).</summary>
  [Test]
  public void AFunctionValueOfANullString_TakesAPointer() {
    var signature = IrType.Function(IrType.Bool, IrType.String);
    var tested = Function("tested", IrType.Bool, [_text], [], Return(IsNull(Read(_text))));
    var lambda = new IrLambda(signature, [], [_text], [], Block(Return(IsNull(Read(_text)))));
    var plain = Function("plain", IrType.Bool, [_text], [], Return(new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [Read(_text), new IrStrConst("x")])));
    Assert.That(Emit(tested, Function("f", signature, [], [], Return(new IrFunctionRef(signature, "tested")))), Does.Contain("func Tested(s *string) bool {").And.Contain("func F() func(*string) bool {\n\treturn Tested\n}"));
    Assert.That(Emit(Function("f", signature, [], [], Return(lambda))), Does.Contain("return func(s *string) bool {\n\t\treturn s == nil\n\t}"));
    Assert.That(Emit(plain, Function("f", signature, [], [], Return(new IrFunctionRef(signature, "plain"))), Function("g", signature, [], [], Return(lambda))), Does.Contain("func Plain(s *string) bool {"), "one type of the two");
    Assert.That(Emit(plain, Function("f", signature, [], [], Return(new IrFunctionRef(signature, "plain")))), Does.Contain("func Plain(s string) bool {").And.Contain("func F() func(string) bool {"));
  }

  /// <summary>What the writer proves holds for a node in one place, in the check as in the package (#4922).</summary>
  [Test]
  public void ANodeInTwoPlaces_IsNotRefused() {
    var read = Read(_text);
    var text = new IrConditional(IsNull(read), new IrStrConst(""), read);
    var joined = new IrIntrinsic(IrIntrinsicOp.StrJoin, IrType.String, [new IrStrConst(","), new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.String), [text, text])]);
    Assert.That(Problems(Function("f", IrType.String, [_text], [], Return(joined))), Is.Empty);
  }

  [TestCase("go1.18"), TestCase("go1.27")]
  public void TheCases_AreWrittenForEveryProfile(string profile) {
    var script = JavaScriptFrontend.Import("nulls.js", GoNullCases.Script).Module!;
    foreach (var module in new[] { PrototypeFixture.Import("Nulls.cs", GoNullCases.Source), script }) {
      var translated = GoFixtures.Translate(module, GoProfile.Parse(profile));
      Assert.That(translated.Problems, Is.Empty);
    }
  }

  [Test]
  public void AModuleVariable_IsAPointerWhereItMayBeNull() {
    var text = JavaScript("let last = null;\n/** @param {string} s */ export function keep(s) { last = s; }\nexport function size() { return last === null ? 0 : last.length; }");
    Assert.That(text, Does.Contain("var last *string").And.Contain("last = new(s)").And.Contain("plyUTF16Len(*last)"));
  }

  private static IrExpr Exception(params IrExpr[] arguments) {
    var type = IrExceptionClass.Exception;
    return new IrNew(IrType.Object(type), type.Constructors[arguments.Length], arguments);
  }

  /// <summary>A computed message is the text of the panic (#2968); one that is <c>null</c> gives the text .NET gives an exception without one.</summary>
  [Test]
  public void AThrownMessage_IsComputed() {
    const string Default = "Exception of type 'System.Exception' was thrown.";
    var joined = new IrIntrinsic(IrIntrinsicOp.StrConcat, IrType.String, [new IrStrConst("no "), Read(_text)]);
    Assert.That(Emit(Function("f", IrType.Void, [_text], [], new IrThrow(Exception(joined)))), Does.Contain("panic(\"no \" + s)"));
    Assert.That(Emit(Function("f", IrType.Void, [], [], new IrThrow(Exception(new IrStrConst("x"))))), Does.Contain("panic(\"x\")"));
    Assert.That(Emit(Function("f", IrType.Void, [], [], new IrThrow(Exception()))), Does.Contain($"panic(\"{Default}\")"));
    Assert.That(Emit(Function("f", IrType.Void, [_text], [], new IrIf(IsNull(Read(_text)), Block(new IrThrow(Exception(Read(_text)))), null))),
      Does.Contain($"if s != nil {{\n\t\t\tt = *s\n\t\t}} else {{\n\t\t\tt = \"{Default}\"\n\t\t}}\n\t\tpanic(t)"));
  }

  [Test]
  public void TheMessageOfAThrowThatIsAValue_IsComputedWhereItIsThrown() {
    var condition = new IrLocal("c", IrType.Bool);
    var thrown = new IrThrowExpression(IrType.I32, Exception(new IrConditional(Read(condition), new IrStrConst("a"), new IrStrConst("b"))));
    Assert.That(Emit(Function("f", IrType.I32, [condition], [], Return(thrown))), Does.Contain("return func() int32 {\n\t\tt := \"b\"\n\t\tif c {\n\t\t\tt = \"a\"\n\t\t}\n\t\tpanic(t)\n\t}()"));
  }

}
