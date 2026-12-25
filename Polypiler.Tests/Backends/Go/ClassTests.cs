using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// Classes in Go (#2898): a struct held through a pointer that embeds the struct of its base class,
/// methods with receivers, a dispatching method only where some class overrides one, the functions that
/// make objects, the conversion to the base class at every place and the check for <c>nil</c>. What the
/// package computes is compared with .NET by <c>be-go-classes.feature</c>.
/// </summary>
[TestFixture]
public sealed class ClassTests {

  private static readonly Lazy<string> _hierarchy = new(() => GoIr.Emit(PrototypeFixture.Import("Hierarchy.cs", GoClassCases.Source)));

  private static string Emit(IrModule module) => GoIr.Emit(module);

  private static string Emit(string source) => GoIr.Emit(PrototypeFixture.Import("S.cs", source));

  // The forms of the specification, each as gofmt writes it.
  [TestCase("type Savings struct {\n\tAccount\n\tMonths int32\n}", TestName = "Go class: the base class is embedded")]
  [TestCase("type Account struct {\n\tself    accountMethods\n\tbalance int32\n\tRate    int32\n}", TestName = "Go class: a private field is not exported, the root holds the object")]
  [TestCase("type accountMethods interface {\n\tfee(int32) int32\n\tkind() int32\n}", TestName = "Go class: the overridden methods are an interface")]
  [TestCase("func (a *Account) Fee(amount int32) int32 {\n\treturn a.self.fee(amount)\n}", TestName = "Go class: an overridden method selects the override")]
  [TestCase("func (a *Account) Object() any {\n\treturn a.self\n}", TestName = "Go class: the root gives the object")]
  [TestCase("return s.Account.kind()*10 + 2", TestName = "Go class: a base call names the embedded struct")]
  [TestCase("func (a *Account) SetBalance(value int32) {\n\ta.balance = value\n}", TestName = "Go class: a setter")]
  [TestCase("func (a *Account) Balance() int32 {\n\treturn a.balance\n}", TestName = "Go class: a getter")]
  [TestCase("func NewGiro() *Giro {\n\tg := &Giro{}\n\tg.self = g\n\taccountCtor(&g.Account, 100)\n\treturn g\n}", TestName = "Go class: a constructor in the function that makes the object")]
  [TestCase("func NewBonus(balance int32, partner *Account) *Bonus {\n\tb := &Bonus{}\n\tb.self = b\n\tbonusCtor(b, balance, partner)\n\treturn b\n}", TestName = "Go class: a constructor that returns early keeps a function of its own")]
  [TestCase("func NewEmpty() *Empty {\n\treturn &Empty{}\n}", TestName = "Go class: a constructor that does nothing")]
  [TestCase("type Empty struct {\n\t_ byte\n}", TestName = "Go class: objects without fields have an address of their own")]
  [TestCase("bonus.Partner = &s.Account", TestName = "Go class: a field takes the base class of a known object")]
  [TestCase("a := plyGiroAsAccount(none)", TestName = "Go class: a reference that may be nil is converted by a function")]
  [TestCase("func plyGiroAsAccount(o *Giro) *Account {\n\tif o == nil {\n\t\treturn nil\n\t}\n\treturn &o.Account\n}", TestName = "Go class: the conversion keeps nil")]
  [TestCase("plyNotNilAccount(pick(9)).Touch(logAdd(3))", TestName = "Go class: a receiver is checked before arguments with effects")]
  [TestCase("t := pick(9)\n\tt2 := logAdd(4)\n\tplyNotNilAccount(t).SetIgnored(t2)", TestName = "Go class: a setter's value is evaluated between the receiver and its check")]
  [TestCase("func (s *Savings) Get2(x, y int32) int32", TestName = "Go class: an overload gets a number")]
  [TestCase("func (b *Bonus) Account2() int32", TestName = "Go class: a method does not hide an embedded struct")]
  [TestCase("\tNewGiro()\n\tNewBonus(1, nil)\n", TestName = "Go class: an object made for its effect")]
  public void TheHierarchy_Contains(string form) => Assert.That(_hierarchy.Value, Does.Contain(form));

  [Test]
  public void AMethodNothingOverrides_IsCalledDirectly() {
    var text = Emit("public class A { public int X; public virtual int Get() => this.X; } public static class S { public static int F() { var a = new A(); return a.Get(); } }");
    Assert.That(text, Does.Contain("return a.Get()").And.Contain("func (a *A) Get() int32 {\n\treturn a.X\n}").And.Not.Contain("self"));
  }

  /// <summary>go vet holds a method named as one of Go's interfaces has it to the signature of that interface (#3199), which no method of the source has.</summary>
  [TestCase("int ReadByte() => 1", "a.ReadByte()", "ReadByte_() int32")]
  [TestCase("int readByte() => 1", "a.readByte()", "ReadByte_() int32")]
  [TestCase("void WriteByte(byte b) { }", "a.WriteByte(1)", "WriteByte_(b uint8)")]
  [TestCase("int UnreadByte() => 1", "a.UnreadByte()", "UnreadByte_() int32")]
  [TestCase("string MarshalJSON() => \"\"", "a.MarshalJSON()", "MarshalJSON_() string")]
  [TestCase("string MarshalJson() => \"\"", "a.MarshalJson()", "MarshalJson() string")]
  [TestCase("long Seek(long at, int from) => at + from", "a.Seek(1, 2)", "Seek_(at int64, from int32) int64")]
  [TestCase("int Seek(int at) => at", "a.Seek(1)", "Seek(at int32) int32")]
  [TestCase("int Seek() => 1", "a.Seek()", "Seek() int32")]
  [TestCase("int Scan(int x) => x", "a.Scan(1)", "Scan(x int32) int32")]
  [TestCase("bool Is(int x) => x > 0", "a.Is(1)", "Is(x int32) bool")]
  [TestCase("int ReadBytes() => 1", "a.ReadBytes()", "ReadBytes() int32")]
  public void AMethodNamedAsOneOfGosInterfaces_HasANameVetLeavesAlone(string method, string call, string signature) {
    var text = Emit($"public class A {{ public int X; public {method}; }} public static class S {{ public static void F() {{ var a = new A(); {call}; }} }}".Replace("};", "}"));
    Assert.That(text, Does.Contain($"func (a *A) {signature}").And.Contain($"\ta.{signature[..signature.IndexOf('(')]}("));
  }

  /// <summary>The names of <c>canonicalMethods</c> of go 1.27.4, in three classes: always, by the first parameter, in an error; those vet leaves to a type of the library.</summary>
  [Test]
  public void TheNamesVetAsksAbout_AreThoseOfTheAnalyzer() {
    string[] always = ["GobDecode", "GobEncode", "MarshalJSON", "MarshalXML", "ReadByte", "ReadRune", "UnmarshalJSON", "UnmarshalXML", "UnreadByte", "UnreadRune", "WriteByte"];
    string[] never = ["Format", "ReadFrom", "Scan", "WriteTo", "Flush", "Close", "MarshalJS", "MarshalXMK", "ReadBytf", "WriteBytes", "", "readByte"];
    Assert.Multiple(() => {
      Assert.That(always.Where(name => !GoNaming.IsStandardMethod(name, false, false)), Is.Empty);
      Assert.That(never.Where(name => GoNaming.IsStandardMethod(name, true, true)), Is.Empty);
      Assert.That((GoNaming.IsStandardMethod("Seek", true, false), GoNaming.IsStandardMethod("Seek", false, true)), Is.EqualTo((true, false)));
      foreach (var name in new[] { "As", "Is", "Unwrap" })
        Assert.That((GoNaming.IsStandardMethod(name, false, true), GoNaming.IsStandardMethod(name, true, false)), Is.EqualTo((true, false)), name);
    });
  }

  /// <summary>errors.Is and errors.As call these methods of an error, whatever they mean in the source.</summary>
  [TestCase("bool Is(int x) => x > 0", "Is_(x int32) bool")]
  [TestCase("bool As(int x) => x > 0", "As_(x int32) bool")]
  [TestCase("int Unwrap() => 1", "Unwrap_() int32")]
  public void AMethodErrorsCalls_HasAnotherNameInAnException(string method, string signature)
    => Assert.That(Emit($"public class E : System.Exception {{ public E() : base(\"e\") {{ }} public {method}; }} public static class S {{ public static void F() {{ throw new E(); }} }}"), Does.Contain($"func (e *E) {signature}"));

  [Test]
  public void AnOverrideNamedAsOneOfGosInterfaces_IsCalledByTheOtherName() {
    var text = Emit("public class A { public int X; public virtual long Seek(long at) => at; } public class B : A { public override long Seek(long at) => at + 1; } "
      + "public static class S { public static long F(int k) { A a = new B(); if (k > 0) a = new A(); return a.Seek(5); } }");
    Assert.That(text, Does.Contain("func (a *A) Seek_(at int64) int64 {\n\treturn a.self.seek(at)\n}").And.Contain("\tseek(int64) int64\n").And.Contain("func (b *B) seek(at int64) int64 {").And.Contain("a.Seek_(5)"));
  }

  /// <summary>The names a caller of the package asks for are given of a module with such a method as well.</summary>
  [Test]
  public void TheNamesOfTheFunctions_AreGivenBesideSuchAMethod() {
    var module = PrototypeFixture.Import("S.cs", "public class A { public int X; public int ReadByte() => this.X; } public static class S { public static int F() => new A().ReadByte(); }");
    Assert.That(GoEmitter.FunctionNames(module), Does.ContainKey("F").WithValue("F"));
  }

  /// <summary>An overload beside it keeps the name where its own signature is none vet asks about.</summary>
  [Test]
  public void AnOverloadOfAnotherSignature_KeepsTheName() {
    var text = Emit("public class A { public int X; public long Seek(long at) => at; public int Seek(int at) => at; } public static class S { public static long F() { var a = new A(); return a.Seek(5L) + a.Seek(6); } }");
    Assert.That(text, Does.Contain(") Seek_(at int64) int64 {").And.Contain(") Seek(at int32) int32 {"));
  }

  /// <summary>Go hides a member behind one of its name in the same line of descent only (#3025): two classes of one base class share their names.</summary>
  [Test]
  public void ClassesOfOneBaseClass_HaveMembersOfOneName() {
    var text = Emit("public class A { public int X; } public class B : A { private int _key; public int Key { get => this._key; set => this._key = value; } public int Size; public int Sum() => this.Size; } "
      + "public class C : A { private int _key; public int Key { get => this._key; set => this._key = value; } public int Size; public int Sum() => this.Size + 1; } "
      + "public static class S { public static int F() { var b = new B(); var c = new C(); b.Key = 1; c.Key = 2; b.Size = 3; c.Size = 4; return b.Key + c.Key + b.Sum() + c.Sum(); } }");
    foreach (var (type, receiver) in new[] { ("B", "b"), ("C", "c") }) {
      Assert.That(text, Does.Contain($"type {type} struct {{\n\tA\n\tkey  int32\n\tSize int32\n}}"));
      Assert.That(text, Does.Contain($"func ({receiver} *{type}) Key() int32").And.Contain($"func ({receiver} *{type}) SetKey(value int32)").And.Contain($"func ({receiver} *{type}) Sum() int32"));
    }
  }

  /// <summary>A name taken anywhere in the line of descent - by a member of a base class, however far, of a derived one, or by the struct embedded - gets a number, in a sibling none.</summary>
  [Test]
  public void AMemberInTheLineOfDescentOfItsName_GetsANumber() {
    var text = Emit("public class A { public int deep_level; } public class B : A { public int near_level; } public class C : B { public int DeepLevel() => 1; public int NearLevel() => 2; public int B() => 4; } "
      + "public class D : A { public int B() => 3; public int near_level; } public static class S { public static int F() { var c = new C(); var d = new D(); return c.DeepLevel() + c.NearLevel() + c.B() + d.B() + d.near_level; } }");
    Assert.That(text, Does.Contain("func (c *C) DeepLevel() int32").And.Contain("func (c *C) NearLevel() int32"), "the methods take their names first");
    Assert.That(text, Does.Contain("\tDeepLevel2 int32").And.Contain("\tNearLevel2 int32"), "a field of a base class gives way to a method of a derived one");
    Assert.That(text, Does.Contain("func (c *C) B2() int32"), "C embeds B");
    Assert.That(text, Does.Contain("func (d *D) B() int32").And.Contain("\tNearLevel int32"), "D does not");
  }

  /// <summary>
  /// A method keeps its name, the accessor of a property that wants it as well gives way (#3063), whichever
  /// class of the line of descent declares which; without such a method the accessors have their usual names.
  /// </summary>
  [TestCase("public class A { public int K; public int Key { get => this.K; set => this.K = value; } } public class B : A { public void SetKey(int k) => this.K = 2 * k; public void SetKey2(int k) => this.K = 3 * k; }", "A", "B", TestName = "Go class: the property is the base's")]
  [TestCase("public class A { public int K; public void SetKey(int k) => this.K = 2 * k; public void SetKey2(int k) => this.K = 3 * k; } public class B : A { public int Key { get => this.K; set => this.K = value; } }", "B", "A", TestName = "Go class: the methods are the base's")]
  [TestCase("public class B { public int K; public int Key { get => this.K; set => this.K = value; } public void SetKey(int k) => this.K = 2 * k; public void SetKey2(int k) => this.K = 3 * k; }", "B", "B", TestName = "Go class: both are of one class")]
  public void AnAccessor_GivesWayToAMethodOfItsName(string classes, string property, string methods) {
    var text = Emit(classes + " public static class S { public static int F() { var b = new B(); b.SetKey(1); b.SetKey2(2); b.Key = 3; return b.Key; } }");
    var (accessors, declaring) = ($"func ({property.ToLowerInvariant()} *{property}) ", $"func ({methods.ToLowerInvariant()} *{methods}) ");
    Assert.That(text, Does.Contain(declaring + "SetKey(k int32) {").And.Contain(declaring + "SetKey2(k int32) {"));
    Assert.That(text, Does.Contain(accessors + "SetKeyProperty(value int32) {").And.Contain(accessors + "Key() int32 {"));
    Assert.That(text, Does.Contain(".SetKey(1)").And.Contain(".SetKey2(2)").And.Contain(".SetKeyProperty(3)").And.Contain(".Key()"));
  }

  /// <summary>The other accessor, one that is not exported, and the number as the last resort (#3063).</summary>
  [Test]
  public void AnAccessorThatGivesWay_MayBeAGetter_AndGetsANumberLast() {
    var text = Emit("public class A { public int X; public int Size { get => this.X; set => this.X = value; } public int size() => 7; public void SetSize(int n) => this.X = n; public void SetSizeProperty(int n) => this.X = -n; "
      + "private int Turn { get => this.X; } private int turn() => 8; public int Both() => this.Turn + this.turn(); } "
      + "public static class S { public static int F() { var a = new A(); a.Size = 4; return a.Size + a.size() + a.Both(); } }");
    Assert.That(text, Does.Contain("func (a *A) Size() int32 {\n\treturn 7\n}").And.Contain("func (a *A) SizeProperty() int32 {\n\treturn a.X\n}"));
    Assert.That(text, Does.Contain("func (a *A) SetSizeProperty(n int32) {").And.Contain("func (a *A) SetSizeProperty2(value int32) {"));
    Assert.That(text, Does.Contain("func (a *A) turn() int32 {\n\treturn 8\n}").And.Contain("func (a *A) turnProperty() int32 {"));
  }

  /// <summary>An accessor a derived class overrides gives way with its body, which every class of the hierarchy names alike (#3063).</summary>
  [Test]
  public void AnOverriddenAccessorThatGivesWay_SelectsTheOverride() {
    var imported = JavaScriptFrontend.Import("m.js", "class A { constructor() { this.x = 1; } get size() { return this.x | 0; } set size(v) { this.x = v | 0; } setSize(v) { this.x = (v | 0) * 2 | 0; } } "
      + "class B extends A { constructor() { super(); this.y = 0; } get size() { return 5; } set size(v) { this.y = v | 0; } } "
      + "function use(a) { a.setSize(3); a.size = 4; return a.size; } export function f() { return (use(new A()) + use(new B())) | 0; }");
    Assert.That(imported.Module, Is.Not.Null, string.Join("\n", imported.Diagnostics));
    var text = Emit(imported.Module!);
    Assert.That(text, Does.Contain("func (a *A) SetSize(v int32) {").And.Contain(".SetSize(3)\n").And.Contain("a.SetSizeProperty(4)\n"));
    Assert.That(text, Does.Contain("func (a *A) SetSizeProperty(v int32) {\n\ta.self.setSizeProperty(v)\n}").And.Contain("func (b *B) setSizeProperty(v int32) {"));
  }

  /// <summary>An overload takes the next number that is no name of a method declared after it (#3063).</summary>
  [Test]
  public void AnOverload_LeavesTheNamesOfTheOtherMethods() {
    var text = Emit("public class A { public int Get() => 1; public int Get(int x) => x; public int get2() => 3; } public static class S { public static int F() { var a = new A(); return a.Get() + a.Get(2) + a.get2(); } }");
    Assert.That(text, Does.Contain("func (a *A) Get() int32 {\n\treturn 1\n}").And.Contain("func (a *A) Get2() int32 {\n\treturn 3\n}").And.Contain("func (a *A) Get3(x int32) int32 {"));
  }

  [Test]
  public void AVirtualCall_NamesTheBodyWhereEveryObjectSelectsIt() {
    var text = Emit("public abstract class A { public abstract int M(); } public class B : A { public override int M() => 2; } public class C : B { public int N() => 3; } "
      + "public static class S { static int OfB(B b) => b.M(); static int OfA(A a) => a.M(); public static int F() => OfB(new C()) + OfA(new B()); }");
    Assert.That(text, Does.Contain("return plyNotNilB(b).m()"), "B and C share one body, of B");
    Assert.That(text, Does.Contain("return a.M()"), "the body is one of a derived class");
    Assert.That(text, Does.Not.Contain("func NewA("), "an abstract class has no objects");
  }

  [Test]
  public void WhatIsNotPublic_IsNotExported() {
    var text = Emit("internal class A { private readonly int _x; internal A(int x) { this._x = x; } internal virtual int M() => this._x; } internal class B : A { internal B() : base(4) { } internal override int M() => 1; } "
      + "public static class S { public static int F() { A a = new B(); return a.M(); } }");
    Assert.That(text, Does.Contain("func newB() *B").And.Contain("func (a *A) m() int32 {\n\treturn a.self.mBody()\n}").And.Contain("func (b *B) mBody() int32").And.Contain("\tx    int32"));
    Assert.That(text, Does.Not.Contain("newA("), "a constructor nothing but a derived class uses makes no object");
  }

  [Test]
  public void TheReceiver_LeavesTheNamesOfTheLocals() {
    var text = Emit("public class Point { public int X; public int Add(int p) => this.X + p; } public static class S { public static int F() { var q = new Point(); return q.Add(1); } }");
    Assert.That(text, Does.Contain("func (point *Point) Add(p int32) int32 {\n\treturn point.X + p\n}"));
  }

  [Test]
  public void AStaticMethod_IsAFunctionOfThePackage()
    => Assert.That(Emit("public class A { public static int Twice(int x) => 2 * x; } public static class S { public static int F() => A.Twice(4); }"), Does.Match(@"return [aA]Twice\(4\)").And.Match(@"func [aA]Twice\(x int32\) int32"));

  /// <summary>Where a body may run without its object, or reach something observable first, the call checks the reference; where it reads a field first, Go does.</summary>
  [TestCase("this.X", false)]
  [TestCase("this.X + 1", false)]
  [TestCase("this.X > 0 && q ? 1 : 2", false)]
  [TestCase("q && this.X > 0 ? 1 : 2", true)]
  [TestCase("7", true)]
  [TestCase("a[0] + this.X", true)]
  [TestCase("S.G() + this.X", true)]
  public void AReferenceThatMayBeNil_IsCheckedWhereTheBodyDoesNotReadIt(string body, bool isChecked) {
    var text = Emit($"public class A {{ public int X; public int M(bool q, int[] a) => {body}; }} public static class S {{ public static int G() => 1; static A Pick(bool b) {{ if (b) return new A(); return null; }} public static int F(bool b, int[] a) => Pick(b).M(b, a); }}");
    Assert.That(text.Contains("plyNotNilA(pick(b)).M(", StringComparison.Ordinal), Is.EqualTo(isChecked), text);
  }

  [TestCase("this.X = v;", false)]
  [TestCase("var y = this.X; this.X = v + y;", false)]
  [TestCase("if (this.X > 0) this.X = v;", false)]
  [TestCase("", true)]
  [TestCase("while (v > 0) --v;", true)]
  public void AMethodWithoutAResult_IsCheckedTheSameWay(string body, bool isChecked) {
    var text = Emit($"public class A {{ public int X; public void M(int v) {{ {body} }} }} public static class S {{ static A Pick(bool b) {{ if (b) return new A(); return null; }} public static void F(bool b) => Pick(b).M(3); }}");
    Assert.That(text.Contains("plyNotNilA(pick(b)).M(", StringComparison.Ordinal), Is.EqualTo(isChecked), text);
  }

  /// <summary>The base class of a value in the arms of a conditional, of null, of an upcast written out and of an optional, which no frontend writes this way yet.</summary>
  [Test]
  public void EveryPlace_TakesAValueOfADerivedClass() {
    var module = PrototypeFixture.Import("S.cs", "public class A { public int X; } public class B : A { } public static class S { static B Pick() => new B(); public static int F() { A a = Pick(); return a.X; } }");
    var (a, b) = (IrType.Object(module.Types.OfType<IrClassType>().Single(type => type.Name == "A")), IrType.Object(module.Types.OfType<IrClassType>().Single(type => type.Name == "B")));
    var pick = module.Functions.Single(function => function.Name == "Pick");
    var flag = new IrLocal("flag", IrType.Bool);
    var held = new IrLocal("held", a);
    IrExpr Call() => new IrCall(pick.Name, b, []);
    IrFunction Returning(string name, IrExpr value) => new(name, true, IrType.Bool, [flag], [held], new IrBlock([new IrDeclare(held, value), new IrReturn(new IrIsNull(new IrLocalRef(held)))]));
    var text = GoIr.Emit(module with {
      Functions = [.. module.Functions, Returning("Choice", new IrConditional(new IrLocalRef(flag), Call(), new IrNull(b)) { Type = b }), Returning("Written", new IrCast(a, Call())),
        Returning("AsWritten", new IrAsCast(a, Call())), Returning("Same", new IrCast(a, new IrCast(a, Call()))), Returning("Nil", new IrNull(b)),
        new("Several", true, IrType.List(a), [], [], new IrBlock([new IrReturn(new IrCollection(IrCollectionOp.ListOf, IrType.List(a), [Call(), new IrNull(b)]))]))]
    });
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("var held *A\n\tif flag {\n\t\theld = plyBAsA(pick())\n\t} else {\n\t\theld = nil\n\t}"));
      Assert.That(text, Does.Contain("func Written(flag bool) bool {\n\theld := plyBAsA(pick())"));
      Assert.That(text, Does.Contain("func AsWritten(flag bool) bool {\n\theld := plyBAsA(pick())"));
      Assert.That(text, Does.Contain("func Same(flag bool) bool {\n\theld := plyBAsA(pick())"));
      Assert.That(text, Does.Contain("return &[]*A{plyBAsA(pick()), nil}"));
      Assert.That(text, Does.Contain("func Nil(flag bool) bool {\n\tvar held *A\n"));
    });
  }

  /// <summary>Every operand of a list of a base class that is an element: the literal, the changes and the searches.</summary>
  [TestCase("l.Add(x);", "append(*l, plyBAsA(x))")]
  [TestCase("l.Insert(0, x);", "slices.Insert(*l, 0, plyBAsA(x))")]
  [TestCase("l[0] = x;", "(*l)[0] = plyBAsA(x)")]
  [TestCase("l = new System.Collections.Generic.List<A> { x, new B() };", "append(*t2, plyBAsA(x), &NewB().A)")]
  [TestCase("seen = l.Contains(x);", "slices.Contains(*l, plyBAsA(x))")]
  [TestCase("at = l.IndexOf(x);", "slices.Index(*l, plyBAsA(x))")]
  public void AList_TakesAnElementOfADerivedClass(string statement, string form) {
    var text = Emit($"public class A {{ public int X; }} public class B : A {{ }} public static class S {{ public static int F(System.Collections.Generic.List<A> l, B x) {{ var seen = false; var at = 0; {statement} return seen ? at : l.Count; }} }}");
    Assert.That(text, Does.Contain(form));
  }

  /// <summary>.NET's checked loop is a <c>range</c> where no body its calls may select changes a list of the type, and refused where one does.</summary>
  [TestCase("x.X", "x.X", true)]
  [TestCase("S.Seen.Count", "x.Same()", true)]
  [TestCase("S.Grow()", "x.X", false)]
  public void ACheckedLoop_FollowsTheMethodsItsBodyCalls(string derived, string called, bool ranged) {
    var module = PrototypeFixture.Import("S.cs", $"public class A {{ public int X; public virtual int M() => 1; public int Same() => this.X; }} public class B : A {{ public override int M() {{ var x = this; return {derived}; }} }} "
      + $"public static class S {{ internal static System.Collections.Generic.List<int> Seen = new System.Collections.Generic.List<int>(); static readonly System.Collections.Generic.List<A> All = new System.Collections.Generic.List<A>(); internal static int Grow() {{ All.Add(new B()); return 1; }} public static int F() {{ var sum = 0; foreach (var x in All) sum += x.M() + {called}; return sum; }} }}");
    if (ranged)
      Assert.That(GoIr.Emit(module), Does.Contain("for _, x := range *"));
    else
      Assert.That(GoIr.Problems(module), Has.Some.Contains(GoEmitter.ControlUnsupported));
  }

  /// <summary>What an interface method changes is not known: the loop is refused beside the interface, and nothing looks for a body the method has not.</summary>
  [Test]
  public void ACheckedLoopThatCallsAnInterface_IsRefused() {
    var problems = GoIr.Problems(PrototypeFixture.Import("S.cs", "public interface I { int M(); } public class A : I { public int M() => 1; } public static class S { static int Of(I i) => i.M(); "
      + "public static int F(System.Collections.Generic.List<int> l, I i) { var sum = 0; foreach (var x in l) sum += x + i.M() + Of(i); return sum; } }"));
    Assert.That(problems, Has.Some.Contains(GoEmitter.TypeUnsupported).And.Some.Contains(GoEmitter.ControlUnsupported));
  }

  [TestCase("public interface I { int M(); } public class A : I { public int M() => 1; } public static class S { public static int F() { I i = new A(); return i.M(); } }", GoEmitter.TypeUnsupported)]
  public void WhatHasNoFormYet_IsRefused(string source, string code)
    => Assert.That(GoIr.Problems(PrototypeFixture.Import("S.cs", source)), Has.Some.Contains(code));

  [Test]
  public void ATestWrittenTwice_IsWrittenOnce() {
    var text = Emit("public class A { public int X; } public static class S { static bool G() => true; public static bool F(A a, A b) => ReferenceEquals(a, b) && a == b; "
      + "public static bool Apart(A a, bool q) => a != null && q && a != null; public static bool Either(A a, bool q) => q || a == null || q; public static bool Mixed(A a, bool q) => (q || a == null) && q; public static bool Called() => G() && G(); }");
    Assert.That(text, Does.Contain("return a == b\n").And.Contain("return a != nil && q\n").And.Contain("return q || a == nil\n").And.Contain("return (q || a == nil) && q\n"));
    Assert.That(text, Does.Contain("return g() && g()\n"), "a call may give another value the second time");
  }

}
