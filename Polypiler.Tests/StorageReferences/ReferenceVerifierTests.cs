using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using static Polypiler.Tests.StorageReferences.ReferenceModules;

namespace Polypiler.Tests.StorageReferences;

/// <summary>
/// The verifier's rules for references (#1997, ADR 0013 decision 2), each a check of a node and its
/// scope: a reference is never a value, never rebound, never outlives its storage, is bound to a place of
/// its type, and an <c>in</c> reference is never written; an <c>out</c> parameter is written before it is
/// read and on every path that returns.
/// </summary>
[TestFixture]
public sealed class ReferenceVerifierTests {

  private static readonly IrLocal _a = new("a", IrType.I32);

  private static IReadOnlyList<string> Problems(IrModule module) => [.. IrVerifier.Verify(module).Select(diagnostic => diagnostic.Message)];

  private static void Refused(IrModule module, string message)
    => Assert.That(Problems(module), Has.Some.Contains(message));

  private static IrModule WithMain(IReadOnlyList<IrLocal> locals, params IrStmt[] statements)
    => Module(Entry("F", locals, [.. statements, new IrReturn(I32(0))]));

  /// <summary>The helpers verify as they are.</summary>
  [Test]
  public void TheHelpers_Verify() => Assert.That(Problems(WithMain([_a], new IrDeclare(_a, I32(0)), Call("Inc", Ref(_a)))), Is.Empty);

  /// <summary>Test design: error, a reference used as a value, anywhere but as an argument for a reference or a binding.</summary>
  [Test]
  public void AReferenceAsAValue_IsRefused() {
    Refused(Module(Entry("F", [_a], new IrDeclare(_a, I32(0)), new IrReturn(Ref(_a)))), IrVerifier.ReferenceValue);
    Refused(WithMain([_a], new IrDeclare(_a, Ref(new IrGlobalRef(new IrGlobal("g", IrType.I32, null))))), IrVerifier.ReferenceValue);
    var take = new IrFunction("Take", false, IrType.Void, [new IrLocal("v", IrType.I32)], [], new IrBlock([new IrReturn(null)]));
    Refused(Module(take, Entry("F", [_a], new IrDeclare(_a, I32(0)), Call("Take", Ref(_a)), new IrReturn(I32(0)))), IrVerifier.ReferenceValue);
  }

  /// <summary>Test design: error, an argument for a <c>ref</c> or <c>out</c> parameter that is no reference.</summary>
  [Test]
  public void AValueForARefParameter_IsRefused()
    => Refused(WithMain([_a], new IrDeclare(_a, I32(0)), Call("Inc", new IrLocalRef(_a))), "the argument for 'x' of 'Inc', which is passed by reference, is no reference");

  /// <summary>Test design: error, a reference read or assigned as a variable, and a variable read through as a reference.</summary>
  [Test]
  public void AReferenceUsedAsAVariable_IsRefused() {
    var x = Reference("x", IrLocalMode.Ref);
    Refused(new IrModule("M", [new IrFunction("G", false, IrType.I32, [x], [], new IrBlock([new IrReturn(new IrLocalRef(x))]))]), "the reference 'x' is read as a variable");
    Refused(new IrModule("M", [new IrFunction("G", false, IrType.Void, [x], [], new IrBlock([new IrAssign(x, I32(1)), new IrReturn(null)]))]), "the reference 'x' is assigned");
    var plain = new IrLocal("p", IrType.I32);
    Refused(new IrModule("M", [new IrFunction("G", false, IrType.I32, [plain], [], new IrBlock([new IrReturn(new IrRefLoad(plain))]))]), "'p' is read or written through as a reference, which it is not");
  }

  /// <summary>Test design: error, a write through <c>in</c>, directly or by passing it on to be written; reading and passing it on to <c>in</c> verify.</summary>
  [Test]
  public void AWriteThroughIn_IsRefused() {
    var x = Reference("x", IrLocalMode.In);
    Refused(new IrModule("M", [new IrFunction("G", false, IrType.Void, [x], [], new IrBlock([new IrRefStore(x, I32(1)), new IrReturn(null)]))]), "the read-only reference 'x' is written");
    Refused(Module(new IrFunction("G", false, IrType.Void, [x], [], new IrBlock([Call("Inc", Forward(x)), new IrReturn(null)]))), "the read-only reference 'x' is passed on to be written");
    var y = Reference("y", IrLocalMode.Ref);
    var read = new IrFunction("G", false, IrType.I32, [x, y], [], new IrBlock([new IrReturn(new IrCall("Look", IrType.I32, [Forward(x), Forward(y)]))]));
    Assert.That(Problems(Module(read)), Is.Empty);
  }

  /// <summary>Test design: error, a reference local without the place it names, one declared out, and one bound to no place.</summary>
  [Test]
  public void AReferenceLocal_IsBoundToAPlaceAtItsDeclaration() {
    var r = Reference("r", IrLocalMode.Ref);
    Refused(WithMain([r], new IrDeclare(r, I32(1))), "the reference local 'r' is declared without the place it names");
    Refused(WithMain([r], new IrDeclare(r, null)), "the reference local 'r' is declared without the place it names");
    var o = Reference("o", IrLocalMode.Out);
    Refused(WithMain([_a, o], new IrDeclare(_a, I32(0)), new IrDeclare(o, Ref(_a))), "the local 'o' is declared out, which only a parameter is");
    Refused(WithMain([r], new IrDeclare(r, Ref(I32(1)))), "the reference local 'r' is bound to a IrConst, which is no place");
    Refused(WithMain([r], new IrDeclare(r, new IrRef(new IrArrayLoad(new IrConstRef(new IrModuleConst("T", IrType.Array(IrType.I32), [1])), I32(0))))), "which is no place");
    var view = new IrLocal("v", IrType.ReadOnlySpan(IrType.I32));
    Refused(WithMain([view, r], new IrDeclare(view, new IrIntrinsic(IrIntrinsicOp.ViewOf, view.Type, [new IrNewArray(IrType.Array(IrType.I32), I32(1))])),
      new IrDeclare(r, Ref(new IrArrayLoad(new IrLocalRef(view), I32(0))))), "the reference local 'r' is bound to a IrArrayLoad, which is no place");
  }

  /// <summary>Test design: error, a place of another type and a read-only field bound to be written; a read-only one bound <c>in</c> verifies.</summary>
  [Test]
  public void ThePlace_IsOfTheReferencesTypeAndWritable() {
    var wide = new IrLocal("w", IrType.I64);
    Refused(WithMain([wide], new IrDeclare(wide, new IrConst(IrType.I64, 0)), Call("Inc", Ref(wide))), "the argument for 'x' of 'Inc' of the type i32 is bound to a place of the type i64");
    var field = new IrField("n", IrType.I32, true);
    var point = new IrStructType("P", [field]);
    var s = new IrLocal("s", IrType.Struct(point));
    IrStmt[] Make() => [new IrDeclare(s, new IrStructNew(IrType.Struct(point), [I32(1)]))];
    Refused(WithMain([s], [.. Make(), Call("Inc", Ref(new IrFieldLoad(new IrLocalRef(s), field)))]) with { Types = [point] }, "the read-only field 'n' is passed by reference");
    var r = Reference("r", IrLocalMode.In);
    Assert.That(Problems(WithMain([s, r], [.. Make(), new IrDeclare(r, Ref(new IrFieldLoad(new IrLocalRef(s), field)))]) with { Types = [point] }), Is.Empty);
    var array = new IrGlobal("t", IrType.Array(IrType.I32), null);
    var whole = Reference("whole", IrLocalMode.Ref, IrType.Array(IrType.I32));
    Refused(WithMain([whole], new IrDeclare(whole, Ref(new IrGlobalRef(array)))) with { Globals = [array] }, "the array global 't' is passed by reference");
  }

  /// <summary>Test design: error, a place outside the scope that declares it, and a list element bound with operands of the wrong types.</summary>
  [Test]
  public void ThePlace_IsInScope() {
    var inner = new IrLocal("inner", IrType.I32);
    Refused(WithMain([inner], new IrBlock([new IrDeclare(inner, I32(0))]), Call("Inc", Ref(inner))), "'inner' is used outside the scope that declares it");
    var r = Reference("r", IrLocalMode.Ref);
    var list = new IrLocal("list", IrType.List(IrType.I32));
    Refused(WithMain([list, r], new IrDeclare(list, new IrCollection(IrCollectionOp.ListNew, IrType.List(IrType.I32), [])),
      new IrDeclare(r, Ref(new IrCollection(IrCollectionOp.ListGet, IrType.I32, [new IrLocalRef(list)])))), "an element of a list is bound with the wrong operands");
  }

  /// <summary>Test design: error, a reference captured by a lambda, and a lambda that takes a parameter by reference.</summary>
  [Test]
  public void ALambda_HoldsNoReference() {
    var x = Reference("x", IrLocalMode.Ref);
    var function = IrType.Function(new IrFunctionType([], IrType.I32));
    var captures = new IrLambda(function, [x], [], [], new IrBlock([new IrReturn(new IrRefLoad(x))]));
    Refused(new IrModule("M", [new IrFunction("G", false, IrType.Void, [x], [], new IrBlock([new IrExprStmt(captures), new IrReturn(null)]))]), "the lambda captures the reference 'x'");
    var y = Reference("y", IrLocalMode.Ref);
    var takes = new IrLambda(IrType.Function(new IrFunctionType([IrType.I32], IrType.Void)), [], [y], [], new IrBlock([new IrReturn(null)]));
    Refused(new IrModule("M", [new IrFunction("G", false, IrType.Void, [], [], new IrBlock([new IrExprStmt(takes), new IrReturn(null)]))]), "parameter 'y' of a lambda is passed by reference");
  }

  /// <summary>Test design: error, a function that takes a reference used as a value.</summary>
  [Test]
  public void AFunctionTakingAReference_IsNoValue() {
    var value = new IrFunctionRef(IrType.Function(new IrFunctionType([IrType.I32], IrType.Void)), "Inc");
    Refused(Module(new IrFunction("G", false, IrType.Void, [], [], new IrBlock([new IrExprStmt(value), new IrReturn(null)]))), "the function 'Inc', which takes a parameter by reference, is used as a value");
  }

  /// <summary>Test design: error, an iterator function and an async function that hold a reference.</summary>
  [Test]
  public void AnIteratorOrAsyncFunction_HoldsNoReference() {
    var x = Reference("x", IrLocalMode.Ref);
    var iterator = new IrFunction("Each", false, IrType.Sequence(IrType.I32, false), [x], [], new IrBlock([new IrYield(new IrRefLoad(x))]));
    Refused(new IrModule("M", [iterator]), "an iterator or async function holds a reference");
  }

  /// <summary>Test design: error, a method that takes a parameter by reference.</summary>
  [Test]
  public void AMethod_TakesNoReference() {
    var (holder, _, constructor) = ReferenceSemanticsTests.Holder();
    var self = constructor.Parameters[0];
    var x = Reference("x", IrLocalMode.Ref);
    var method = new IrMethod("Add", "H.Add", false);
    var widened = new IrClassType("W");
    widened.Define([]);
    var widenedConstructor = new IrConstructor("W.ctor");
    widened.DefineMembers([widenedConstructor], [method], [], []);
    var widenedSelf = new IrLocal("this", IrType.Object(widened));
    var module = new IrModule("M", [
      new IrFunction("W.ctor", false, IrType.Void, [widenedSelf], [], new IrBlock([new IrReturn(null)])),
      new IrFunction("H.Add", false, IrType.Void, [widenedSelf, x], [], new IrBlock([new IrReturn(null)]))
    ]) { Types = [widened] };
    Refused(module, "a method or a constructor takes a parameter by reference");
    Assert.That(self.Mode, Is.EqualTo(IrLocalMode.Value));
    Assert.That(holder.Fields, Has.Count.EqualTo(1));
  }

  private static IrFunction Out(params IrStmt[] statements) {
    var h = Reference("h", IrLocalMode.Out);
    var c = new IrLocal("c", IrType.Bool);
    return new("O", false, IrType.Void, [c, h], [], new IrBlock([.. statements]));
  }

  private static IrLocal H(IrFunction function) => function.Parameters[1];

  private static IrModule OutModule(IrFunction function) => Module(function);

  /// <summary>Test design: error, an <c>out</c> parameter not written on every path that returns, or read before it is written; boundary cases that verify.</summary>
  [Test]
  public void AnOutParameter_IsWrittenBeforeItIsReadAndOnEveryPath() {
    var h = Reference("h", IrLocalMode.Out);
    var c = new IrLocal("c", IrType.Bool);
    IrFunction Of(params IrStmt[] statements) => new("O", false, IrType.Void, [c, h], [], new IrBlock([.. statements]));
    IrStmt Write() => new IrRefStore(h, I32(1));
    IrExpr Condition() => new IrLocalRef(c);
    const string NotWritten = "the out parameter 'h' is not written on every path that returns";
    const string ReadBefore = "the out parameter 'h' is read before it is written";

    Refused(Module(Of(new IrReturn(null))), NotWritten);
    Refused(Module(Of()), NotWritten);
    Refused(Module(Of(new IrIf(Condition(), new IrBlock([Write()]), null), new IrReturn(null))), NotWritten);
    Refused(Module(Of(new IrWhile(Condition(), new IrBlock([Write()])), new IrReturn(null))), NotWritten);
    Refused(Module(Of(new IrRefStore(h, Add(new IrRefLoad(h), I32(1))), new IrReturn(null))), ReadBefore);
    Refused(Module(Of(Call("Inc", Forward(h)), new IrReturn(null))), ReadBefore);
    Refused(Module(Of(new IrExprStmt(new IrConditional(Condition(), new IrRefLoad(h), I32(0))), Write(), new IrReturn(null))), ReadBefore);
    // A switch without a default may run no section; one section that breaks before it writes leaves it unwritten.
    Refused(Module(Of(new IrSwitch(I32(1), [new IrSwitchSection([1], false, new IrBlock([Write(), new IrBreak()]))]), new IrReturn(null))), NotWritten);
    Refused(Module(Of(new IrSwitch(I32(1), [
      new IrSwitchSection([1], false, new IrBlock([new IrBreak()])),
      new IrSwitchSection([], true, new IrBlock([Write(), new IrBreak()]))
    ]), new IrReturn(null))), NotWritten);
    // A catch may run before the body wrote anything.
    Refused(Module(Of(new IrTry(new IrBlock([Write()]), [new IrCatch(IrExceptionClass.Exception, null, null, new IrBlock([]))], null), new IrReturn(null))), NotWritten);

    var verified = new[] {
      Of(Write(), new IrReturn(null)),
      Of(Write()),
      Of(new IrIf(Condition(), new IrBlock([Write()]), new IrBlock([Write()])), new IrReturn(null)),
      Of(new IrIf(Condition(), new IrBlock([new IrThrow(new IrNew(IrType.Object(IrExceptionClass.Exception), IrExceptionClass.Exception.Constructors[0], []))]), null), Write()),
      Of(Write(), new IrRefStore(h, Add(new IrRefLoad(h), I32(1)))),
      Of(new IrExprStmt(new IrCall("Half", IrType.Bool, [I32(4), Forward(h)]))),
      Of(new IrSwitch(I32(1), [
        new IrSwitchSection([1], false, new IrBlock([Write(), new IrBreak()])),
        new IrSwitchSection([], true, new IrBlock([Write()]))
      ])),
      Of(new IrTry(new IrBlock([]), [], new IrBlock([Write()]))),
      Of(new IrTry(new IrBlock([Write()]), [new IrCatch(IrExceptionClass.Exception, null, null, new IrBlock([new IrRethrow()]))], null)),
      Of(new IrBlock([Write()]), new IrDoWhile(new IrBlock([new IrBreak()]), Condition()), new IrFor(Condition(), new IrBlock([new IrContinue()]), new IrBlock([])))
    };
    foreach (var function in verified)
      Assert.That(Problems(Module(function)), Is.Empty, string.Join("; ", function.Body.Statements.Select(statement => statement.GetType().Name)));
  }

  /// <summary>Test design: boundary, the paths the definite assignment of an <c>out</c> parameter meets at a filter, a finally, a using, dead code and calls it cannot resolve.</summary>
  [Test]
  public void AnOutParameter_IsFollowedThroughEveryStatement() {
    var h = Reference("h", IrLocalMode.Out);
    var c = new IrLocal("c", IrType.Bool);
    var resource = new IrLocal("res", IrType.String);
    IrFunction Of(params IrStmt[] statements) => new("O", false, IrType.Void, [c, h], [resource], new IrBlock([.. statements]));
    IrStmt Write() => new IrRefStore(h, I32(1));
    IrStmt Throw() => new IrThrow(new IrNew(IrType.Object(IrExceptionClass.Exception), IrExceptionClass.Exception.Constructors[0], []));
    IrStmt Using(params IrStmt[] body) => new IrUsing(resource, new IrNull(IrType.String), new IrMethod("Dispose", "Dispose", false), new IrBlock([.. body]));
    IReadOnlyList<string> Out(IrFunction function) => [.. Problems(Module(function)).Where(problem => problem.Contains("out parameter")).Select(problem => problem[(problem.IndexOf("': ", System.StringComparison.Ordinal) + 3)..])];
    const string NotWritten = "the out parameter 'h' is not written on every path that returns";
    const string ReadBefore = "the out parameter 'h' is read before it is written";

    // A filter runs before the body of its catch and may run before the body of the try wrote anything.
    var filter = new IrCatch(IrExceptionClass.Exception, null, new IrBinary(IrBinaryOp.Equal, new IrRefLoad(h), I32(1)), new IrBlock([]));
    Assert.That(Out(Of(new IrTry(new IrBlock([Write()]), [filter], null), Write())), Is.EqualTo(new[] { ReadBefore }));
    Assert.That(Out(Of(Write(), new IrTry(new IrBlock([]), [filter], null))), Is.Empty);

    // A finally that throws ends every path; a body that returns leaves none to the finally's end.
    Assert.That(Out(Of(new IrTry(new IrBlock([]), [], new IrBlock([Throw()])))), Is.Empty);
    Assert.That(Out(Of(new IrTry(new IrBlock([Write(), new IrReturn(null)]), [], new IrBlock([])))), Is.Empty);
    Assert.That(Out(Of(new IrTry(new IrBlock([new IrReturn(null)]), [], new IrBlock([Write()])))), Is.EqualTo(new[] { NotWritten }));

    // The body of a using is a path of its own.
    Assert.That(Out(Of(Using(Write()))), Is.Empty);
    Assert.That(Out(Of(Using(new IrReturn(null)), Write())), Is.EqualTo(new[] { NotWritten }));

    // A read through another reference, and a lambda, which holds none.
    var x = Reference("x", IrLocalMode.Ref);
    Assert.That(Out(new IrFunction("O", false, IrType.Void, [x, h], [], new IrBlock([new IrRefStore(h, new IrRefLoad(x))]))), Is.Empty);
    var lambda = new IrLambda(IrType.Function(IrType.I32), [], [], [], new IrBlock([new IrReturn(I32(0))]));
    Assert.That(Out(Of(new IrExprStmt(new IrInvoke(IrType.I32, lambda, [])), Write())), Is.Empty);

    // Code after a return runs on no path.
    Assert.That(Out(Of(Write(), new IrReturn(null), new IrRefStore(h, new IrRefLoad(h)))), Is.Empty);

    // An argument for no parameter of the callee, or of a callee the module lacks, is read.
    Assert.That(Out(Of(Call("Missing", Forward(h)), Write())), Is.EqualTo(new[] { ReadBefore }));
    Assert.That(Out(Of(new IrExprStmt(new IrCall("Half", IrType.Bool, [I32(4), Forward(h), Forward(h)])))), Is.EqualTo(new[] { ReadBefore }));
  }

  /// <summary>Test design: error, the receiver of a method or an array global passed <c>ref</c>; boundary, either passed <c>in</c>.</summary>
  [Test]
  public void TheReceiverAndAnArrayGlobal_ArePassedInOnly() {
    var (holder, _, constructor) = ReferenceSemanticsTests.Holder();
    var objectType = IrType.Object(holder);
    var self = constructor.Parameters[0];
    var keep = new IrFunction("Keep", false, IrType.Void, [Reference("x", IrLocalMode.Ref, objectType)], [], new IrBlock([new IrReturn(null)]));
    var peek = new IrFunction("Peek", false, IrType.Void, [Reference("x", IrLocalMode.In, objectType)], [], new IrBlock([new IrReturn(null)]));
    IrModule Constructed(string callee) => new IrModule("M", [keep, peek,
      constructor with { Body = new IrBlock([Call(callee, Ref(new IrLocalRef(self))), new IrReturn(null)]) }]) { Types = [holder] };
    Refused(Constructed("Keep"), "the receiver of a method is passed by reference");
    Assert.That(Problems(Constructed("Peek")), Is.Empty);

    var arrays = IrType.Array(IrType.I32);
    var global = new IrGlobal("table", arrays, new IrNewArray(arrays, I32(2)));
    var swap = new IrFunction("Swap", false, IrType.Void, [Reference("x", IrLocalMode.Ref, arrays)], [], new IrBlock([new IrReturn(null)]));
    var look = new IrFunction("LookAt", false, IrType.Void, [Reference("x", IrLocalMode.In, arrays)], [], new IrBlock([new IrReturn(null)]));
    IrModule Passing(string callee) => new IrModule("M", [swap, look, Entry("F", [], Call(callee, Ref(new IrGlobalRef(global))), new IrReturn(I32(0)))]) { Globals = [global] };
    Refused(Passing("Swap"), "the array global 'table' is passed by reference");
    Assert.That(Problems(Passing("LookAt")), Is.Empty);
  }

}
