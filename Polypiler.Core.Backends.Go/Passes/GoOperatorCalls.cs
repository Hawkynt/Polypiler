using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize.Passes;
using Polypiler.Core.Recognize;

namespace Polypiler.Core.Backends.Go.Passes;

/// <summary>
/// The part of O0006 the Go backend runs over the functions of the program (#3282): one that is a single operator on
/// integers - <c>function Add32(a, b) { return (a + b) &gt;&gt;&gt; 0; }</c>, what a language without the operator needs - is
/// that operator where it is called. Its body is read through to the value it returns; the arguments take the place of the
/// parameters where that keeps their order and evaluates each as often as before. So is a method of numbers of any size that
/// is called on the receiver of the method around it, which is never <see langword="null"/> (#3982).
/// </summary>
public sealed class GoOperatorCalls {

  /// <summary>The value a function returns, made of its parameters.</summary>
  /// <param name="Parameters">The parameters.</param>
  /// <param name="Value">The value.</param>
  /// <param name="Reads">The parameters the value reads, in the order it does.</param>
  private sealed record Operator(IReadOnlyList<IrLocal> Parameters, IrExpr Value, IReadOnlyList<IrLocal> Reads);

  private readonly Dictionary<string, IrFunction> _functions;

  /// <summary>All functions of the module, by name.</summary>
  private readonly Dictionary<string, IrFunction> _all;

  /// <summary>What was found out of each function; <see langword="null"/> of one that is no operator, and of one being read.</summary>
  private readonly Dictionary<string, Operator?> _operators = new(StringComparer.Ordinal);

  /// <summary>The globals whose initializers changed, by the ones they replace.</summary>
  private readonly Dictionary<IrGlobal, IrGlobal> _globals = new(ReferenceEqualityComparer.Instance);

  /// <summary>Whether a class names globals as its static fields: a new global would not be the one it names.</summary>
  private readonly bool _hasStaticFields;

  /// <summary>Whether the functions looked for compute integers of any size.</summary>
  private readonly bool _ofAnySize;

  /// <summary>Whether calls of methods are written as operators: those of any size and the copies made of them, not those of integers.</summary>
  private readonly bool _ofMethods;

  /// <summary>The functions whose first parameter is the object a method or a constructor works on.</summary>
  private readonly HashSet<string> _receiving;

  /// <summary>The object the function being rewritten works on; <see langword="null"/> in one that has none.</summary>
  private IrLocal? _receiver;

  /// <param name="module">The module.</param>
  /// <param name="ofAnySize">Whether the functions looked for compute integers of any size.</param>
  /// <param name="copies">The functions that are looked for alone, copies of methods; <see langword="null"/> for the functions and, of any size, the exported methods.</param>
  /// <param name="receiving">Functions that work on an object besides those of the classes.</param>
  private GoOperatorCalls(IrModule module, bool ofAnySize, IReadOnlySet<string>? copies, IEnumerable<string> receiving) {
    this._ofAnySize = ofAnySize;
    this._ofMethods = ofAnySize || copies is not null;
    var classes = module.Types.OfType<IrClassType>().ToList();
    this._receiving = classes.SelectMany(type => type.Methods.Where(method => !method.IsStatic).Select(method => method.Function).Concat(type.Constructors.Select(constructor => constructor.Function))).Concat(receiving).ToHashSet(StringComparer.Ordinal);
    this._all = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    this._hasStaticFields = module.Types.OfType<IrClassType>().Any(type => type.StaticFields.Count > 0);
    // The code of a library is O0006's, which keeps its notices.
    var library = module.Implementations.Select(pair => pair.Function).ToHashSet(StringComparer.Ordinal);
    // One that is not exported would be left without a call.
    var left = !ofAnySize ? [] : classes.SelectMany(type => type.Methods).Where(method => !GoEmitter.IsExported(method.Name, method.Visibility)).Select(method => method.Function).ToHashSet(StringComparer.Ordinal);
    this._functions = module.Functions.Where(function => copies?.Contains(function.Name) ?? !(library.Contains(function.Name) || left.Contains(function.Name))).Where(this.IsCandidate).ToDictionary(function => function.Name, StringComparer.Ordinal);
  }

  /// <summary>The module with the calls of such functions written as their operators.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) => Run(module, false, null);

  /// <summary>The module with the calls of functions of <c>bigint</c> written as their operators, <c>andN(a, b)</c> as <c>a &amp; b</c>: a mask shows what it cuts only where both stand in one expression (#3924).</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule RunOfAnySize(IrModule module) => Run(module, true, null);

  /// <summary>The module with the calls of some methods of integers written as their operators (#3982).</summary>
  /// <param name="module">The module, whose classes need not have the methods yet.</param>
  /// <param name="copies">The functions of the methods.</param>
  /// <param name="receiving">Those of them that work on an object.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  internal static IrModule RunOf(IrModule module, IReadOnlySet<string> copies, IEnumerable<string> receiving) => Run(module, false, copies, receiving);

  private static IrModule Run(IrModule module, bool ofAnySize, IReadOnlySet<string>? copies, IEnumerable<string>? receiving = null) {
    ArgumentNullException.ThrowIfNull(module);
    var calls = new GoOperatorCalls(module, ofAnySize, copies, receiving ?? []);
    if (calls._functions.Count == 0)
      return module;

    // In their order: a global whose initializer changes is a new one, which what reads it has to name.
    var globals = module.Globals.Select(calls.Global).ToList();
    var functions = module.Functions.Select(function => {
      calls._receiver = calls.ReceiverOf(function);
      var body = calls.Block(function.Body);
      return ReferenceEquals(body, function.Body) ? function : function with { Body = body };
    }).ToList();
    return Same(functions, module.Functions) && Same(globals, module.Globals) ? module : module with { Functions = functions, Globals = globals };
  }

  private bool IsCandidate(IrFunction function)
    => this.Own(function) is { Count: > 0 } own && (this._ofAnySize ? function.ReturnType.IsBigInt : function.ReturnType.IsInteger)
      && own.All(parameter => (parameter.Type.IsInteger || (this._ofAnySize && parameter.Type.IsBigInt)) && !parameter.IsReference);

  /// <summary>The parameters of a function without the object it works on.</summary>
  private IReadOnlyList<IrLocal> Own(IrFunction function) => this._receiving.Contains(function.Name) ? [.. function.Parameters.Skip(1)] : function.Parameters;

  private IrLocal? ReceiverOf(IrFunction function) => this._receiving.Contains(function.Name) ? function.Parameters[0] : null;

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

    // x = ToUint32(x) of a number of 32 bits: go vet reports a place assigned to itself. One whose index may trap keeps the call.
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
    return this.Written(expression, this._receiver) ?? expression;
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

  /// <summary>What a call computes, as an operator on its arguments; <see langword="null"/> where it has to stay a call, and for any other expression.</summary>
  /// <param name="call">The expression.</param>
  /// <param name="receiver">The object the function around it works on, which a method may be called on without a check.</param>
  private IrExpr? Written(IrExpr call, IrLocal? receiver) {
    var (name, given) = call switch {
      IrCall direct => (direct.Function, direct.Arguments),
      IrMethodCall method when this.IsOwn(method, receiver) => (method.Method.Function, method.Arguments),
      _ => (null, [])
    };
    if (name is null || this.Of(name) is not { } found)
      return null;

    var arguments = found.Parameters.Zip(given).ToDictionary(pair => pair.First, pair => pair.Second);
    if (arguments.Any(pair => pair.Value is not (IrLocalRef or IrConst or IrBigConst) && found.Reads.Count(read => read == pair.Key) > 1))
      return null;

    // What traps or has an effect runs once and in its order; a constant runs nothing.
    if (!arguments.Values.All(IrPurity.IsPure) && !found.Reads.Where(read => arguments[read] is not (IrConst or IrBigConst)).SequenceEqual(found.Parameters.Where(parameter => arguments[parameter] is not (IrConst or IrBigConst))))
      return null;

    var value = this.Value(found.Value, arguments, null);
    // An argument keeps the place it came from, an operator takes that of the call.
    return value is null || arguments.Values.Any(argument => ReferenceEquals(argument, value)) ? value : IrOrigins.Replace(value, call);
  }

  /// <summary>Whether a call runs the method it names, on no object or on the one the function around it works on.</summary>
  private bool IsOwn(IrMethodCall call, IrLocal? receiver)
    => this._ofMethods && call.Kind == IrMethodCallKind.Direct && (call.Target is null || (call.Target is IrLocalRef { Local: var target } && target == receiver));

  private Operator? Of(string name) {
    if (this._operators.TryGetValue(name, out var known) || !this._functions.TryGetValue(name, out var function))
      return known;

    // A function that calls itself meets this while it is read.
    this._operators[name] = null;
    return this._operators[name] = this.Returned(function) is { } value ? new(this.Own(function), value, [.. Reads(value)]) : null;
  }

  /// <summary>The value a function returns in terms of its parameters; <see langword="null"/> where it is more than one operator.</summary>
  private IrExpr? Returned(IrFunction function) {
    var held = this.Own(function).ToDictionary(parameter => parameter, IrExpr (parameter) => new IrLocalRef(parameter));
    var receiver = this.ReceiverOf(function);
    foreach (var statement in function.Body.Statements) {
      var (local, written) = statement switch {
        IrDeclare declaration => (declaration.Local, declaration.Initializer),
        IrAssign assignment => (assignment.Local, assignment.Value),
        IrReturn returned => (null, returned.Value),
        _ => ((IrLocal?)null, null)
      };
      if (written is null || this.Value(written, held, receiver) is not { } value || Operators(value) > 1)
        return null;
      if (local is null)
        return value;

      held[local] = value;
    }

    return null;
  }

  /// <summary>An expression with every variable replaced by what it holds, operators of constants computed; <see langword="null"/> where it is made of anything else.</summary>
  /// <param name="expression">The expression.</param>
  /// <param name="held">What the variables hold.</param>
  /// <param name="receiver">The object the function it stands in works on.</param>
  private IrExpr? Value(IrExpr expression, Dictionary<IrLocal, IrExpr> held, IrLocal? receiver) {
    switch (expression) {
      case IrConst { Type.IsInteger: true }:
      case IrBigConst:
        return expression;
      case IrConstRef { Type.IsInteger: true } when this._ofAnySize:
        return expression;
      case IrLocalRef read:
        return held.GetValueOrDefault(read.Local);
      // The count of a shift, a number that went through a BigInt or a `number`: its conversions always fit.
      case IrBinary { Type.IsBigInt: true, Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight } shift when shift.Right is IrConvert && GoBigWords.Unconverted(shift.Right, this._all) is var count && !ReferenceEquals(count, shift.Right):
        return this.Value(shift with { Right = count }, held, receiver);
      case IrMethodCall method when this.IsOwn(method, receiver):
        // What is left of it is the operator, without the object.
        return method.Arguments.Select(argument => this.Value(argument, held, receiver)).ToList() is var given && given.Contains(null) ? null
          : this.Written(method with { Arguments = [.. given.OfType<IrExpr>()] }, receiver);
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
      if (this.Value(operand, held, receiver) is { } value)
        operands.Add(value);
      else
        return null;

    var written = IrTree.With(expression, operands);
    return written is IrCall call ? this.Written(call, null) : O0001ConstantFolding.Fold(written) ?? written;
  }

  /// <summary>The operators of a value, the conversions and what a count is reduced by not counted.</summary>
  private static int Operators(IrExpr value) => value switch {
    IrConst or IrBigConst or IrConstRef or IrLocalRef => 0,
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
