using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Interprocedural;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Recognize;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The part of O0006 the C++ backend runs over the functions of the program (#3510), converted from the one of Go (#3282): one that is a single operator on
/// integers - <c>function Add32(a, b) { return (a + b) &gt;&gt;&gt; 0; }</c>, what a language without the operator needs - is
/// that operator where it is called. Its body is read through to the value it returns; the arguments take the place of the
/// parameters where that keeps their order and evaluates each as often as before.
/// </summary>
internal sealed class CppOperatorCalls {

  /// <summary>The value a function returns, made of its parameters.</summary>
  /// <param name="Parameters">The parameters.</param>
  /// <param name="Value">The value.</param>
  /// <param name="Reads">The parameters the value reads, in the order it does.</param>
  private sealed record Operator(IReadOnlyList<IrLocal> Parameters, IrExpr Value, IReadOnlyList<IrLocal> Reads);

  private readonly Dictionary<string, IrFunction> _functions;

  /// <summary>What was found out of each function; <see langword="null"/> of one that is no operator, and of one being read.</summary>
  private readonly Dictionary<string, Operator?> _operators = new(StringComparer.Ordinal);

  /// <summary>The globals whose initializers changed, by the ones they replace.</summary>
  private readonly Dictionary<IrGlobal, IrGlobal> _globals = new(ReferenceEqualityComparer.Instance);

  /// <summary>Whether a class names globals as its static fields: a new global would not be the one it names.</summary>
  private readonly bool _hasStaticFields;

  private readonly bool _ofAnySize;

  private CppOperatorCalls(IrModule module, bool ofAnySize) {
    this._ofAnySize = ofAnySize;
    this._hasStaticFields = module.Types.OfType<IrClassType>().Any(type => type.StaticFields.Count > 0);
    // The code of a library is O0006's, which keeps its notices.
    var library = module.Implementations.Select(pair => pair.Function).ToHashSet(StringComparer.Ordinal);
    this._functions = module.Functions.Where(function => !library.Contains(function.Name) && IsCandidate(function, ofAnySize)).ToDictionary(function => function.Name, StringComparer.Ordinal);
  }

  /// <summary>The module with the calls of such functions written as their operators.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) => Run(module, false);

  /// <summary>The module with the calls of functions of <c>bigint</c> written as their operators, <c>AndN(a, b)</c> as <c>a &amp; b</c>: a mask shows what it cuts only where both stand in one expression (#3626).</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule RunOfAnySize(IrModule module) => Run(module, true);

  private static IrModule Run(IrModule module, bool ofAnySize) {
    ArgumentNullException.ThrowIfNull(module);
    var calls = new CppOperatorCalls(module, ofAnySize);
    if (calls._functions.Count == 0)
      return module;

    // In their order: a global whose initializer changes is a new one, which what reads it has to name.
    var globals = module.Globals.Select(calls.Global).ToList();
    var functions = module.Functions.Select(function => {
      var body = calls.Block(function.Body);
      return ReferenceEquals(body, function.Body) ? function : function with { Body = body };
    }).ToList();
    return Same(functions, module.Functions) && Same(globals, module.Globals) ? module : WithoutEmptied(module, module with { Functions = functions, Globals = globals });
  }

  /// <summary>
  /// The module without the functions a pass took the last call of and the globals it took the last read of: g++ reports one
  /// that is left, and O0381 may be off. What nothing reached before stays with what it names, as a test does whose module
  /// this is, and so does a global whose first value does something.
  /// </summary>
  /// <param name="before">The module in front of the pass.</param>
  /// <param name="after">The module behind it.</param>
  public static IrModule WithoutEmptied(IrModule before, IrModule after) {
    var reached = ModuleReachability.Compute(before, options: new() { AllGlobalsLive = false });
    var functions = before.Functions.Where(function => !reached.LiveFunctions.Contains(function)).Select(function => function.Name);
    var read = reached.LiveGlobals.Select(global => global.Name).ToHashSet(StringComparer.Ordinal);
    var globals = after.Globals.Where(global => !read.Contains(global.Name)).Select(global => global.Name);
    var kept = ModuleReachability.Compute(after, functions, new() { AllGlobalsLive = false, GlobalRoots = globals.ToHashSet(StringComparer.Ordinal) });
    return kept.LiveFunctions.Count == after.Functions.Count && kept.LiveGlobals.Count == after.Globals.Count
      ? after
      : after with { Functions = [.. after.Functions.Where(kept.LiveFunctions.Contains)], Globals = [.. after.Globals.Where(kept.LiveGlobals.Contains)] };
  }

  private static bool IsCandidate(IrFunction function, bool ofAnySize)
    => function.Parameters.Count > 0 && (ofAnySize ? function.ReturnType.IsBigInt || function.ReturnType.Kind == IrTypeKind.F64 : function.ReturnType.IsInteger)
      && function.Parameters.All(parameter => (parameter.Type.IsInteger || ofAnySize && parameter.Type.IsBigInt) && !parameter.IsReference);

  private static bool Same<T>(IReadOnlyList<T?> left, IReadOnlyList<T> right) where T : class
    => left.Zip(right).All(pair => ReferenceEquals(pair.First, pair.Second));

  private IrGlobal Global(IrGlobal global) {
    if (this._hasStaticFields || global.Initializer is null || this.Expression(global.Initializer) is var written && ReferenceEquals(written, global.Initializer))
      return global;

    return this._globals[global] = global with { Initializer = written };
  }

  private IrBlock Block(IrBlock block) {
    var statements = block.Statements.Select(this.Statement).ToList();
    return Same(statements, block.Statements) ? block : new IrBlock([.. statements.OfType<IrStmt>()]);
  }

  /// <summary>A statement with its calls written as operators; <see langword="null"/> where that leaves nothing to do.</summary>
  private IrStmt? Statement(IrStmt statement) {
    if (statement is IrBlock inner)
      return this.Block(inner);

    if (statement is IrGlobalAssign assignment && this._globals.TryGetValue(assignment.Global, out var global))
      statement = assignment with { Global = global };

    var expressions = IrTree.Expressions(statement);
    // A call whose result nobody wants stays a statement.
    var written = (statement is IrExprStmt ? expressions.Select(this.Inside) : expressions.Select(this.Expression)).ToList();
    var blocks = IrTree.Blocks(statement);
    var bodies = blocks.Select(this.Block).ToList();
    if (Same(written, expressions) && Same(bodies, blocks))
      return statement;

    // x = ToUint32(x) of a number of 32 bits says nothing. A place whose index may trap keeps the call.
    var rebuilt = IrTree.With(statement, written, bodies);
    if (!StoresItself(rebuilt))
      return rebuilt;

    return rebuilt is IrGlobalAssign || IrPurity.IsPure(written[^1]) ? null : IrTree.With(statement, [.. written.SkipLast(1), this.Inside(expressions[^1])], bodies);
  }

  private static bool StoresItself(IrStmt statement) => statement switch {
    IrAssign assignment => assignment.Value is IrLocalRef read && read.Local == assignment.Local,
    IrGlobalAssign assignment => assignment.Value is IrGlobalRef read && ReferenceEquals(read.Global, assignment.Global),
    IrFieldStore store => store.Value is IrFieldLoad read && ReferenceEquals(read.Field, store.Field) && IrShape.Same(read.Target, store.Target),
    IrStore store => store.Value is IrArrayLoad read && IrShape.Same(read.Array, store.Array) && IrShape.Same(read.Index, store.Index),
    _ => false
  };

  /// <summary>An expression with the calls in it, and itself where it is one, written as operators.</summary>
  private IrExpr Expression(IrExpr expression) {
    expression = this.Inside(expression);
    return expression is IrCall call ? this.Written(call) ?? call : expression;
  }

  /// <summary>An expression with the calls in its operands and bodies written as operators.</summary>
  private IrExpr Inside(IrExpr expression) {
    if (expression is IrGlobalRef read)
      return this._globals.TryGetValue(read.Global, out var global) ? read with { Global = global } : read;

    if (expression is IrLambda lambda) {
      var body = this.Block(lambda.Body);
      return ReferenceEquals(body, lambda.Body) ? lambda : lambda with { Body = body };
    }

    var operands = IrTree.Operands(expression);
    var written = operands.Select(this.Expression).ToList();
    if (!Same(written, operands))
      expression = IrTree.With(expression, written);

    return expression is IrBlockValue value && this.Block(value.Body) is var statements && !ReferenceEquals(statements, value.Body)
      ? value with { Body = statements }
      : expression;
  }

  /// <summary>What a call computes, as an operator on its arguments; <see langword="null"/> where it has to stay a call.</summary>
  private IrExpr? Written(IrCall call) {
    if (this.Of(call.Function) is not { } found)
      return null;

    var arguments = found.Parameters.Zip(call.Arguments).ToDictionary(pair => pair.First, pair => pair.Second);
    if (arguments.Any(pair => pair.Value is not (IrLocalRef or IrConst) && found.Reads.Count(read => read == pair.Key) > 1))
      return null;

    // What traps or has an effect runs once and in its order; a constant runs nothing.
    if (!arguments.Values.All(IrPurity.IsPure) && !found.Reads.Where(read => arguments[read] is not IrConst).SequenceEqual(found.Parameters.Where(parameter => arguments[parameter] is not IrConst)))
      return null;

    var value = this.Value(found.Value, arguments);
    // An argument keeps the place it came from, an operator takes that of the call.
    return value is null || arguments.Values.Any(argument => ReferenceEquals(argument, value)) ? value : IrOrigins.Replace(value, call);
  }

  private Operator? Of(string name) {
    if (this._operators.TryGetValue(name, out var known) || !this._functions.TryGetValue(name, out var function))
      return known;

    // A function that calls itself meets this while it is read.
    this._operators[name] = null;
    return this._operators[name] = this.Returned(function) is { } value ? new(function.Parameters, value, [.. Reads(value)]) : null;
  }

  /// <summary>The value a function returns in terms of its parameters; <see langword="null"/> where it is more than one operator.</summary>
  private IrExpr? Returned(IrFunction function) {
    var held = function.Parameters.ToDictionary(parameter => parameter, IrExpr (parameter) => new IrLocalRef(parameter));
    foreach (var statement in function.Body.Statements) {
      var (local, written) = statement switch {
        IrDeclare declaration => (declaration.Local, declaration.Initializer),
        IrAssign assignment => (assignment.Local, assignment.Value),
        IrReturn returned => (null, returned.Value),
        _ => ((IrLocal?)null, null)
      };
      if (written is null || this.Value(written, held) is not { } value || Operators(value) > 1)
        return null;
      if (local is null)
        return value;

      held[local] = value;
    }

    return null;
  }

  /// <summary>An expression with every variable replaced by what it holds, operators of constants computed; <see langword="null"/> where it is made of anything else.</summary>
  private IrExpr? Value(IrExpr expression, Dictionary<IrLocal, IrExpr> held) {
    // The count of a shift of a bigint goes through a wider type, which holds it: BigInt(n) of a number of 32 bits.
    if (Widened(expression) is { } count)
      return this.Value(count, held);

    switch (expression) {
      case IrConst { Type.IsInteger: true }:
      case IrBigConst:
        return expression;
      case IrConstRef { Type.IsInteger: true } when this._ofAnySize:
        return expression;
      case IrLocalRef read:
        return held.GetValueOrDefault(read.Local);
      // Number(x) of a bigint.
      case IrConvert { Contract: IrConversion.Wrap, Type.Kind: IrTypeKind.F64 } when this._ofAnySize:
      case IrCall:
      case IrConvert { Contract: IrConversion.Wrap, Type: { IsInteger: true } or { IsBigInt: true } }:
      case IrUnary { Op: IrUnaryOp.Negate or IrUnaryOp.BitNot }:
      case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor }:
      case IrBinary { Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical }:
      case IrIntrinsic { Op: IrIntrinsicOp.RotateLeft or IrIntrinsicOp.RotateRight }:
        break;
      default:
        return null;
    }

    var operands = new List<IrExpr>();
    foreach (var operand in IrTree.Operands(expression))
      if (this.Value(operand, held) is { } value)
        operands.Add(value);
      else
        return null;

    var written = IrTree.With(expression, operands);
    return written is IrCall call ? this.Written(call) : O0001ConstantFolding.Fold(written) ?? written;
  }

  /// <summary>The number of at most 32 bits a count goes back to that was converted to a wider type; <see langword="null"/> for anything else.</summary>
  private static IrExpr? Widened(IrExpr expression)
    => expression is IrConvert { Type.Kind: IrTypeKind.I32, Contract: IrConversion.Trap, Operand: IrConvert { Type: { IsLong: true } or { IsBigInt: true }, Operand: { Type.Kind: IrTypeKind.I32 } count } } ? count : null;

  /// <summary>The operators of a value, the conversions and what a count is reduced by not counted.</summary>
  private static int Operators(IrExpr value) => value switch {
    IrConst or IrLocalRef => 0,
    IrConvert conversion => Operators(conversion.Operand),
    IrBinary { Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical } shift => 1 + Operators(shift.Left) + Operators(Count(shift.Right)),
    IrIntrinsic { Arguments: [var rotated, var count] } => 1 + Operators(rotated) + Operators(Count(count)),
    _ => 1 + IrTree.Operands(value).Sum(Operators)
  };

  /// <summary>A count without its mask, its sign and its conversions.</summary>
  private static IrExpr Count(IrExpr count) => count switch {
    IrConvert conversion => Count(conversion.Operand),
    IrUnary { Op: IrUnaryOp.Negate } negated => Count(negated.Operand),
    IrBinary { Op: IrBinaryOp.And, Right: IrConst } masked => Count(masked.Left),
    _ => count
  };

  private static IEnumerable<IrLocal> Reads(IrExpr value) => value is IrLocalRef read ? [read.Local] : IrTree.Operands(value).SelectMany(Reads);

}
