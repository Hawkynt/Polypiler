using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The part of O0062 the C++ backend runs over a whole module (#3626): integers of any size that are words of 64 bits,
/// as a hash in JavaScript has them that computes with <c>BigInt</c> under a mask, are <c>std::uint64_t</c>.
/// <see cref="CppWordFacts"/> says which variables, parameters, results, fields, globals (#3748) and elements of arrays (#4006) are; what is
/// computed of them, and what a mask or a conversion cuts, is computed with the operators of C++, and a rotation is one.
/// </summary>
internal sealed class CppWords {

  private readonly Dictionary<string, IrFunction> _functions;

  private readonly CppWordFacts _facts;

  private IrFunction _function;

  private Dictionary<IrLocal, IrLocal> _words = [];

  /// <summary>The variables of the function that hold a number from 0 to 63 from here on.</summary>
  private readonly HashSet<IrLocal> _counts = [];

  /// <summary>The fields and the globals of words, or of arrays of them, by those of integers of any size.</summary>
  private readonly Dictionary<IrField, IrField> _fields = new(ReferenceEqualityComparer.Instance);

  private readonly Dictionary<string, IrGlobal> _globals = new(StringComparer.Ordinal);

  private readonly CppWordWebs _webs;

  private CppWords(IrModule module, CppWordFacts facts, CppWordWebs webs) {
    this._webs = webs;
    this._functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    this._facts = facts;
    // The first value of a global belongs to no function.
    this._function = new("", false, IrType.Void, [], [], new([]));
    foreach (var field in module.Types.SelectMany(type => type.Fields).Where(facts.Holds))
      this._fields[field] = field with { Type = CppWordArrays.Narrow(field.Type) };
    foreach (var global in module.Globals.Where(facts.Holds))
      this._globals[global.Name] = global with { Type = CppWordArrays.Narrow(global.Type), Initializer = global.Initializer is { } first ? this.Stored(first) : null };
  }

  /// <summary>The module with its words in <c>u64</c>.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it computes nothing of any size.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    if (!module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Any(node => node is IrBinary { Left.Type.IsBigInt: true }))
      return module;

    var webs = new CppWordWebs();
    module = CppWordCopies.Run(module with { Functions = [.. module.Functions.Select(Split).Select(webs.Split)] }, out var facts);
    var words = new CppWords(module, facts, webs);
    return CppWordClasses.Run(module with {
      Globals = [.. module.Globals.Select(global => words._globals.GetValueOrDefault(global.Name, global))],
      Functions = [.. module.Functions.Select(words.Rewritten)]
    }, words._fields);
  }

  /// <summary>
  /// A function whose parameters of any size that a statement of its body assigns are variables of their own from there on:
  /// <c>value = value &amp; mask</c> says nothing about what the callers give, but all about what follows.
  /// </summary>
  private static IrFunction Split(IrFunction function) {
    foreach (var parameter in function.Parameters.Where(parameter => parameter.Type.IsBigInt)) {
      var statements = function.Body.Statements;
      var first = statements.TakeWhile(statement => statement is not IrAssign { Local: var assigned } || assigned != parameter).Count();
      if (first == statements.Count || IrReferences.Bound(function).Contains(parameter)
        || IrTree.Nodes(function.Body).Any(node => node is IrLambda lambda && lambda.Captures.Contains(parameter))
        || IrBodies.Writes(new IrBlock([.. statements.Take(first)])).ContainsKey(parameter))
        continue;

      var taken = function.Parameters.Concat(function.Locals).Select(local => local.Name).ToHashSet(StringComparer.Ordinal);
      var own = new IrLocal(Enumerable.Range(2, taken.Count + 1).Select(number => $"{parameter.Name}_{number}").First(name => !taken.Contains(name)), parameter.Type);
      IrExpr Expression(IrExpr expression) => expression switch {
        IrLocalRef { Local: var read } when read == parameter => new IrLocalRef(own) { Origins = expression.Origins },
        IrBind bind when bind.Local == parameter => bind with { Local = own, Value = Expression(bind.Value) },
        IrBlockValue value => value with { Body = Block(value.Body), Value = Expression(value.Value) },
        IrLambda => expression,
        _ => IrTree.Operands(expression) is { Count: > 0 } operands ? IrTree.With(expression, [.. operands.Select(Expression)]) : expression
      };
      IrStmt Statement(IrStmt statement) => Mapped(statement, Expression, Block) is var mapped && mapped is IrAssign { Local: var assigned } assignment && assigned == parameter
        ? assignment with { Local = own }
        : mapped;
      IrBlock Block(IrBlock block) => new([.. block.Statements.Select(Statement)]) { Origins = block.Origins };
      function = function with {
        Locals = [.. function.Locals, own],
        Body = new([.. statements.Take(first), new IrDeclare(own, ((IrAssign)statements[first]).Value) { Origins = statements[first].Origins }, .. statements.Skip(first + 1).Select(Statement)]) { Origins = function.Body.Origins }
      };
    }

    return function;
  }

  private IrFunction Rewritten(IrFunction function) {
    if (!CppWordArrays.Holds(function.ReturnType) && !IrTree.Nodes(function.Body).Any(node => CppWordArrays.Holds(node.Type)) && !function.Parameters.Concat(function.Locals).Any(local => CppWordArrays.Holds(local.Type)))
      return function;

    this._function = function;
    this._words = function.Parameters.Concat(function.Locals).Distinct().Where(local => this._facts.Holds(function.Name, local))
      .ToDictionary(local => local, local => local with { Type = CppWordArrays.Narrow(local.Type) });
    var rewritten = this.Body(function);
    if (this._webs.Idle(function.Locals, this._words, rewritten) is { Count: > 0 } idle) {
      foreach (var local in idle)
        this._words.Remove(local);
      rewritten = this.Body(function);
    }

    return this._webs.Join(function.Locals, this._words, rewritten);
  }

  private IrFunction Body(IrFunction function) {
    this._counts.Clear();
    var writes = IrBodies.Writes(function.Body);
    var statements = new List<IrStmt>();
    foreach (var statement in function.Body.Statements) {
      statements.Add(this.Statement(statement));
      // What the one assignment of a variable gives it holds from there on.
      var (local, value) = statement switch {
        IrDeclare { Initializer: { } initializer } declaration => (declaration.Local, initializer),
        IrAssign assignment => (assignment.Local, assignment.Value),
        _ => default
      };
      if (value is not null && this._facts.Count(value) && writes.GetValueOrDefault(local!) == (statement is IrAssign ? 1 : 0))
        this._counts.Add(local!);
    }

    return function with {
      ReturnType = this._facts.Returns(function.Name) ? CppWordArrays.Narrow(function.ReturnType) : function.ReturnType,
      Parameters = [.. function.Parameters.Select(this.Local)],
      Locals = [.. function.Locals.Select(this.Local)],
      Body = new(statements) { Origins = function.Body.Origins }
    };
  }

  private static IrStmt Mapped(IrStmt statement, Func<IrExpr, IrExpr> expression, Func<IrBlock, IrBlock> block)
    => statement is IrBlock inner ? block(inner) : IrTree.With(statement, [.. IrTree.Expressions(statement).Select(expression)], [.. IrTree.Blocks(statement).Select(block)]);

  private IrLocal Local(IrLocal local) => this._words.GetValueOrDefault(local, local);

  // A lambda has no return of the function: its value stays as it is.
  private IrBlock Block(IrBlock block, bool returns = true) => new([.. block.Statements.Select(statement => this.Statement(statement, returns))]) { Origins = block.Origins };

  private IrStmt Statement(IrStmt statement, bool returns = true) {
    IrStmt written = statement switch {
      IrDeclare { Initializer: { } value } declaration when this._words.TryGetValue(declaration.Local, out var word) => declaration with { Local = word, Initializer = this.Stored(value) },
      IrDeclare declaration => declaration with { Local = this.Local(declaration.Local), Initializer = declaration.Initializer is { } value ? this.Value(value) : null },
      IrAssign assignment when this._words.TryGetValue(assignment.Local, out var word) => assignment with { Local = word, Value = this.Stored(assignment.Value) },
      IrStore store when this._facts.HoldsElements(this._function.Name, store.Array) => store with { Array = this.Value(store.Array), Index = this.Value(store.Index), Value = this.Stored(store.Value) },
      IrFieldStore store when this._fields.TryGetValue(store.Field, out var field) => new IrFieldStore(this.Value(store.Target), field, this.Stored(store.Value)),
      IrGlobalAssign assignment when this._globals.TryGetValue(assignment.Global.Name, out var global) => new IrGlobalAssign(global, this.Stored(assignment.Value)),
      IrReturn { Value: { } value } returned when returns && this._facts.Returns(this._function.Name) => returned with { Value = this.Stored(value) },
      _ => Mapped(statement, this.Value, block => this.Block(block, returns))
    };
    return written.Origins.Count == 0 && statement.Origins.Count > 0 ? written with { Origins = statement.Origins } : written;
  }

  /// <summary>What goes to a place of words: the word a number is, or an array, whose elements are words like those of the place.</summary>
  private IrExpr Stored(IrExpr value) => value.Type.IsBigInt ? this.Word(value) : this.Value(value);

  // ---- expressions ----

  private bool IsWord(IrExpr value) => this._facts.IsWord(this._function.Name, value);

  private IrExpr Value(IrExpr expression) => this.Computed(expression, null);

  /// <summary>An expression of the type it has, the words in it computed as such.</summary>
  /// <param name="expression">The expression.</param>
  /// <param name="needed">How many low bits of a machine integer have to be right; <see langword="null"/> for all.</param>
  private IrExpr Computed(IrExpr expression, int? needed) {
    var value = expression switch {
      IrBigConst or IrConvert { Type.IsBigInt: true, Operand: IrConst or IrConstRef } => expression,
      { Type.IsBigInt: true } when this.Native(expression) is { } word => new IrConvert(IrType.BigInt, word),
      IrBinary { Type.IsBigInt: true } or IrConditional { Type.IsBigInt: true } when this.IsWord(expression) => new IrConvert(IrType.BigInt, this.Word(expression)),
      // A mask cuts what it is laid on, whatever that is.
      IrConvert { Type.IsInteger: true, Operand.Type.IsBigInt: true } cut when cut.Contract == IrConversion.Wrap || this.IsWord(cut.Operand) => Converted(cut.Type, this.Word(cut.Operand, cut.Contract == IrConversion.Wrap ? Math.Min(needed ?? 64, Math.Min(cut.Type.Bits, 64)) : 64), cut.Contract),
      IrConvert { Type.IsFloat: true, Operand: { Type.IsBigInt: true } operand } when this.IsWord(operand) => new IrConvert(expression.Type, this.Word(operand)),
      IrBinary { Op: >= IrBinaryOp.Equal, Left.Type.IsBigInt: true } comparison when this.IsWord(comparison.Left) && this.IsWord(comparison.Right)
        => comparison with { Left = this.Word(comparison.Left), Right = this.Word(comparison.Right) },
      IrBinary { Op: IrBinaryOp.Or, Type.Kind: IrTypeKind.U64 } joined when this.Rotation(Cut(joined.Left), Cut(joined.Right)) is { } rotation => rotation,
      _ when CppWordArrays.IsArray(expression.Type) && this._facts.HoldsElements(this._function.Name, expression) => this.Array(expression),
      _ when CppWordFacts.IsMachine(expression) => IrTree.With(expression, [.. IrTree.Operands(expression).Select((operand, index) => this.Computed(operand, this._facts.OfMachine(expression, index, needed)))]),
      _ => this.Inside(expression)
    };
    return value.Origins.Count == 0 && expression.Origins.Count > 0 ? value with { Origins = expression.Origins } : value;
  }

  /// <summary>An expression that gives an array of words.</summary>
  private IrExpr Array(IrExpr expression) => expression switch {
    IrLocalRef reference => new IrLocalRef(this.Local(reference.Local)),
    IrFieldLoad load => new IrFieldLoad(this.Value(load.Target), this._fields[load.Field]),
    IrGlobalRef reference => new IrGlobalRef(this._globals[reference.Global.Name]),
    IrBind bind => new IrBind(this.Local(bind.Local), this.Value(bind.Value)),
    IrBlockValue value => new IrBlockValue(this.Block(value.Body), this.Value(value.Value)),
    IrConditional or IrArrayLoad => IrTree.With(expression, [.. IrTree.Operands(expression).Select(this.Value)]),
    IrCall or IrMethodCall => this.Call(expression),
    // A new one, a copy of one, an element of a list, or none.
    _ => IrTree.With(expression, [.. IrTree.Operands(expression).Select(this.Stored)]) with { Type = CppWordArrays.Narrow(expression.Type) }
  };

  private IrExpr Inside(IrExpr expression) => expression switch {
    // What is added to a list of words is one.
    IrCollection { Arguments: [var list, ..] } operation when this._facts.HoldsElements(this._function.Name, list) => operation with { Arguments = [.. operation.Arguments.Select(this.Stored)] },
    IrLambda lambda => lambda with { Body = this.Block(lambda.Body, false) },
    IrBlockValue value => value with { Body = this.Block(value.Body), Value = this.Value(value.Value) },
    IrCall or IrMethodCall => this.Call(expression),
    _ => IrTree.Operands(expression) is { Count: > 0 } operands ? IrTree.With(expression, [.. operands.Select(this.Value)]) : expression
  };

  /// <summary>A call with words for the parameters that take them, of the type its function gives.</summary>
  private IrExpr Call(IrExpr call) {
    var function = CppWordFacts.Callee(call);
    var parameters = function is null ? null : this._functions.GetValueOrDefault(function)?.Parameters;
    var written = IrTree.With(call, [.. IrTree.Operands(call).Select((argument, index) => parameters is not null && this._facts.Holds(function!, parameters[index]) ? this.Stored(argument) : this.Value(argument))]);
    return function is not null && this._facts.Returns(function) ? written with { Type = CppWordArrays.Narrow(call.Type) } : written;
  }

  /// <summary>A place that is held in a word, read as one; <see langword="null"/> for anything else.</summary>
  private IrExpr? Native(IrExpr expression) => expression switch {
    IrLocalRef { Local: var local } when this._words.TryGetValue(local, out var word) => new IrLocalRef(word),
    IrArrayLoad load when this._facts.HoldsElements(this._function.Name, load.Array) => new IrArrayLoad(this.Value(load.Array), this.Value(load.Index)),
    IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, var index] } load when this._facts.HoldsElements(this._function.Name, list) => load with { Type = IrType.U64, Arguments = [this.Value(list), this.Value(index)] },
    IrFieldLoad load when this._fields.TryGetValue(load.Field, out var field) => new IrFieldLoad(this.Value(load.Target), field),
    IrGlobalRef { Global.Name: var name } when this._globals.TryGetValue(name, out var global) => new IrGlobalRef(global),
    _ when CppWordFacts.Callee(expression) is { } function && this._facts.Returns(function) => this.Call(expression),
    _ => null
  };

  /// <summary>The low 64 bits of an expression of type <c>bigint</c>, as a <c>u64</c>.</summary>
  /// <param name="expression">The expression.</param>
  /// <param name="needed">How many of them have to be right, where what is made of the word leaves the others.</param>
  private IrExpr Word(IrExpr expression, int needed = 64) {
    if (this.Native(expression) is { } native)
      return native;

    // (1n << 64n) - 1n is one number, however it is written.
    if (CppWordFacts.Constant(expression) is { } number)
      return new IrConst(IrType.U64, IrBigInts.Wrap(IrType.U64, number));

    switch (expression) {
      case IrConvert { Operand.Type.IsInteger: true } conversion:
        return Converted(IrType.U64, this.Value(conversion.Operand));
      case IrUnary { Op: IrUnaryOp.Negate } negation:
        return new IrBinary(IrBinaryOp.Subtract, new IrConst(IrType.U64, 0), this.Word(negation.Operand, needed));
      case IrUnary { Op: IrUnaryOp.BitNot } complement:
        return new IrUnary(IrUnaryOp.BitNot, this.Word(complement.Operand, needed));
      case IrConditional choice:
        return new IrConditional(this.Value(choice.Condition), this.Word(choice.WhenTrue, needed), this.Word(choice.WhenFalse, needed));
      case IrBinary { Op: IrBinaryOp.And, Right: IrBigConst { Value: var mask } } masked when mask == ulong.MaxValue:
        return this.Word(masked.Left, needed);
      case IrBinary { Op: IrBinaryOp.And } masked:
        var (left, right) = this._facts.Masks(this._function.Name, masked, needed);
        return new IrBinary(masked.Op, this.Word(masked.Left, Math.Min(left ?? 64, 64)), this.Word(masked.Right, Math.Min(right ?? 64, 64)));
      case IrBinary { Op: IrBinaryOp.Or } joined when this.Rotation(joined.Left, joined.Right) is { } rotation:
        return rotation;
      case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Or or IrBinaryOp.Xor } binary:
        return new IrBinary(binary.Op, this.Word(binary.Left, needed), this.Word(binary.Right, needed));
      case IrBinary { Op: IrBinaryOp.Divide or IrBinaryOp.Remainder } division when this.IsWord(division.Left) && this.IsWord(division.Right):
        return new IrBinary(division.Op, this.Word(division.Left), this.Word(division.Right));
      case IrBinary { Op: IrBinaryOp.ShiftLeft } shift when this.IsCount(shift.Right):
        return new IrBinary(shift.Op, this.Word(shift.Left, needed), this.Value(shift.Right));
      // The bits a shift to the right brings down are there in a word, and those below them in any number.
      case IrBinary { Op: IrBinaryOp.ShiftRight } shift when this.IsCount(shift.Right) && (this.IsWord(shift.Left) || needed + this._facts.MostOf(shift.Right) <= 64
        || shift.Left is IrLocalRef { Local: var local } && this._words.ContainsKey(local) && this._facts.IsTakenApart(this._function.Name, local)):
        return new IrBinary(shift.Op, this.Word(shift.Left), this.Value(shift.Right));
      default:
        return Converted(IrType.U64, this.Inside(expression));
    }
  }

  private bool IsCount(IrExpr count) => this._facts.Count(count) || Carried(count) is IrLocalRef { Local: var local } && this._counts.Contains(local);

  /// <summary><c>x &gt;&gt; n | x &lt;&lt; 64 - n</c> of a word <c>x</c> and a count from 0 to 63, which is a rotation; for 0 the second part has no bit below 2^64.</summary>
  private IrIntrinsic? Rotation(IrExpr first, IrExpr second) {
    if (first is not IrBinary { Left: { Type.IsBigInt: true } rotated, Op: var op, Right: var count } || second is not IrBinary { Left: { Type.IsBigInt: true } other, Op: var opposite, Right: var rest }
      || Read(rotated) is not { } value || Read(other) != value || !this.IsWord(rotated) || (op, opposite) is not ((IrBinaryOp.ShiftLeft, IrBinaryOp.ShiftRight) or (IrBinaryOp.ShiftRight, IrBinaryOp.ShiftLeft)))
      return null;

    // The part with the count itself names the direction.
    var (by, direction) = this.Completes(count, rest) ? (count, op) : this.Completes(rest, count) ? (rest, opposite) : default;
    return by is null ? null : new(direction == IrBinaryOp.ShiftLeft ? IrIntrinsicOp.RotateLeft : IrIntrinsicOp.RotateRight, IrType.U64, [this.Word(rotated), by is IrConst ? by : this.Carried(by)]);
  }

  /// <summary>The variable a value is, as it is or widened from a <c>u64</c>.</summary>
  private static IrLocal? Read(IrExpr value) => value switch {
    IrLocalRef { Local: var local } => local,
    IrConvert { Operand: IrLocalRef { Type.Kind: IrTypeKind.U64, Local: var local } } => local,
    _ => null
  };

  /// <summary>The integer of any size a conversion to <c>u64</c> cuts; anything else as it is.</summary>
  private static IrExpr Cut(IrExpr value) => value is IrConvert { Type.Kind: IrTypeKind.U64, Contract: IrConversion.Wrap, Operand: { Type.IsBigInt: true } operand } ? operand : value;

  /// <summary>Whether two counts are <c>n</c>, a variable or a constant from 0 to 63, and <c>64 - n</c>.</summary>
  private bool Completes(IrExpr count, IrExpr rest) => Number(rest) is { } right && Number(count) is { } left
    ? left is >= 0 and <= 63 && left + right == 64
    : this.IsCount(count) && this.Carried(rest) is IrBinary { Op: IrBinaryOp.Subtract } difference && Number(difference.Left) == 64
      && this.Carried(difference.Right) is IrLocalRef { Local: var subtracted } && this.Carried(count) is IrLocalRef { Type.Kind: IrTypeKind.I32, Local: var counted } && subtracted == counted;

  private static long? Number(IrExpr value) => value switch {
    IrConst { Type.IsInteger: true } constant => constant.Value,
    IrConst { Type.Kind: IrTypeKind.F64 } constant when BitConverter.Int64BitsToDouble(constant.Value) is var number && number == Math.Truncate(number) && Math.Abs(number) <= 64 => (long)number,
    IrConvert conversion => Number(conversion.Operand),
    _ => null
  };

  /// <summary>
  /// The number from 0 to 64 behind the conversions it goes through, which all hold it, and behind the function that throws
  /// where a <c>number</c> has a fraction, as <c>BigInt(64 - n)</c> has it.
  /// </summary>
  private IrExpr Carried(IrExpr count) => count switch {
    IrConvert { Operand: { } operand } => this.Carried(operand),
    IrCall { Arguments: [var argument] } call when this._facts.GivesBack(call) => this.Carried(argument),
    _ => count
  };

  private static IrExpr Converted(IrType type, IrExpr value, IrConversion contract = IrConversion.Wrap) => value.Type == type ? value : new IrConvert(type, value, contract);

}
