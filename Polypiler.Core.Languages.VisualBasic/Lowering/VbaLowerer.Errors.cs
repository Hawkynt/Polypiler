using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// The <c>Err</c> object beyond its number (#1592): <c>Err.Description</c>, and <c>Err.Raise</c> of any
/// number with a source and a description. A module that reads the description keeps it in a global
/// that every handler sets to the text of the error it caught; a module that raises a number the IR
/// has no exception class of, or raises one with a description, throws the IR's base exception and
/// keeps the number in a global that the handler of every other error reads.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>The global that holds <c>Err.Description</c>, in a module that reads it.</summary>
  private IrGlobal? _errDescription;

  /// <summary>The global that holds the number of the error <c>Err.Raise</c> threw as the base exception, 0 when none is on its way, in a module that raises one.</summary>
  private IrGlobal? _errRaised;

  /// <summary>The texts Visual Basic gives the errors the IR's exception classes stand for.</summary>
  private static string Description(long number) => number switch {
    5 => "Invalid procedure call or argument",
    6 => "Overflow",
    9 => "Subscript out of range",
    11 => "Division by zero",
    13 => "Type mismatch",
    53 => "File not found",
    54 => "Bad file mode",
    58 => "File already exists",
    62 => "Input past end of file",
    70 => "Permission denied",
    76 => "Path not found",
    91 => "Object variable or With block variable not set",
    94 => "Invalid use of Null",
    457 => "This key is already associated with an element of this collection",
    32811 => "Element not found",
    _ => "Application-defined or object-defined error"
  };

  /// <summary>The globals of the <c>Err</c> object the module uses.</summary>
  private IEnumerable<IrGlobal> ErrGlobals() {
    if (this._err is { } number)
      yield return number;
    if (this._errDescription is { } description)
      yield return description;
    if (this._errRaised is { } raised)
      yield return raised;
  }

  /// <summary>Makes the globals of the description and of a raised number where the module reads the one or raises the other.</summary>
  private void PrepareErr(IEnumerable<VbaDeclaration> declarations) {
    var statements = declarations.OfType<VbaProcedure>().Concat(declarations.OfType<VbaClassDeclaration>().SelectMany(type => type.Members)).SelectMany(procedure => All(procedure.Body)).ToList();
    if (statements.SelectMany(Roots).SelectMany(Expressions).Any(IsErrDescription))
      this._errDescription = new IrGlobal("ErrDescription", IrType.String, new IrStrConst(""));
    this.PrepareStdIn(statements.SelectMany(Roots).SelectMany(Expressions));
    // The errors of objects, VBScript's 94 of a For loop's Null bound and 62 of a read past the end of standard input are raised as the base exception too.
    if (statements.OfType<VbaCallStatement>().Any(IsRaisedAsBase) || declarations.OfType<VbaClassDeclaration>().Any() || this.Script && statements.OfType<VbaFor>().Any() || this._stdIn is not null)
      this._errRaised = new IrGlobal("ErrRaised", IrType.I32, new IrConst(IrType.I32, 0));
    this.PreparePrint(statements);
  }

  private static bool IsErr(VbaExpr expression) => expression is VbaName { Name: var name } && string.Equals(name, "Err", StringComparison.OrdinalIgnoreCase);

  /// <summary>Whether an expression is the <c>Err</c> object itself: the bare name, where no variable of the module has it.</summary>
  private bool IsErrObject(VbaExpr expression) => IsErr(expression) && this.Lookup("Err") is null && !this._localConstants.ContainsKey("Err") && !this._constants.ContainsKey("Err");

  /// <summary>
  /// Refuses the <c>Err</c> object where it is passed as an object: as an argument of a procedure or a
  /// member, or the value of a <c>Set</c> (#1935). The translation keeps <c>Err</c> as its number, which
  /// is what a value, an operator and a built-in function read; a callee could ask the object for a member.
  /// </summary>
  private void RefuseErrObject(IReadOnlyList<VbaExpr> expressions, int line) {
    if (expressions.Any(this.IsErrObject))
      throw this.Unsupported(line, "the Err object passed as an object, to a procedure, to a member or by Set, where the translation keeps its number");
  }

  private static bool IsErrDescription(VbaExpr expression) => expression is VbaMember { Name: var member } access && IsErr(access.Target) && string.Equals(member, "Description", StringComparison.OrdinalIgnoreCase);

  /// <summary>Whether a call is an <c>Err.Raise</c> that throws the base exception: of a number that is no constant of an exception class, or with a source or a description.</summary>
  private static bool IsRaisedAsBase(VbaCallStatement call)
    => call.Target is VbaMember { Name: var method } access && IsErr(access.Target) && string.Equals(method, "Raise", StringComparison.OrdinalIgnoreCase)
      && (call.Arguments.Count != 1 || call.Arguments[0] is not VbaInteger { Value: var number } || ClassOf(number) is null);

  /// <summary>Every statement of a body, those of its blocks included.</summary>
  private static IEnumerable<VbaStatement> All(IEnumerable<VbaStatement> body)
    => body.SelectMany(statement => All(Blocks(statement).SelectMany(block => block)).Prepend(statement));

  /// <summary>The expressions a statement holds itself, not those of its blocks.</summary>
  private static IEnumerable<VbaExpr> Roots(VbaStatement statement) => statement switch {
    VbaAssign assign => [assign.Target, assign.Value],
    VbaSet set => [set.Target, set.Value],
    VbaCallStatement call => [call.Target, .. call.Arguments],
    VbaIf conditional => conditional.Branches.Select(branch => branch.Condition),
    VbaSelect select => [select.Value, .. select.Cases.SelectMany(section => section.Clauses).SelectMany(clause => clause.Upper is { } upper ? [clause.Value, upper] : new[] { clause.Value })],
    VbaFor loop => loop.Step is { } step ? [loop.Start, loop.End, step] : [loop.Start, loop.End],
    VbaForEach each => [each.Collection],
    VbaDo { Condition: { } condition } => [condition],
    VbaError error => [error.Number],
    VbaLocalConst constant => [constant.Value],
    VbaDim dim => dim.Variables.SelectMany(variable => variable.Bounds).SelectMany(Bounds),
    VbaReDim redim => redim.Items.SelectMany(item => item.Bounds.SelectMany(Bounds).Prepend(item.Target)),
    VbaErase erase => erase.Targets,
    _ => []
  };

  private static IEnumerable<VbaExpr> Bounds(VbaBound bound) => bound.Lower is { } lower ? [lower, bound.Upper] : [bound.Upper];

  /// <summary>An expression and every expression in it.</summary>
  private static IEnumerable<VbaExpr> Expressions(VbaExpr expression) => (expression switch {
    VbaMember member => Expressions(member.Target),
    VbaCall call => Expressions(call.Target).Concat(call.Arguments.SelectMany(Expressions)),
    VbaUnary unary => Expressions(unary.Operand),
    VbaBinary binary => Expressions(binary.Left).Concat(Expressions(binary.Right)),
    VbaParenthesized parenthesized => Expressions(parenthesized.Inner),
    _ => []
  }).Prepend(expression);

  /// <summary><c>Err.Number</c> set, and in a module that reads it <c>Err.Description</c> to the number's text, or empty for 0.</summary>
  private IrStmt SetErr(int number) {
    var set = new IrGlobalAssign(this.Err, new IrConst(IrType.I32, number));
    return this._errDescription is { } description
      ? new IrBlock([set, new IrGlobalAssign(description, new IrStrConst(number == 0 ? "" : Description(number)))])
      : set;
  }

  /// <summary>
  /// What a handler does for an error of a class: <c>Err.Number</c> and the description set from it; for
  /// the base exception, in a module that raises one, from the number <c>Err.Raise</c> left, which it
  /// takes back.
  /// </summary>
  private IrStmt Caught(IrClassType type, int number) {
    if (this._errRaised is not { } raised || !ReferenceEquals(type, IrExceptionClass.Exception))
      return this.SetErr(number);

    return new IrIf(new IrBinary(IrBinaryOp.NotEqual, new IrGlobalRef(raised), new IrConst(IrType.I32, 0)),
      new IrBlock([new IrGlobalAssign(this.Err, new IrGlobalRef(raised)), new IrGlobalAssign(raised, new IrConst(IrType.I32, 0))]),
      new IrBlock([this.SetErr(number)]));
  }

  /// <summary>
  /// <c>Err.Raise number, source, description</c> that throws the base exception: the number kept for
  /// the handler, the description set - the one given, else the number's text - and the source,
  /// which nothing reads, evaluated.
  /// </summary>
  private IEnumerable<IrStmt> RaiseAsBase(VbaCallStatement call) {
    if (call.Arguments.Count is 0 or > 3)
      throw this.Unresolved(call.Line, $"Err.Raise takes 1 to 3 arguments, not {call.Arguments.Count}");

    var statements = new List<IrStmt>();
    var saved = this._pending;
    this._pending = statements;
    try {
      var number = this.Coerce(this.Expression(call.Arguments[0]), VbaType.Long, call.Line);
      var kept = this.Temporary(IrType.I32, number);
      if (call.Arguments.Count >= 2 && this.Expression(call.Arguments[1]) is { Expr: var source } && !Pure(source))
        statements.Add(new IrExprStmt(source));
      IrExpr text = call.Arguments.Count == 3
        ? this.Text(this.Expression(call.Arguments[2]), call.Line)
        : new IrStrConst(call.Arguments[0] is VbaInteger { Value: var literal } ? Description(literal) : Description(0));
      var description = this.Temporary(IrType.String, text);
      if (this._errDescription is { } global)
        statements.Add(new IrGlobalAssign(global, new IrLocalRef(description)));
      statements.Add(new IrGlobalAssign(this._errRaised!, new IrLocalRef(kept)));
      statements.Add(new IrThrow(new IrNew(IrType.Object(IrExceptionClass.Exception), IrExceptionClass.Constructor(IrExceptionClass.Exception, 1), [new IrLocalRef(description)])));
      return statements;
    } finally {
      this._pending = saved;
    }
  }

}
