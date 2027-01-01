using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The fields of type <c>f64</c> that count what a block holds (#4468): <c>0 &lt;= count &lt;= size</c> whenever anything
/// reads them, so that they are an <c>i32</c>. The size is a constant or an <c>i32</c> field the constructors alone write, once
/// and never with a negative number. Every write of the count is a constant within, or what
/// <c>take = min(size - count, rest)</c> leaves room for, with a rest that is whole and not negative:
/// <c>this._pending += take</c>. <see cref="CppWholeNumbers"/> asks here for the bound.
/// </summary>
internal sealed class CppFillCounts {

  /// <summary>No fields; in front of <see cref="None"/>, which is made with it.</summary>
  private static readonly IReadOnlySet<IrField> _noFields = new HashSet<IrField>();

  /// <summary>No counts.</summary>
  public static readonly CppFillCounts None = new(new Dictionary<IrField, Size>(), null, []);

  /// <summary>What a count never exceeds: a number, or a field of the same object.</summary>
  private sealed record Size(long Most, IrField? Field);

  /// <summary>A variable that is what still fits a block, and the rest at most.</summary>
  private sealed record Take(IrLocal Local, IrField Count, IrLocal Owner);

  /// <summary>A comparison known to hold: the first is below the second, or at most it.</summary>
  private sealed record Order(IrExpr Less, IrExpr More);

  private readonly Dictionary<IrField, Size> _sizes;

  /// <summary>What the statements write; there is none where there are no counts, of which alone it is asked.</summary>
  private readonly Writers? _writers;

  /// <summary>The constructors, in which a size may still change.</summary>
  private readonly HashSet<string> _constructors;

  /// <summary>The fields that are integers by the time a program runs (<see cref="CppWholeFields"/>).</summary>
  private readonly IReadOnlySet<IrField> _whole;

  private CppFillCounts(Dictionary<IrField, Size> sizes, Writers? writers, HashSet<string> constructors, IReadOnlySet<IrField>? whole = null) {
    this._sizes = new(sizes, ReferenceEqualityComparer.Instance);
    this._whole = whole ?? _noFields;
    this._writers = writers;
    this._constructors = constructors;
  }

  /// <summary>Whether there is none.</summary>
  public bool IsEmpty => this._sizes.Count == 0 && this._whole.Count == 0;

  /// <summary>These counts beside fields that are integers by the time a program runs.</summary>
  /// <param name="module">The module that has them.</param>
  /// <param name="fields">The fields.</param>
  public CppFillCounts With(IrModule module, IReadOnlySet<IrField> fields) => fields.Count == 0 ? this : new(this._sizes, new(module), this._constructors, fields);

  /// <summary>Whether a field is an integer no farther from zero than <see cref="CppWholeFields.Farthest"/>.</summary>
  /// <param name="field">The field.</param>
  public bool IsWhole(IrField field) => this._whole.Contains(field);

  /// <summary>The most a field counts; <see langword="null"/> for one that is no count.</summary>
  /// <param name="field">The field.</param>
  public long? Most(IrField field) => this._sizes.TryGetValue(field, out var size) ? size.Most : null;

  /// <summary>The variables of a function that hold the size of a block, by what they are written with: a number, or the field of an object.</summary>
  /// <param name="function">The function.</param>
  public IReadOnlyDictionary<IrLocal, IrExpr> Copies(IrFunction function)
    => this._sizes.Count == 0 || this._constructors.Contains(function.Name) ? new Dictionary<IrLocal, IrExpr>() : CopiesOf(function, Written(function));

  /// <summary>Whether a difference is what still fits a block: its size without its count.</summary>
  /// <param name="size">What is subtracted from.</param>
  /// <param name="count">What is subtracted.</param>
  /// <param name="copies">The variables that hold a size, as <see cref="Copies"/> finds them.</param>
  public bool IsRoom(IrExpr size, IrExpr count, IReadOnlyDictionary<IrLocal, IrExpr> copies)
    => Bare(count) is IrFieldLoad { Target: IrLocalRef { Local: var owner } } load && this._sizes.TryGetValue(load.Field, out var bound)
      && (bound.Field is { } field ? IsSizeOf(size, field, owner, copies) : NumberOf(size, copies, CppWholeNumbers.NoConstants) is { } number && number >= bound.Most);

  /// <summary>Whether a statement may write a field, itself, in its blocks or in what it calls.</summary>
  /// <param name="statement">The statement.</param>
  /// <param name="field">The field.</param>
  public bool MayWrite(IrStmt statement, IrField field) => this._writers!.MayWrite(statement, field);

  /// <summary>Whether an expression may write a field in what it calls.</summary>
  /// <param name="expression">The expression.</param>
  /// <param name="field">The field.</param>
  public bool MayWrite(IrExpr expression, IrField field) => this._writers!.MayWrite(new IrExprStmt(expression), field);

  /// <summary>
  /// What the statements of a module write. The summaries take an operation on a list for a write of every place, the
  /// input of an absorber that is a list as well (#4497); <see cref="CppCallEffects"/> looks through them.
  /// </summary>
  private sealed class Writers {

    private readonly IrEffectTable _effects;
    private readonly CppCallEffects _calls;

    public Writers(IrModule module) {
      this._effects = IrEffectQuery.Of(module);
      this._calls = new(module, this._effects, module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal), []);
    }

    public bool MayWrite(IrStmt statement, IrField field) {
      var place = new IrPlace(IrPlaceKind.Field, field.Name);
      var effects = this._effects.Statements([statement]);
      return effects.WritesEverything ? this._calls.Writes(statement) is not { } writes || writes.Contains(place) : effects.Writes.Contains(place);
    }

  }

  /// <summary>Finds the counts of a module and makes them integers.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module, itself where it has none, and its counts.</returns>
  public static (IrModule Module, CppFillCounts Counts) Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var classes = module.Types.OfType<IrClassType>().Where(type => type is { IsRecord: false, IsLibrary: false, IsShape: false, HasValue: false }).ToList();
    var owners = new Dictionary<IrField, IrClassType>(ReferenceEqualityComparer.Instance);
    foreach (var type in classes)
      foreach (var field in type.Fields.Where(field => (field.Type == IrType.F64 || field.Type == IrType.I32) && type.PropertyOf(field) is null && CppWordFacts.IsInternal(field.Visibility, field.Name)))
        owners.Add(field, type);
    if (!owners.Keys.Any(field => field.Type == IrType.F64))
      return (module, None);

    var bodies = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).ToList();
    // A step and a reference write a field in a way no statement shows.
    foreach (var field in bodies.Where(node => node is IrStep or IrRef or IrIntrinsic { Op: >= IrIntrinsicOp.Pin and <= IrIntrinsicOp.PointerCast }).SelectMany(IrTree.Operands).OfType<IrFieldLoad>().Select(load => load.Field))
      owners.Remove(field);
    var stores = bodies.Select(Inner).OfType<IrBlock>().Concat(module.Functions.Select(function => function.Body)).SelectMany(IrBodies.Statements).OfType<IrFieldStore>().Where(store => owners.ContainsKey(store.Field)).ToLookup(store => store.Field, (IEqualityComparer<IrField>)ReferenceEqualityComparer.Instance);
    var counted = owners.Keys.Where(field => field.Type == IrType.F64 && stores[field].Any(store => store.Value is IrBinary { Op: IrBinaryOp.Add })).ToList();
    if (counted.Count == 0)
      return (module, None);

    var finder = new Finder(module, owners, stores);
    var sizes = new Dictionary<IrField, Size>(ReferenceEqualityComparer.Instance);
    foreach (var field in counted)
      if (CppWordClasses.CanChange(module, other => ReferenceEquals(other, field)) && finder.SizeOf(field) is { } size)
        sizes.Add(field, size);
    if (sizes.Count == 0)
      return (module, None);

    var fields = new Dictionary<IrField, IrField>(ReferenceEqualityComparer.Instance);
    foreach (var field in sizes.Keys)
      fields.Add(field, field with { Type = IrType.I32 });
    var mapper = new Mapper(fields);
    var changed = CppWordClasses.Run(module with { Functions = [.. module.Functions.Select(function => function with { Body = mapper.Body(function.Body) })] }, fields);
    return (changed, new(fields.ToDictionary(pair => pair.Value, pair => sizes[pair.Key], (IEqualityComparer<IrField>)ReferenceEqualityComparer.Instance), new(changed), finder.Constructors));
  }

  private static IrBlock? Inner(IrExpr node) => node switch {
    IrLambda lambda => lambda.Body,
    IrBlockValue value => value.Body,
    _ => null
  };

  /// <summary>An expression without the conversion to a float around it.</summary>
  private static IrExpr Bare(IrExpr expression) => expression is IrConvert { Type.Kind: IrTypeKind.F64, Operand: var operand } ? operand : expression;

  /// <summary>What a variable that holds a size was written with, or the expression itself, without the conversion to a float around it.</summary>
  private static IrExpr Copied(IrExpr expression, IReadOnlyDictionary<IrLocal, IrExpr> copies)
    => Bare(expression) is var bare && bare is IrLocalRef { Local: var copy } && copies.TryGetValue(copy, out var held) ? held : bare;

  private static bool IsSizeOf(IrExpr expression, IrField field, IrLocal owner, IReadOnlyDictionary<IrLocal, IrExpr> copies)
    => Copied(expression, copies) is IrFieldLoad { Target: IrLocalRef { Local: var target } } load && ReferenceEquals(load.Field, field) && target == owner;

  private static double? NumberOf(IrExpr expression, IReadOnlyDictionary<IrLocal, IrExpr> copies, IReadOnlyDictionary<string, double> constants)
    => CppWholeNumbers.Number(expression, constants) ?? CppWholeNumbers.Number(Copied(expression, copies), constants);

  /// <summary>The variables written once, with a number or with a field of an object in a parameter nothing writes.</summary>
  private static Dictionary<IrLocal, IrExpr> CopiesOf(IrFunction function, IReadOnlyDictionary<IrLocal, List<IrExpr?>> written)
    => written.Where(pair => !function.Parameters.Contains(pair.Key) && pair.Value is [IrConst or IrFieldLoad { Target: IrLocalRef }] && (pair.Value[0] is not IrFieldLoad { Target: IrLocalRef { Local: var owner } } || (function.Parameters.Contains(owner) && !written.ContainsKey(owner))))
      .ToDictionary(pair => pair.Key, pair => pair.Value[0]!);

  /// <summary>What a function writes to its variables, in the closures and block values in it as well; <see langword="null"/> for a value nothing here stands for.</summary>
  private static Dictionary<IrLocal, List<IrExpr?>> Written(IrFunction function) {
    var written = new Dictionary<IrLocal, List<IrExpr?>>();
    void Add(IrLocal local, IrExpr? value) {
      if (!written.TryGetValue(local, out var values))
        written.Add(local, values = []);
      values.Add(value);
    }

    var nodes = IrTree.Nodes(function.Body).ToList();
    foreach (var statement in nodes.Select(Inner).OfType<IrBlock>().Prepend(function.Body).SelectMany(IrBodies.Statements))
      switch (statement) {
        case IrDeclare declaration:
          Add(declaration.Local, declaration.Initializer ?? new IrConst(declaration.Local.Type, 0));
          break;
        case IrAssign assignment:
          Add(assignment.Local, assignment.Value);
          break;
        default:
          foreach (var local in CppDecidedConditions.Declared(statement))
            Add(local, null);
          break;
      }

    foreach (var node in nodes)
      switch (node) {
        case IrBind bind:
          Add(bind.Local, bind.Value);
          break;
        case IrLambda lambda:
          foreach (var parameter in lambda.Parameters)
            Add(parameter, null);
          break;
        case IrStep or IrRef or IrIntrinsic { Op: >= IrIntrinsicOp.Pin and <= IrIntrinsicOp.PointerCast }:
          foreach (var reference in IrTree.Operands(node).OfType<IrLocalRef>())
            Add(reference.Local, null);
          break;
      }

    return written;
  }

  /// <summary>Looks for the size of a count.</summary>
  private sealed class Finder(IrModule module, IReadOnlyDictionary<IrField, IrClassType> owners, ILookup<IrField, IrFieldStore> stores) {

    private readonly Dictionary<string, IrFunction> _functions = module.Functions.GroupBy(function => function.Name, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
    private readonly Dictionary<string, double> _constants = CppWholeNumbers.Constants(module);
    private readonly Writers _writers = new(module);

    public HashSet<string> Constructors { get; } = module.Types.OfType<IrClassType>().SelectMany(type => type.Constructors).Select(constructor => constructor.Function).ToHashSet(StringComparer.Ordinal);

    /// <summary>The size a field never exceeds; <see langword="null"/> where it is no count.</summary>
    public Size? SizeOf(IrField count) {
      var type = owners[count];
      // The first field or number something is taken from that the count is subtracted from, if there is one at all.
      foreach (var bound in module.Functions.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrBinary>().Where(binary => binary.Op == IrBinaryOp.Subtract && binary.Right is IrFieldLoad load && ReferenceEquals(load.Field, count)).Select(binary => this.SizeIn(function, binary.Left, type))).OfType<Size>().Distinct())
        if (this.Holds(count, bound))
          return bound;
      return null;
    }

    private Size? SizeIn(IrFunction function, IrExpr expression, IrClassType type) {
      var copies = CopiesOf(function, Written(function));
      if (NumberOf(expression, copies, this._constants) is { } number)
        return number is >= 0 and <= int.MaxValue && Math.Truncate(number) == number ? new((long)number, null) : null;

      return Copied(expression, copies) is IrFieldLoad { Field: var field } && this.IsSize(field, type) ? new(int.MaxValue, field) : null;
    }

    /// <summary>Whether a field is an <c>i32</c> each constructor of its class writes once at most, with no negative number, and nothing else writes.</summary>
    private bool IsSize(IrField field, IrClassType type) {
      if (field.Type != IrType.I32 || !owners.TryGetValue(field, out var owner) || !ReferenceEquals(owner, type))
        return false;

      var own = type.Constructors.Select(constructor => constructor.Function).ToHashSet(StringComparer.Ordinal);
      var written = 0;
      foreach (var name in own) {
        // One that begins with another writes what that has written.
        var constructor = this._functions[name];
        if (IrTree.Nodes(constructor.Body).OfType<IrCall>().Any(call => own.Contains(call.Function)))
          return false;

        var once = constructor.Body.Statements.OfType<IrFieldStore>().Where(store => ReferenceEquals(store.Field, field)).ToList();
        if (once.Count > 1 || once.Any(store => store.Target is not IrLocalRef { Local: var target } || target != constructor.Parameters[0] || !this.IsPositive(constructor, store)))
          return false;

        written += once.Count;
      }

      return written == stores[field].Count();
    }

    /// <summary>Whether a constructor stores no negative number: a constant, a length, or a parameter a test in front of the store throws for.</summary>
    private bool IsPositive(IrFunction constructor, IrFieldStore store) {
      if (IsNatural(store.Value))
        return true;
      if (store.Value is not IrLocalRef { Local: var given } || !constructor.Parameters.Contains(given) || Written(constructor).ContainsKey(given))
        return false;

      return constructor.Body.Statements.TakeWhile(statement => !ReferenceEquals(statement, store)).OfType<IrIf>()
        .Any(test => test is { Else: null, Then.Statements: [.., IrThrow or IrReturn] } && Excludes(test.Condition, given, false));
    }

    /// <summary>Whether a variable is not negative where a condition has an answer.</summary>
    private static bool Excludes(IrExpr condition, IrLocal local, bool answer) {
      switch (condition) {
        case IrUnary { Op: IrUnaryOp.LogicalNot } not:
          return Excludes(not.Operand, local, !answer);
        // Both sides have the answer.
        case IrBinary { Op: IrBinaryOp.LogicalAnd } both when answer:
          return Excludes(both.Left, local, true) || Excludes(both.Right, local, true);
        case IrBinary { Op: IrBinaryOp.LogicalOr } either when !answer:
          return Excludes(either.Left, local, false) || Excludes(either.Right, local, false);
        case IrBinary { Left: IrLocalRef { Local: var left }, Right: IrConst { Type.IsInteger: true } right } comparison when left == local:
          return IsAbove(comparison.Op, right.Value);
        case IrBinary { Right: IrLocalRef { Local: var right }, Left: IrConst { Type.IsInteger: true } left } comparison when right == local:
          return IsAbove(Turned(comparison.Op), left.Value);
        default:
          return false;
      }

      bool IsAbove(IrBinaryOp op, long bound) => (op, answer) switch {
        (IrBinaryOp.Greater, true) or (IrBinaryOp.LessOrEqual, false) => bound >= -1,
        (IrBinaryOp.GreaterOrEqual, true) or (IrBinaryOp.Less, false) => bound >= 0,
        _ => false
      };
    }

    private static IrBinaryOp Turned(IrBinaryOp op) => op switch {
      IrBinaryOp.Less => IrBinaryOp.Greater,
      IrBinaryOp.LessOrEqual => IrBinaryOp.GreaterOrEqual,
      IrBinaryOp.Greater => IrBinaryOp.Less,
      IrBinaryOp.GreaterOrEqual => IrBinaryOp.LessOrEqual,
      _ => op
    };

    /// <summary>Whether an integer is never negative by its form.</summary>
    private static bool IsNatural(IrExpr expression) => expression is IrConst { Type.IsInteger: true, Value: >= 0 } || CppClamps.IsLength(expression) || expression.Type is { IsInteger: true, IsSigned: false };

    /// <summary>Whether every write of a field leaves it between 0 and a size.</summary>
    private bool Holds(IrField count, Size size) {
      var proven = module.Functions.Where(function => IrBodies.Statements(function.Body).OfType<IrFieldStore>().Any(store => ReferenceEquals(store.Field, count)))
        .Sum(function => new Walk(this, function, count, size).Proven());
      return proven == stores[count].Count();
    }

    /// <summary>One function that writes a count.</summary>
    private sealed class Walk(Finder finder, IrFunction function, IrField count, Size size) {

      private readonly Dictionary<IrLocal, List<IrExpr?>> _written = Written(function);

      /// <summary>Whether something else may run between two statements of the function, or a size may still change.</summary>
      private readonly bool _isInterrupted = function.IsAsync || finder.Constructors.Contains(function.Name) || IrBodies.Statements(function.Body).Any(statement => statement is IrYield or IrYieldFrom);

      private readonly Dictionary<IrLocal, IrExpr> _copies = CopiesOf(function, Written(function));

      /// <summary>The variables a closure or a reference may write whenever it runs.</summary>
      private readonly HashSet<IrLocal> _shared = CppWholeNumbers.Shared(function.Body);

      private int _proven;

      /// <summary>How many of the writes keep the count between 0 and its size.</summary>
      public int Proven() {
        this.Block(function.Body, [], []);
        return this._proven;
      }

      private void Block(IrBlock block, IReadOnlyList<Order> orders, IReadOnlyList<Take> takes) {
        foreach (var statement in block.Statements) {
          if (statement is IrFieldStore store && ReferenceEquals(store.Field, count) && this.Keeps(store, takes))
            ++this._proven;

          var written = WrittenIn(statement);
          IReadOnlyList<Order> left = [.. orders.Where(order => !IsTouched(order, written))];
          var kept = this.Kept(statement, takes);
          switch (statement) {
            case IrIf choice:
              var tested = Orders(choice.Condition, true).ToList();
              var inCondition = WrittenIn(new IrExprStmt(choice.Condition));
              // Only one of its sides runs, and once: what they write counts behind them.
              var before = this.Kept(new IrExprStmt(choice.Condition), takes);
              this.Block(choice.Then, [.. left, .. tested.Where(order => !IsTouched(order, inCondition))], before);
              if (choice.Else is { } other)
                this.Block(other, left, before);
              break;
            case IrWhile loop:
              this.Loop(loop.Condition, loop.Body, null, left, kept);
              break;
            case IrFor loop:
              this.Loop(loop.Condition, loop.Body, loop.Step, left, kept);
              break;
            case IrBlock inner:
              this.Block(inner, orders, takes);
              break;
            default:
              foreach (var nested in IrTree.Blocks(statement))
                this.Block(nested, left, kept);
              break;
          }

          takes = this.TakeOf(statement, orders) is { } take ? [.. kept, take] : kept;
          orders = left;
        }
      }

      private void Loop(IrExpr condition, IrBlock body, IrBlock? step, IReadOnlyList<Order> orders, IReadOnlyList<Take> takes) {
        var written = this.WrittenIn(new IrExprStmt(condition));
        this.Block(body, [.. orders, .. Orders(condition, true).Where(order => !IsTouched(order, written))], takes);
        if (step is not null)
          this.Block(step, orders, takes);
      }

      /// <summary>What still fits the block behind a statement: nothing is known where it may write the count.</summary>
      private IReadOnlyList<Take> Kept(IrStmt statement, IReadOnlyList<Take> takes) => takes.Count > 0 && finder._writers.MayWrite(statement, count) ? [] : takes;

      /// <summary>Whether a write leaves the count between 0 and its size.</summary>
      private bool Keeps(IrFieldStore store, IReadOnlyList<Take> takes) {
        if (CppWholeNumbers.Number(store.Value, finder._constants) is { } number)
          return !(number == 0 && double.IsNegative(number)) && number >= 0 && Math.Truncate(number) == number && (number == 0 || (size.Field is null && number <= size.Most));
        if (store is not { Target: IrLocalRef { Local: var owner }, Value: IrBinary { Op: IrBinaryOp.Add } sum })
          return false;

        var (held, added) = IsCount(sum.Left, owner) ? (sum.Left, sum.Right) : (sum.Right, sum.Left);
        return IsCount(held, owner) && added is IrLocalRef { Local: var by } && takes.Any(take => take.Local == by && take.Owner == owner);
      }

      private bool IsCount(IrExpr expression, IrLocal owner) => expression is IrFieldLoad { Target: IrLocalRef { Local: var target } } load && ReferenceEquals(load.Field, count) && target == owner;

      /// <summary>The variable a statement declares as what still fits the block, or a rest that is less.</summary>
      private Take? TakeOf(IrStmt statement, IReadOnlyList<Order> orders) {
        if (this._isInterrupted || statement is not IrDeclare { Local: { Type.Kind: IrTypeKind.F64 } local, Initializer: IrIntrinsic { Op: IrIntrinsicOp.Min, Arguments: [var first, var second] } } || this._written[local].Count != 1)
          return null;

        return this.Room(first) is { } owner && this.IsRest(second, orders) ? new(local, count, owner)
          : this.Room(second) is { } other && this.IsRest(first, orders) ? new(local, count, other)
          : null;
      }

      /// <summary>The object an expression is the room left in the block of, its size without its count; <see langword="null"/> for any other expression.</summary>
      private IrLocal? Room(IrExpr expression)
        => expression is IrBinary { Op: IrBinaryOp.Subtract, Left: var whole, Right: IrFieldLoad { Target: IrLocalRef { Local: var owner } } held } && this.IsCount(held, owner) && function.Parameters.Contains(owner) && !this._written.ContainsKey(owner)
          && (size.Field is { } field ? IsSizeOf(whole, field, owner, this._copies) : NumberOf(whole, this._copies, finder._constants) == size.Most) ? owner : null;

      /// <summary>Whether an expression is a whole number that is not negative.</summary>
      private bool IsRest(IrExpr expression, IReadOnlyList<Order> orders) => expression switch {
        IrConvert { Type.Kind: IrTypeKind.F64, Operand: var operand } => IsNatural(operand)
          || (operand is IrLocalRef { Local: var local } && !function.Parameters.Contains(local) && this._written.TryGetValue(local, out var values) && values is [{ } only] && IsNatural(only)),
        IrBinary { Op: IrBinaryOp.Subtract } difference => orders.Contains(new(difference.Right, difference.Left)) && this.IsWhole(expression, []),
        _ => CppWholeNumbers.Number(expression, finder._constants) is { } number && number >= 0 && Math.Truncate(number) == number
      };

      /// <summary>
      /// Whether an expression is a whole number, however large: a sum and a difference of whole doubles is rounded to a whole one.
      /// The count is one as long as it is written what is proven here.
      /// </summary>
      private bool IsWhole(IrExpr expression, HashSet<IrLocal> asked) => expression switch {
        IrConvert { Type.Kind: IrTypeKind.F64, Operand.Type: { IsInteger: true, Bits: <= 32 } } => true,
        IrLocalRef { Local: { Type.Kind: IrTypeKind.F64 } local } => !asked.Add(local) || (!function.Parameters.Contains(local) && this._written.TryGetValue(local, out var values) && values.All(value => value is not null && this.IsWhole(value, asked))),
        IrBinary { Type.Kind: IrTypeKind.F64, Op: IrBinaryOp.Add or IrBinaryOp.Subtract } binary => this.IsWhole(binary.Left, asked) && this.IsWhole(binary.Right, asked),
        IrIntrinsic { Type.Kind: IrTypeKind.F64, Op: IrIntrinsicOp.Min or IrIntrinsicOp.Max, Arguments: [var first, var second] } => this.IsWhole(first, asked) && this.IsWhole(second, asked),
        IrFieldLoad load when ReferenceEquals(load.Field, count) => true,
        _ => CppWholeNumbers.Number(expression, finder._constants) is { } number && Math.Truncate(number) == number
      };

      /// <summary>The comparisons of floats that hold where a condition has an answer.</summary>
      private static IEnumerable<Order> Orders(IrExpr condition, bool answer) => condition switch {
        IrBinary { Op: IrBinaryOp.LogicalAnd } both when answer => Orders(both.Left, true).Concat(Orders(both.Right, true)),
        IrBinary { Op: IrBinaryOp.Less or IrBinaryOp.LessOrEqual, Left.Type.Kind: IrTypeKind.F64 } below when answer => [new(below.Left, below.Right)],
        IrBinary { Op: IrBinaryOp.Greater or IrBinaryOp.GreaterOrEqual, Left.Type.Kind: IrTypeKind.F64 } above when answer => [new(above.Right, above.Left)],
        _ => []
      };

      private HashSet<IrLocal> WrittenIn(IrStmt statement) => CppWholeNumbers.WrittenOrDeclared([statement]).Concat(this._shared).ToHashSet();

      /// <summary>Whether a comparison need not hold any longer: one of its sides reads what was written, or something that is no variable.</summary>
      private static bool IsTouched(Order order, HashSet<IrLocal> written) => new[] { order.Less, order.More }.SelectMany(IrTree.Nodes).Any(node => node switch {
        IrLocalRef reference => written.Contains(reference.Local),
        IrConst or IrConvert or IrBinary => false,
        _ => true
      });

    }

  }

  /// <summary>Reads and writes the counts as integers.</summary>
  private sealed class Mapper(IReadOnlyDictionary<IrField, IrField> fields) : CppMapper {

    public IrBlock Body(IrBlock body) => this.Block(body);

    protected override IrExpr Value(IrExpr expression) => this.Inside(expression) switch {
      IrFieldLoad load when fields.TryGetValue(load.Field, out var field) => new IrConvert(IrType.F64, new IrFieldLoad(load.Target, field) { Origins = load.Origins }),
      var other => other
    };

    protected override IrStmt Statement(IrStmt statement) {
      if (statement is not IrFieldStore store || !fields.TryGetValue(store.Field, out var field))
        return base.Statement(statement);

      IrExpr whole = CppWholeNumbers.Number(store.Value, CppWholeNumbers.NoConstants) is { } number ? new IrConst(IrType.I32, (long)number) : new IrConvert(IrType.I32, this.Value(store.Value), IrConversion.Trap);
      return new IrFieldStore(this.Value(store.Target), field, whole) { Origins = store.Origins };
    }

  }

}
