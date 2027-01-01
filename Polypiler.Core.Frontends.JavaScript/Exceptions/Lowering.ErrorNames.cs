using System.Collections.Generic;
using System.Linq;
using Acornima.Ast;
using Polypiler.Core.Frontends.JavaScript.Inference;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.JavaScript;

/// <summary>
/// The name of an error that no store names (#4717): the <c>name</c> of the prototype of node's class (ECMA-262 §20.5.3.3,
/// §20.5.6.3.3), found by type tests of the classes of the IR's library that stand for it. An error of node's whose class the
/// IR has no counterpart of is thrown as an <c>Error</c>, so the name is refused in a file that may throw one.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>
  /// The names node has other than <c>Error</c>, each with the library classes that stand for it. An index or an argument out of
  /// its range is node's <c>RangeError</c>; the value of an absent one and a failed cast are what node throws a <c>TypeError</c>
  /// for; the one text a JavaScript source fails to parse is that of <c>BigInt(s)</c>, a <c>SyntaxError</c>.
  /// </summary>
  private static readonly IReadOnlyList<(string Name, IReadOnlyList<IrClassType> Classes)> _nativeNames = [
    ("RangeError", [IrExceptionClass.ArithmeticException, IrExceptionClass.IndexOutOfRangeException, IrExceptionClass.ArgumentOutOfRangeException]),
    ("TypeError", [IrExceptionClass.NullReferenceException, IrExceptionClass.InvalidOperationException, IrExceptionClass.InvalidCastException]),
    ("SyntaxError", [IrExceptionClass.FormatException])
  ];

  /// <summary>The first place that reads the name of an error that may be of any class, or <see langword="null"/>.</summary>
  private Node? _nativeNameRead;

  /// <summary>The first error of node's the file may throw that the IR has no class for, or <see langword="null"/>.</summary>
  private string? _noCounterpart;

  /// <summary>Whether a class is <c>Error</c> itself, an object of which may be of every native class.</summary>
  private static bool IsAnyError(ClassModel owner) => owner.IsLibrary && owner.Base is null;

  /// <summary>Records an error the file may throw as an <c>Error</c> where node throws one of another name.</summary>
  private void NoCounterpart(string error) => this._noCounterpart ??= error;

  /// <summary>
  /// The name of node's class an error is of, by type tests. <paramref name="first"/> is the object where it is read first,
  /// <paramref name="again"/> where it is read again.
  /// </summary>
  private IrExpr NativeName(IrExpr first, IrExpr again, Node node) {
    this._nativeNameRead ??= node;
    IrExpr name = new IrStrConst("Error");
    foreach (var (native, classes) in _nativeNames.Reverse())
      name = new IrConditional(AnyOf(native == _nativeNames[0].Name ? first : again, again, classes), new IrStrConst(native), name);

    return name;
  }

  /// <summary>Whether an error is of one of some classes.</summary>
  private static IrExpr AnyOf(IrExpr first, IrExpr again, IEnumerable<IrClassType> classes)
    => classes.Select((type, index) => (IrExpr)new IrTypeTest(index == 0 ? first : again, IrType.Object(type))).Aggregate((left, right) => new IrBinary(IrBinaryOp.LogicalOr, left, right));

  /// <summary>Refuses the name of an error in a file that may throw an error of node's the IR has no class for.</summary>
  public void CheckNames(List<Diagnostic> diagnostics) {
    if (this._nativeNameRead is { } read && this._noCounterpart is { } error)
      diagnostics.Add(types.Diagnose(read, JavaScriptFrontend.UnsupportedDescriptor, $"'the name of an error that may be {error}' is not supported yet"));
  }

  /// <summary>
  /// A module whose names of caught errors test only the classes something in it can throw; the module itself where it names none.
  /// An error that came from elsewhere, a parameter's, keeps every test.
  /// </summary>
  public IrModule SettleNames(IrModule module) {
    if (this._nativeNameRead is null)
      return module;

    var thrown = new HashSet<IrClassType>(ReferenceEqualityComparer.Instance);
    foreach (var body in module.Functions.Select(function => function.Body))
      foreach (var node in IrTree.Nodes(body).Concat<object>(Statements(body)))
        thrown.UnionWith(Thrown(node));

    return module with { Functions = [.. module.Functions.Select(function => Settled(function.Body, thrown, new HashSet<IrLocal>()) is var body && ReferenceEquals(body, function.Body) ? function : function with { Body = body })] };
  }

  private static IrBlock Settled(IrBlock block, IReadOnlySet<IrClassType> thrown, IReadOnlySet<IrLocal> caught) {
    var statements = block.Statements.Select(statement => Settled(statement, thrown, caught)).ToList();
    return statements.SequenceEqual(block.Statements, ReferenceEqualityComparer.Instance) ? block : new IrBlock(statements);
  }

  private static IrStmt Settled(IrStmt statement, IReadOnlySet<IrClassType> thrown, IReadOnlySet<IrLocal> caught) {
    if (statement is IrBlock block)
      return Settled(block, thrown, caught);

    var within = statement is IrTry attempt ? caught.Concat(attempt.Catches.Select(clause => clause.Local).OfType<IrLocal>()).ToHashSet() : caught;
    var (expressions, blocks) = (IrTree.Expressions(statement), IrTree.Blocks(statement));
    List<IrExpr> settled = [.. expressions.Select(expression => Settled(expression, thrown, caught))];
    List<IrBlock> inner = [.. blocks.Select(nested => Settled(nested, thrown, within))];
    return settled.SequenceEqual(expressions, ReferenceEqualityComparer.Instance) && inner.SequenceEqual(blocks, ReferenceEqualityComparer.Instance) ? statement : IrTree.With(statement, settled, inner);
  }

  private static IrExpr Settled(IrExpr expression, IReadOnlySet<IrClassType> thrown, IReadOnlySet<IrLocal> caught) {
    if (Choice(expression) is var (local, native, rest) && caught.Contains(local)) {
      var others = Settled(rest, thrown, caught);
      List<IrClassType> kept = [.. _nativeNames.First(entry => entry.Name == native).Classes.Where(type => thrown.Any(made => made.DerivesFrom(type)))];
      var error = new IrLocalRef(local);
      return kept.Count == 0 ? others : new IrConditional(AnyOf(error, error, kept), new IrStrConst(native), others);
    }

    var operands = IrTree.Operands(expression);
    List<IrExpr> settled = [.. operands.Select(operand => Settled(operand, thrown, caught))];
    return settled.SequenceEqual(operands, ReferenceEqualityComparer.Instance) ? expression : IrTree.With(expression, settled);
  }

  /// <summary>The variable a choice of <see cref="NativeName"/> tests, the name it gives and what it gives otherwise; <see langword="null"/> for any other expression.</summary>
  private static (IrLocal Local, string Name, IrExpr Otherwise)? Choice(IrExpr expression) {
    if (expression is not IrConditional { Condition: var condition, WhenTrue: IrStrConst { Value: var name }, WhenFalse: var otherwise }
        || _nativeNames.FirstOrDefault(entry => entry.Name == name).Classes is not { } classes)
      return null;

    List<IrExpr> tests = [.. IrTree.Nodes(condition).Where(node => node is not (IrBinary { Op: IrBinaryOp.LogicalOr } or IrLocalRef))];
    return tests.Count == classes.Count && tests[0] is IrTypeTest { Value: IrLocalRef { Local: var local } }
      && classes.Zip(tests).All(pair => pair.Second is IrTypeTest { Value: IrLocalRef tested, Target.ClassType: var type } && tested.Local == local && type == pair.First) ? (local, name, otherwise) : null;
  }

  /// <summary>The statements of a block and of the blocks in it.</summary>
  private static IEnumerable<IrStmt> Statements(IrBlock block) => block.Statements.SelectMany(statement => IrTree.Blocks(statement).SelectMany(Statements).Prepend(statement));

  /// <summary>The library classes an expression or a statement itself may throw an error of: every one that may be, where its kind does not tell.</summary>
  private static IEnumerable<IrClassType> Thrown(object node) => node switch {
    IrNew { Type.ClassType: { } made } => made.Lineage,
    IrUnwrap { IsTested: false } => [IrExceptionClass.InvalidOperationException],
    IrCast or IrVariantValue { IsTested: false } or IrUnionValue { IsTested: false } => [IrExceptionClass.InvalidCastException],
    IrFieldLoad or IrFieldStore or IrMethodCall or IrForEachCollection or IrForEachSequence => [IrExceptionClass.NullReferenceException],
    IrBinary { Op: var op, Type: var type } => type.IsBigInt || type.IsInteger && op is IrBinaryOp.Divide or IrBinaryOp.Remainder || IrOperators.Traps(op) ? [IrExceptionClass.ArithmeticException] : [],
    IrUnary { Type: var type } => type.IsBigInt || type.IsInteger ? [IrExceptionClass.ArithmeticException] : [],
    IrConst or IrStrConst or IrBigConst or IrNull or IrNone or IrLocalRef or IrBind or IrTypeTest or IrIsNull or IrConditional or IrCall or IrThrowExpression or IrUnwrap => [],
    IrIntrinsic { Op: IrIntrinsicOp.StrConcat or IrIntrinsicOp.StrLength or IrIntrinsicOp.FormatEcma or IrIntrinsicOp.FormatBoolEcma } => [],
    // A function a caller hands in throws what it does.
    IrInvoke => _nativeNames.SelectMany(native => native.Classes),
    IrExpr or IrStore => [IrExceptionClass.ArithmeticException, IrExceptionClass.IndexOutOfRangeException, IrExceptionClass.ArgumentOutOfRangeException, IrExceptionClass.NullReferenceException],
    _ => []
  };

}
