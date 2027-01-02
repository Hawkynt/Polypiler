using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// New arrays that are filled as they are made (#4443), a part of O0011. The frontends write <c>new Array(n).fill(v)</c> as a call
/// of a function that fills its parameter and gives it back. The zeros the array is made with are never read there: it is made
/// with the value, for which C++ has a constructor, and where that is zero it is the new array itself. A statement that makes an
/// array and the next one, which fills all of it, are the same in two steps (#4710): <c>a = new int[n]; Array.Fill(a, -1)</c>,
/// and so is a loop that writes a value to each element (#4847, <see cref="CppFilledLoops"/>).
/// </summary>
internal sealed class CppFills : CppMapper {

  /// <summary>What each function that fills its first parameter fills it with: a constant or its second parameter.</summary>
  private readonly Dictionary<string, IrExpr> _filling;

  private readonly HashSet<string> _names;

  /// <summary>The functions of the filled arrays: one for each, as C++ writes none of them, so that each has a result of its own form.</summary>
  private readonly List<IrFunction> _made = [];

  /// <summary>The functions that test whether a float is a whole number.</summary>
  private readonly HashSet<string> _tests;

  /// <summary>The calls of the private functions nothing but a call names.</summary>
  private readonly Dictionary<string, List<IrCall>> _calls;

  /// <summary>The loops of the function that is rebuilt.</summary>
  private CppFilledLoops? _loops;

  /// <summary>The counters of its loops that are fills now.</summary>
  private readonly HashSet<IrLocal> _counters = [];

  private bool _isChanged;

  private CppFills(IrModule module, Dictionary<string, IrExpr> filling) {
    (this._filling, this._names, this._tests) = (filling, module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal), module.Functions.Where(CppFilledLoops.IsTestOfWhole).Select(function => function.Name).ToHashSet(StringComparer.Ordinal));
    var called = CppJoins.OnlyCalled(module, static function => !function.IsPublic);
    this._calls = CallsOf(module).Where(call => called.Contains(call.Function)).GroupBy(call => call.Function, StringComparer.Ordinal).ToDictionary(calls => calls.Key, calls => calls.ToList(), StringComparer.Ordinal);
  }

  private static IEnumerable<IrCall> CallsOf(IrModule module)
    => module.Functions.Select(function => function.Body).SelectMany(IrTree.Nodes).Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes)).OfType<IrCall>();

  /// <summary>The module with its new arrays made with the value they are filled with.</summary>
  /// <param name="module">The legalized module.</param>
  /// <returns>The module rebuilt, or itself where it has none.</returns>
  public static IrModule Run(IrModule module) {
    var filling = module.Functions.Select(function => (function.Name, Value: ValueOf(function))).Where(fill => fill.Value is not null).ToDictionary(fill => fill.Name, fill => fill.Value!, StringComparer.Ordinal);
    var fills = new CppFills(module, filling);
    // A function that is such a constructor itself stays one.
    var functions = module.Functions.Select(function => PartsOf(function) is null ? fills.Function(function) : function).ToList();
    return fills._isChanged ? CppOperatorCalls.WithoutEmptied(module, module with { Functions = [.. functions, .. fills._made] }) : module;
  }

  /// <summary>The functions that make an array of one value, which the writer has a constructor for: nothing but a call names them.</summary>
  /// <param name="module">The module as it is written.</param>
  public static HashSet<string> Written(IrModule module) {
    var found = CppJoins.OnlyCalled(module, function => PartsOf(function) is not null);
    if (found.Count == 0)
      return found;

    // The passes in between write a constant every call gives into the function: only then is an argument not read.
    var functions = module.Functions.Where(function => found.Contains(function.Name)).ToDictionary(function => function.Name, StringComparer.Ordinal);
    foreach (var call in CallsOf(module))
      if (functions.TryGetValue(call.Function, out var called) && PartsOf(called) is var (length, value) && (IsLost(length, call.Arguments[0]) || IsLost(value, call.Arguments[1])))
        found.Remove(call.Function);
    return found;
  }

  private static bool IsLost(IrExpr part, IrExpr given) => part is IrConst && given is not IrConst;

  /// <summary>The length and the value a call of such a function makes an array of.</summary>
  /// <param name="function">The function.</param>
  /// <param name="call">The call.</param>
  public static (IrExpr Length, IrExpr Value) Given(IrFunction function, IrCall call) {
    var (length, value) = PartsOf(function)!.Value;
    return (length is IrConst ? length : call.Arguments[0], value is IrConst ? value : call.Arguments[1]);
  }

  private IrFunction Function(IrFunction function) {
    this._loops = CppFilledLoops.Of(function, this._tests, this._calls.GetValueOrDefault(function.Name));
    this._counters.Clear();
    var body = this.Block(function.Body);
    // Another loop may have a counter of the same name.
    if (this._counters.Count > 0)
      this._counters.ExceptWith(CppFilledLoops.Named([body]).Keys);
    return function with { Body = body, Locals = this._counters.Count == 0 ? function.Locals : [.. function.Locals.Where(local => !this._counters.Contains(local))] };
  }

  protected override IrBlock Block(IrBlock block) {
    var statements = new List<IrStmt>();
    foreach (var statement in base.Block(block).Statements) {
      var next = this.Looped(statements, statement) ?? statement;
      if (statements.Count == 0 || this.Joined(statements[^1], next) is not { } made)
        statements.Add(next);
      else
        (statements[^1], this._isChanged) = (made, true);
    }

    return new(statements) { Origins = block.Origins };
  }

  /// <summary>
  /// Takes a loop that writes each element of the array or the list made in front of it, and its counter: the fill of an array stands for it,
  /// and a list, which the IR has no fill of and which is never in the frame, is made with the value; <see langword="null"/> for any other statement.
  /// </summary>
  private IrStmt? Looped(List<IrStmt> statements, IrStmt statement) {
    // The counter is declared in front of the loop, or the two are a block.
    var start = statements.Count - (statement is IrBlock ? 0 : 1);
    if (start < 1 || MadeOf(statements[start - 1]) is not var (place, zeros) || this._loops!.FillOf([.. statements.Skip(start), statement], place, zeros) is not var (value, counter))
      return null;

    var made = statements[start - 1];
    statements.RemoveRange(place.Type.IsArray ? start : start - 1, statements.Count - (place.Type.IsArray ? start : start - 1));
    this._counters.Add(counter);
    this._isChanged = true;
    return place.Type.IsArray ? new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, [place, value])) { Origins = statement.Origins }
      : value is IrConst { Value: 0 } ? made
      : IrTree.With(made, [.. IrTree.Expressions(made).Select(part => part is IrCollection list && ReferenceEquals(list.Arguments[0], zeros) ? list with { Arguments = [this.Filled(zeros, value)] } : part)], []);
  }

  /// <summary>The variable or the field a statement gives a new array, itself or as the elements of a list, and the array.</summary>
  private static (IrExpr Place, IrNewArray Zeros)? MadeOf(IrStmt statement) => statement switch {
    IrDeclare { Local: var local, Initializer: { } value } when ZerosOf(value) is { } zeros => (new IrLocalRef(local), zeros),
    IrAssign { Local: var local, Value: var value } when ZerosOf(value) is { } zeros => (new IrLocalRef(local), zeros),
    IrFieldStore { Target: IrLocalRef target, Field: var field, Value: var value } when ZerosOf(value) is { } zeros => (new IrFieldLoad(target, field), zeros),
    _ => null
  };

  private static IrNewArray? ZerosOf(IrExpr made) => made is IrCollection { Op: IrCollectionOp.ListFromArray, Arguments: [IrNewArray elements] } ? elements : made as IrNewArray;

  /// <summary>
  /// The statement that makes an array with the value the next one fills all of it with; <see langword="null"/> for any other two, and
  /// for another value than zero in a variable whose array is small enough for the frame of its function, where a <c>std::array</c> asks for no memory at all.
  /// </summary>
  private IrStmt? Joined(IrStmt statement, IrStmt next) {
    if (MadeOf(statement) is not var (place, zeros) || !place.Type.IsArray || !zeros.Type.Element!.IsNumeric && zeros.Type.Element != IrType.Bool || next is not IrExprStmt { Expression: IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ViewFill, Arguments: [var range, var value] } }
        || (value is not IrConst { Value: 0 } && place is IrLocalRef && CppFrameArrays.IsSmall(zeros)) || !IsWhole(range, place, zeros.Length) || !IrPurity.IsPure(value) || IrTree.Nodes(value).OfType<IrExpr>().Any(node => CppCompound.IsSame(node, place)))
      return null;

    var filled = value is IrConst { Value: 0 } ? (IrExpr)zeros : this.Filled(zeros, value);
    return IrTree.With(statement, [.. IrTree.Expressions(statement).Select(part => ReferenceEquals(part, zeros) ? filled : part)], []);
  }

  /// <summary>Whether a range is all of a new array: the array, a view of it, or one from 0 on with the length the array was made with.</summary>
  private static bool IsWhole(IrExpr range, IrExpr place, IrExpr length) => range switch {
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var viewed] } => CppCompound.IsSame(viewed, place),
    IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var viewed, IrConst { Value: 0 }, var count] } => CppCompound.IsSame(viewed, place)
      && (count is IrArrayLength { Array: var measured } ? CppCompound.IsSame(measured, place) : count is IrConst or IrLocalRef && CppCompound.IsSame(count, length)),
    _ => CppCompound.IsSame(range, place)
  };

  protected override IrExpr Value(IrExpr expression) {
    var inside = this.Inside(expression);
    if (inside is not IrCall { Function: var name, Arguments: [var made, var given] } || !this._filling.TryGetValue(name, out var filled) || made is not IrNewArray zeros)
      return inside;

    // The value is computed behind the allocation: it may be computed in front of it where nobody can tell.
    if (!IrPurity.IsPure(given))
      return inside;

    this._isChanged = true;
    var value = filled is IrConst ? filled : given;
    // The bits: -0.0 is no zero.
    if (value is IrConst { Value: 0 })
      return made;

    return this.Filled(zeros, value) with { Origins = expression.Origins };
  }

  /// <summary>The value a function fills all of its first parameter with before it gives it back; <see langword="null"/> for any other function.</summary>
  private static IrExpr? ValueOf(IrFunction function)
    => function is { IsPublic: false, IsAsync: false, Parameters: [{ IsReference: false } array, { IsReference: false } value], Body.Statements: [IrExprStmt { Expression: var fill }, IrReturn { Value: IrLocalRef { Local: var given } }] }
      && given == array && Filling(fill, array) is { } filled && IsPart(filled, value) ? filled : null;

  /// <summary>What an expression fills an array with that a variable holds.</summary>
  private static IrExpr? Filling(IrExpr fill, IrLocal array) => fill is IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ViewFill, Arguments: [var range, var value] }
    && (range is IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Arguments: [var viewed] } ? viewed : range) is IrLocalRef { Local: var filled } && filled == array ? value : null;

  /// <summary>The length and the value a function makes an array of, each its parameter or a constant; <see langword="null"/> for any other function.</summary>
  private static (IrExpr Length, IrExpr Value)? PartsOf(IrFunction function)
    => function is { IsPublic: false, IsAsync: false, Parameters: [{ IsReference: false, Type.IsInteger: true } length, { IsReference: false } value], Body.Statements: [IrDeclare { Local: var array, Initializer: IrNewArray { Length: var measured } }, IrExprStmt { Expression: var fill }, IrReturn { Value: IrLocalRef { Local: var given } }] }
      && given == array && IsPart(measured, length) && Filling(fill, array) is { } filled && IsPart(filled, value) ? (measured, filled) : null;

  private static bool IsPart(IrExpr part, IrLocal parameter) => part is IrConst || (part is IrLocalRef { Local: var named } && named == parameter);

  /// <summary>The call that makes an array of a length and a value.</summary>
  private IrCall Filled(IrNewArray zeros, IrExpr value) {
    var name = Enumerable.Range(this._made.Count, int.MaxValue - this._made.Count).Select(number => $"$filled{number}").First(this._names.Add);
    var (length, given, array) = (new IrLocal("n", zeros.Length.Type), new IrLocal("v", zeros.Type.Element!), new IrLocal("r", zeros.Type));
    this._made.Add(new(name, false, zeros.Type, [length, given], [array], new([
      new IrDeclare(array, new IrNewArray(zeros.Type, new IrLocalRef(length))),
      new IrExprStmt(new IrIntrinsic(IrIntrinsicOp.ArrayFill, IrType.Void, [new IrLocalRef(array), new IrLocalRef(given)])),
      new IrReturn(new IrLocalRef(array))
    ])));
    return new(name, zeros.Type, [zeros.Length, value]);
  }

}
