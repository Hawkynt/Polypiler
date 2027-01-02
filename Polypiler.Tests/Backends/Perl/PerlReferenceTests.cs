using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;
using static Polypiler.Tests.Backends.Perl.PerlIr;

namespace Polypiler.Tests.Backends.Perl;

/// <summary>
/// Parameters passed by reference in Perl (#3042, ADR 0013): a reference to a scalar, <c>\$x</c>, read and written as
/// <c>$$x</c>. The values are .NET's, of the C# compiler's build of the same source; those of the modules no C# source
/// gives are the interpreter's.
/// </summary>
[TestFixture]
public sealed class PerlReferenceTests {

  private static readonly IrLocal _x = new("x", IrType.I32) { Mode = IrLocalMode.Ref };
  private static readonly IrLocal _seen = new("seen", IrType.I32) { Mode = IrLocalMode.In };
  private static readonly IrLocal _k = L("k", IrType.I32);
  private static readonly IrLocal _i = L("i", IrType.I32);
  private static readonly IrLocal _n = L("n", IrType.I32);
  private static readonly IrLocal _a = L("a", IrType.Array(IrType.I32));

  /// <summary><c>static int Next(ref int x) { x = x + 1; return x; }</c></summary>
  private static readonly IrFunction _next = Function("Next", false, IrType.I32, [_x], new IrRefStore(_x, Bin(IrBinaryOp.Add, new IrRefLoad(_x), I(1))), new IrReturn(new IrRefLoad(_x)));

  /// <summary><c>static int Peek(in int seen) => seen * 3;</c></summary>
  private static readonly IrFunction _peek = Function("Peek", false, IrType.I32, [_seen], new IrReturn(Bin(IrBinaryOp.Multiply, new IrRefLoad(_seen), I(3))));

  private static readonly Lazy<IrModule> _source = new(() => PrototypeFixture.Import("References.cs", GoReferenceCases.Source));

  private static readonly Lazy<GeneratedCSharp> _compiled = new(() => GeneratedCSharp.CompileSource(GoReferenceCases.Source));

  /// <summary>What .NET gives, computed once: the functions share static fields, which the profiles' tests, run side by side, would write at the same time.</summary>
  private static readonly Lazy<string[]> _expected = new(() => [.. GoReferenceCases.Calls.Select(call => $"{call}: {PrototypeFixture.InvokedOutcome(_compiled.Value.Method(call.Method), call)}")]);

  private static readonly string[] _profiles = ["perl/5", "perl/5.8", "perl/5.6"];

  private static IrCall Next(IrExpr place) => new("Next", IrType.I32, [new IrRef(place)]);

  private static IrCall Peek(IrExpr argument) => new("Peek", IrType.I32, [argument]);

  private static IrBinary Add(IrExpr left, IrExpr right) => Bin(IrBinaryOp.Add, left, right);

  private static PerlProfile Profile(string name) => PerlProfile.TryParse(name, null, out var profile, out var error) ? profile! : throw new AssertionException(error ?? name);

  /// <summary>A module of <see cref="_next"/>, <see cref="_peek"/> and the given functions.</summary>
  private static IrModule Module(params IrFunction[] functions) => new("M", [_next, _peek, .. functions]);

  /// <summary>Test design, happy path and boundaries: every place, type and order of evaluation gives what .NET gives, in each profile, without a warning.</summary>
  [TestCaseSource(nameof(_profiles))]
  public void TheFunctions_GiveWhatDotNetGives(string profile) {
    Assert.That(Outcomes(_source.Value, GoReferenceCases.Calls, profile), Is.EqualTo(_expected.Value));
  }

  /// <summary>Test design, happy path: structs and strings that may be null by reference, reference locals, variables a pass knows something of.</summary>
  [TestCaseSource(nameof(_profiles))]
  public void TheModule_GivesWhatTheInterpreterGives(string profile) {
    var module = GoReferenceCases.Module;
    // The length of a string that is null is undef in perl, whoever made it null: no matter of references.
    var cases = GoReferenceCases.ModuleCalls.Where(call => call is not { Method: "Proven", Arguments: [0] }).Select(call => (Call: call, Value: PrototypeFixture.InterpretedOutcome(module, call))).Concat(GoReferenceCases.HoledCalls).ToList();
    Assert.That(Outcomes(module, [.. cases.Select(entry => entry.Call)], profile), Is.EqualTo(cases.Select(entry => $"{entry.Call}: {entry.Value}")));
  }

  /// <summary>Test design, equivalence: the forms of the parameter, its reads and writes, and of each place.</summary>
  [Test]
  public void AReference_IsAReferenceToAScalar() {
    var global = new IrGlobal("g", IrType.I32, I(1));
    var local = Function("F", IrType.I32, [_k], new IrDeclare(_i, R(_k)), new IrReturn(Next(R(_i))));
    var element = Function("G", IrType.I32, [_a, _k], new IrReturn(Next(new IrArrayLoad(R(_a), R(_k)))));
    var passed = Function("H", false, IrType.I32, [_x], new IrReturn(Next(new IrRefLoad(_x))));
    var static_ = Function("K", IrType.I32, [], new IrReturn(Next(new IrGlobalRef(global))));
    var text = Emit(Module(local, element, passed, static_) with { Globals = [global] });
    Assert.Multiple(() => {
      Assert.That(text, Does.Contain("my ($x_) = @_;").And.Contain("$$x_ = ").And.Contain("return $$x_;"));
      Assert.That(text, Does.Contain("(\\$i)").And.Contain("? \\$a_->[$k] : die \"IndexOutOfRange: index $k\\n\")").And.Contain("($x_)").And.Contain("(\\$_g_g)"));
    });
  }

  /// <summary>Test design, equivalence: a value passed <c>in</c> is a reference to a copy, a constant a reference to itself, a place a reference to the place.</summary>
  [Test]
  public void AValuePassedIn_IsAReferenceToACopy() {
    var text = Emit(Module(Function("F", IrType.I32, [_k], new IrReturn(Add(Add(Peek(new IrRef(R(_k))), Peek(R(_k))), Peek(I(5)))))));
    Assert.That(text, Does.Contain("(\\$k)").And.Contain("(\\do { my $_r = $k })").And.Contain("(\\5)"));
  }

  /// <summary>Test design, boundary: an operand is copied where one behind it writes its variable, and only there.</summary>
  [Test]
  public void AnOperand_IsCopiedWhereALaterOneWritesIt() {
    string Of(IrExpr value) => Emit(Module(Function("F", IrType.I32, [_k], new IrDeclare(_i, R(_k)), new IrReturn(value))));
    Assert.Multiple(() => {
      Assert.That(Of(Add(R(_i), Next(R(_i)))), Does.Contain("(do { my $_h = $i })"));
      Assert.That(Of(Add(Next(R(_i)), R(_i))), Does.Not.Contain("$_h"));
      Assert.That(Of(Add(R(_k), Next(R(_i)))), Does.Not.Contain("$_h"));
      Assert.That(Of(Add(R(_i), Peek(new IrRef(R(_i))))), Does.Not.Contain("$_h"), "nothing is written");
      Assert.That(Of(new IrConditional(Bin(IrBinaryOp.Equal, R(_i), I(1)), Next(R(_i)), R(_i))), Does.Not.Contain("$_h"), "the condition is done before the arms");
    });
  }

  /// <summary>Test design, boundary: a value behind a choice, and what may be the place a parameter names, are aliases too.</summary>
  [Test]
  public void AnOperandThatMayBeThePlace_IsCopied() {
    var choice = new IrConditional(Bin(IrBinaryOp.Equal, R(_k), I(0)), R(_i), R(_k));
    var chosen = Function("F", IrType.I32, [_k], new IrDeclare(_i, R(_k)), new IrReturn(Add(choice, Next(R(_i)))));
    var through = Function("G", false, IrType.I32, [_x, _a], new IrReturn(Add(new IrRefLoad(_x), Next(new IrArrayLoad(R(_a), I(0))))));
    var element = Function("H", false, IrType.I32, [_x, _a], new IrReturn(Add(new IrArrayLoad(R(_a), I(0)), Next(new IrRefLoad(_x)))));
    var texts = new[] { chosen, through, element }.Select(function => Emit(Module(function))).ToList();
    Assert.That(texts[0], Does.Contain("? (do { my $_h = $i }) : $k"));
    Assert.That(texts[1], Does.Contain("(do { my $_h = $$x_ })"));
    Assert.That(texts[2], Does.Contain("(do { my $_h = (0 >= 0"));
  }

  /// <summary>Test design, boundary: a global a later operand writes is copied once (#3938), in a module with references too.</summary>
  [Test]
  public void AGlobalALaterOperandWrites_IsCopiedOnce() {
    var global = new IrGlobal("g", IrType.I32, I(1));
    var text = Emit(Module(Function("F", IrType.I32, [], new IrReturn(Add(new IrGlobalRef(global), Next(new IrGlobalRef(global)))))) with { Globals = [global] });
    Assert.That(text, Does.Contain("(do { my $_h = $_g_g })").And.Not.Contain("$_g = "));
  }

  /// <summary>Test design, boundary: a counter passed by reference is stepped by the call; one only read is a range.</summary>
  [Test]
  public void ALoopWhoseCounterIsPassed_IsNoRange() {
    string Of(params IrStmt[] body) => Emit(Module(Function("F", IrType.I32, [_n], new IrDeclare(_i, I(0)),
      new IrFor(Bin(IrBinaryOp.Less, R(_i), R(_n)), Block(body), Block(new IrAssign(_i, Add(R(_i), I(1))))), new IrReturn(R(_n)))));
    Assert.Multiple(() => {
      Assert.That(Of(new IrExprStmt(Peek(R(_i)))), Does.Contain("for my $i (0 .. $n - 1)"));
      Assert.That(Of(new IrExprStmt(Next(R(_i)))), Does.Contain("while ($i < $n)"));
      Assert.That(Of(new IrExprStmt(Next(R(_n)))), Does.Contain("while ($i < $n)"), "the bound");
      Assert.That(Of(new IrAssign(_n, Bin(IrBinaryOp.Subtract, R(_n), I(1)))), Does.Contain("while ($i < $n)"), "the bound, assigned");
    });
  }

  /// <summary>Test design, boundary: perl's <c>for my $v (@a)</c> names the element itself, so a variable written or passed keeps its copy.</summary>
  [Test]
  public void ALoopOverTheElements_DoesNotWriteThem() {
    var v = L("v", IrType.I32);
    string Of(params IrStmt[] body) => Emit(Module(Function("F", IrType.I32, [_a], new IrDeclare(_i, I(0)),
      new IrFor(Bin(IrBinaryOp.Less, R(_i), new IrArrayLength(R(_a))), Block([new IrDeclare(v, new IrArrayLoad(R(_a), R(_i))), .. body]), Block(new IrAssign(_i, Add(R(_i), I(1))))), new IrReturn(I(0)))));
    Assert.Multiple(() => {
      Assert.That(Of(new IrExprStmt(Peek(R(v)))), Does.Contain("for my $v (@$a_)"));
      Assert.That(Of(new IrExprStmt(Next(R(v)))), Does.Contain("my $v = "));
      Assert.That(Of(new IrAssign(v, I(0))), Does.Contain("my $v = "));
      Assert.That(Of(new IrExprStmt(Next(new IrArrayLoad(R(_a), I(0))))), Does.Contain("my $v = "));
    });
  }

  /// <summary>Test design, boundary: an array whose element a call writes is no byte string a caller may pass.</summary>
  [Test]
  public void AnArrayWithAPassedElement_IsTakenAsAnArray() {
    var bytes = L("b", IrType.Array(IrType.U8));
    var b = new IrLocal("x", IrType.U8) { Mode = IrLocalMode.Ref };
    var set = Function("Set", false, IrType.Void, [b], new IrRefStore(b, C(IrType.U8, 7)));
    var whole = new IrLocal("w", bytes.Type) { Mode = IrLocalMode.Ref };
    string Of(params IrFunction[] functions) => Emit(new IrModule("M", [set, .. functions]));
    Assert.Multiple(() => {
      Assert.That(Of(Function("F", IrType.Void, [bytes], new IrExprStmt(new IrCall("Set", IrType.Void, [new IrRef(new IrArrayLoad(R(bytes), I(0)))])))), Does.Not.Contain("unpack('C*'"));
      Assert.That(Of(Function("F", IrType.I32, [bytes], new IrReturn(new IrArrayLength(R(bytes))))), Does.Contain("unpack('C*'"));
      Assert.That(Of(Function("F", IrType.I32, [whole], new IrReturn(new IrArrayLength(new IrRefLoad(whole))))), Does.Not.Contain("unpack('C*'"), "a reference is no string");
    });
  }

  /// <summary>Test design, happy path: a caller in Perl passes <c>\$x</c> to an exported function, whose documentation says so.</summary>
  [Test]
  public void AnExportedFunction_TakesTheReference() {
    var module = new IrModule("M", [_next with { IsPublic = true }]);
    Assert.That(Emit(module), Does.Contain("=head2 next_($x_)\n\nTakes a reference to $x_. Returns i32."));
    Assert.That(Run(module, "my $v = 4; print M::next_(\\$v), ' ', $v;"), Is.EqualTo("5 5"));
  }

  /// <summary>Test design, equivalence: an element of a byte string is the eight bits of it, which <c>vec</c> names.</summary>
  [Test]
  public void AnElementOfAByteString_IsItsBits() {
    var options = PerlEmitOptions.Default;
    var profile = PerlProfile.Default with { ByteStorage = PerlByteStorage.String };
    var (a, b, t) = (new IrLocal("a", IrType.U8) { Mode = IrLocalMode.Ref }, new IrLocal("b", IrType.U8) { Mode = IrLocalMode.Ref }, L("t", IrType.U8));
    var swap = Function("Swap", false, IrType.Void, [a, b], new IrDeclare(t, new IrRefLoad(a)), new IrRefStore(a, new IrRefLoad(b)), new IrRefStore(b, R(t)));
    var d = L("d", IrType.Array(IrType.U8));
    IrRef At(IrExpr index) => new(new IrArrayLoad(R(d), index));
    var module = new IrModule("M", [swap, Function("F", IrType.Void, [d, _k], new IrExprStmt(new IrCall("Swap", IrType.Void, [At(I(0)), At(R(_k))])))]);
    Assert.That(Emit(module, profile, options), Does.Contain("\\vec($$_b, $_i, 8)"));
    Assert.That(Run(module, "my $s = 'abc'; M::f(\\$s, 2); print $s; eval { M::f(\\$s, 3) }; print $@; eval { M::f(undef, 0) }; print $@ =~ /^(Can't use an undefined value as a SCALAR reference)/;", profile), Is.EqualTo("cbaIndexOutOfRange: index 3\nCan't use an undefined value as a SCALAR reference"));
  }

  /// <summary>Test design, error path: the element is checked where the reference is made, and never comes into being by it.</summary>
  [Test]
  public void AnElementOutside_TrapsWhereTheReferenceIsMade() {
    var ignore = Function("Ignore", false, IrType.Void, [_x], new IrReturn(null));
    var module = new IrModule("M", [ignore, Function("F", IrType.Void, [_a, _k], new IrExprStmt(new IrCall("Ignore", IrType.Void, [new IrRef(new IrArrayLoad(R(_a), R(_k)))]))),
      Function("G", IrType.Void, [_a, _k], new IrExprStmt(new IrCall("Ignore", IrType.Void, [new IrRef(new IrArrayLoad(R(_a), Add(R(_k), I(1))))])))]);
    Assert.That(Run(module, """
      my $a = [1, 2];
      for my $f (\&M::f, \&M::g) { for my $at (-2, -1, 0, 1, 2) { eval { $f->($a, $at) }; print $@ =~ /^(\w+)/ ? $1 : 'ok', ' '; } my $none; eval { $f->($none, -1) }; print $@ =~ /^Can't use an undefined value as an ARRAY/ && !defined $none ? 'null' : $@, "\n"; }
      print scalar(@$a);
      """), Is.EqualTo("IndexOutOfRange IndexOutOfRange ok ok IndexOutOfRange null\nIndexOutOfRange ok ok IndexOutOfRange IndexOutOfRange null\n2"));
  }

  /// <summary>A class <c>Box</c> with a field <c>V</c> and the methods <c>Step</c>, which passes its own field, and <c>Of</c>, which passes the field of another object.</summary>
  private static IrModule Boxes() {
    var box = new IrClassType("Box");
    var field = new IrField("V", IrType.I32, false);
    box.Define([field]);
    var type = IrType.Object(box);
    IrLocal self = L("self", type), other = L("other", type), made = L("made", type);
    IrExpr Passed(IrLocal target) => Next(new IrFieldLoad(R(target), field));
    var ctor = new IrConstructor("Box_ctor");
    var (step, of) = (new IrMethod("Step", "Box_Step", false), new IrMethod("Of", "Box_Of", false));
    box.DefineMembers([ctor], [step, of], [], []);
    return new("M", [
      _next,
      Function("Box_ctor", false, IrType.Void, [self, _k], new IrFieldStore(R(self), field, R(_k))),
      Function("Box_Step", false, IrType.I32, [self], new IrReturn(Passed(self))),
      Function("Box_Of", false, IrType.I32, [self, other], new IrReturn(Passed(other))),
      Function("F", IrType.I32, [_k], new IrDeclare(made, new IrNew(type, ctor, [R(_k)])),
        new IrReturn(Add(Bin(IrBinaryOp.Multiply, new IrMethodCall(IrType.I32, step, R(made), []), I(100)), new IrMethodCall(IrType.I32, of, R(made), [R(made)])))),
      Function("N", IrType.I32, [], new IrDeclare(made, new IrNew(type, ctor, [I(1)])), new IrReturn(new IrMethodCall(IrType.I32, of, R(made), [new IrNull(type)])))
    ]) { Types = [box] };
  }

  /// <summary>Test design, equivalence: the field of the object itself and of another, blessed, inside-out and, its text, Moose.</summary>
  [TestCase(PerlObjectModel.Blessed)]
  [TestCase(PerlObjectModel.InsideOut)]
  public void AFieldOfAnObject_IsItsSlot(PerlObjectModel model)
    => Assert.That(Run(Boxes(), "print M::f(4), ' '; eval { M::n() }; print $@;", PerlProfile.Default with { ObjectModel = model }), Is.EqualTo("506 NullReference: null object\n"));

  [Test]
  public void AFieldOfAMooseObject_IsTheSlotOfItsAttribute()
    => Assert.That(Emit(Boxes(), PerlProfile.Default with { ObjectModel = PerlObjectModel.Moose }), Does.Contain("\\$self->{'v'}").And.Contain("\\$_o->{'v'}"));

  /// <summary>Test design, error path: only the class sees the hash its field is in.</summary>
  [Test]
  public void AFieldOfAnotherClass_IsRefusedInsideOut() {
    var module = Boxes();
    var type = module.Types.OfType<IrClassType>().Single();
    var made = L("made", IrType.Object(type));
    module = module with { Functions = [.. module.Functions, Function("O", IrType.I32, [made], new IrReturn(Next(new IrFieldLoad(R(made), type.Fields[0]))))] };
    Assert.That(Problems(module), Is.Empty, "blessed");
    Assert.That(Problems(module, PerlProfile.Default with { ObjectModel = PerlObjectModel.InsideOut }).Single(),
      Does.Contain("PLY1751: operation 'reference to a field of another class in the inside-out object model' cannot be emitted as Perl"));
  }

  private static IEnumerable<TestCaseData> ListPlaces() {
    var point = new IrStructType("Point");
    point.Define([new IrField("X", IrType.I32, false)]);
    var (ints, points) = (L("l", IrType.List(IrType.I32)), L("p", IrType.List(IrType.Struct(point))));
    yield return new TestCaseData(ints, new IrCollection(IrCollectionOp.ListGet, IrType.I32, [R(ints), I(0)]), point).SetName("AnElement_OfAList_IsRefused");
    yield return new TestCaseData(points, new IrFieldLoad(new IrCollection(IrCollectionOp.ListGet, IrType.Struct(point), [R(points), I(0)]), point.Fields[0]), point).SetName("AFieldOfAnElement_OfAList_IsRefused");
  }

  /// <summary>Test design, error path: an element a shorter list no longer has would live on behind the reference.</summary>
  [TestCaseSource(nameof(ListPlaces))]
  public void AReferenceIntoAList_IsRefused(IrLocal list, IrExpr place, IrStructType point) {
    var module = Module(Function("F", IrType.I32, [list], new IrReturn(Next(place)))) with { Types = [point] };
    Assert.That(Problems(module).Single(), Does.Contain("PLY1751: operation 'reference to an element of a list' cannot be emitted as Perl"));
  }

  /// <summary>
  /// Test design, equivalence: a field of a struct in an array, and of a struct in a field, is read and written where the struct
  /// lies, and a struct an operand reads whole is copied as a whole (#3227).
  /// </summary>
  [Test]
  public void AFieldOfAStruct_IsReadAndWrittenInPlace() {
    var (inner, outer) = (new IrStructType("Inner"), new IrStructType("Outer"));
    inner.Define([new IrField("X", IrType.I32, false)]);
    outer.Define([new IrField("In", IrType.Struct(inner), false), new IrField("N", IrType.I32, false)]);
    var all = L("all", IrType.Array(IrType.Struct(outer)));
    var copy = L("copy", IrType.Struct(outer));
    IrFieldLoad In(IrExpr at) => new(new IrArrayLoad(R(all), at), outer.Fields[0]);
    IrExpr Hundred(IrExpr high, IrExpr low) => Add(Bin(IrBinaryOp.Multiply, high, I(100)), low);
    var module = Module(Function("F", IrType.I32, [_k],
      new IrDeclare(all, new IrNewArray(all.Type, I(2))),
      new IrFieldStore(In(R(_k)), inner.Fields[0], I(5)),
      new IrFieldStore(new IrArrayLoad(R(all), Add(R(_k), I(0))), outer.Fields[1], I(6)),
      new IrDeclare(copy, new IrArrayLoad(R(all), Add(R(_k), I(0)))),
      new IrExprStmt(Next(new IrFieldLoad(In(R(_k)), inner.Fields[0]))),
      new IrReturn(Hundred(Hundred(new IrFieldLoad(In(R(_k)), inner.Fields[0]), new IrFieldLoad(new IrArrayLoad(R(all), R(_k)), outer.Fields[1])), new IrFieldLoad(R(copy), outer.Fields[1]))))) with { Types = [inner, outer] };
    Assert.That(Run(module, "print M::f(1);"), Is.EqualTo("60606"));
  }

  /// <summary>Test design, boundary: a mask in a variable a call may write is no mask.</summary>
  [Test]
  public void AMaskThatIsPassed_IsNoConstant() {
    var (mask, big) = (L("mask", IrType.BigInt), L("big", IrType.BigInt));
    var b = new IrLocal("x", IrType.BigInt) { Mode = IrLocalMode.Ref };
    var set = Function("Set", false, IrType.Void, [b], new IrRefStore(b, new IrBigConst(System.Numerics.BigInteger.One << 70)));
    string Of(params IrStmt[] between) => Legalized(new IrModule("M", [set, Function("F", IrType.U64, [big],
      [new IrDeclare(mask, new IrBigConst(ulong.MaxValue)), .. between, new IrReturn(new IrConvert(IrType.U64, Bin(IrBinaryOp.And, R(big), R(mask)), IrConversion.Wrap))])]));
    string Returned(string text) => text.Split('\n').Last(line => line.Contains("return ", StringComparison.Ordinal) && line.Contains("$big", StringComparison.Ordinal));
    Assert.That(Returned(Of(new IrExprStmt(new IrCall("Set", IrType.Void, [new IrRef(R(mask))])))), Is.Not.EqualTo(Returned(Of())));
  }

  /// <summary>Test design, boundary: what the range analysis knew of a variable before a call wrote it is not known behind it.</summary>
  [Test]
  public void AVariableACallWrote_KeepsItsWrap() {
    var big = Function("Big", false, IrType.Void, [_x], new IrRefStore(_x, I(int.MaxValue)));
    var module = new IrModule("M", [big, Function("F", IrType.I32, [], new IrDeclare(_i, I(0)), new IrExprStmt(new IrCall("Big", IrType.Void, [new IrRef(R(_i))])), new IrReturn(Add(R(_i), I(1))))]);
    Assert.That(Run(module, "print M::f();"), Is.EqualTo("-2147483648"));
  }

  /// <summary>The outcome of each call in perl, written as <see cref="PrototypeFixture"/> writes it; a warning fails the test.</summary>
  internal static IReadOnlyList<string> Outcomes(IrModule module, IReadOnlyList<PrototypeCall> calls, string profile) {
    var names = PerlEmitter.FunctionNames(module);
    var package = PerlNaming.Package(module.Name);
    var subs = calls.Select(call => $"sub {{ {package}::{names[call.Method]}({string.Join(", ", call.Arguments)}) }}");
    // perl's own word for an array that is undef is the trap of a null array.
    var lines = Run(module, $$"""
      for my $f ({{string.Join(",\n", subs)}}) {
        my $r = eval { $f->() };
        my $e = $@ =~ /^Can't use an undefined value as an ARRAY/ ? 'NullReference' : $@ =~ /^(\w+): / ? $1 : $@;
        print $e ? "trap $e" : defined $r ? $r : 'undef', "\n";
      }
      """, Profile(profile)).TrimEnd('\n').Split('\n');
    Assert.That(lines, Has.Length.EqualTo(calls.Count));
    return [.. calls.Zip(lines, (call, line) => $"{call}: {Shown(module, call, line)}")];
  }

  private static string Shown(IrModule module, PrototypeCall call, string line) => line switch {
    "trap IndexOutOfRange" => PrototypeFixture.Trap(IrTrap.IndexOutOfRange),
    "trap NullReference" => PrototypeFixture.Trap(IrTrap.NullReference),
    _ when module.Functions.Single(function => function.Name == call.Method).ReturnType.IsFloat => PrototypeFixture.Show(double.Parse(line, CultureInfo.InvariantCulture)),
    _ => line
  };

  /// <summary>What a script prints that uses the legalized module; a warning, or an end other than the script's, fails the test.</summary>
  internal static string Run(IrModule module, string script, PerlProfile? profile = null) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    var lowered = PerlEmitter.Legalize(module, () => Polypiler.Cli.PrecomputedImplementations.Module, profile);
    Assert.That(Problems(lowered, profile), Is.Empty);
    var file = PerlEmitter.Emit(lowered, profile)[0];
    var directory = Directory.CreateTempSubdirectory("polypiler-perl-references-").FullName;
    try {
      var path = Path.Combine(directory, file.Path);
      Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      File.WriteAllText(path, file.Content);
      var run = Path.Combine(directory, "run.pl");
      File.WriteAllText(run, $"use strict; use warnings;\nrequire './{file.Path}';\n{script}\n");
      var start = new ProcessStartInfo(PerlTool.Executable) { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
      start.ArgumentList.Add(run);
      using var process = Process.Start(start)!;
      var error = process.StandardError.ReadToEndAsync();
      var output = process.StandardOutput.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
      process.WaitForExit();
      Assert.That((process.ExitCode, error.Result), Is.EqualTo((0, "")), file.Content);
      return output;
    } finally {
      Directory.Delete(directory, true);
    }
  }

}
