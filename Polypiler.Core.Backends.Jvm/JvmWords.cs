using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Jvm;

/// <summary>
/// Holds arbitrary-precision integers that are 64-bit words in a <c>long</c>, as a hash in JavaScript has them that
/// computes with BigInt under a mask of 64 bits. O0062 narrows inside one function; here the facts cross calls, loops
/// and arrays:
/// <list type="bullet">
/// <item>A small function that only combines its parameters, such as <c>xor(a, b)</c>, is written where it is called.</item>
/// <item><see cref="JvmWordWalk"/> finds the values of every variable, parameter and result; a loop whose count is
/// known is followed pass by pass, so eight times <c>value &lt;&lt; 8 | next</c> is a word.</item>
/// <item>A result whose every value is in <c>[0, 2^64)</c> is a <c>u64</c>, and so is the arithmetic whose result is, or
/// of which a mask or a conversion keeps the low bits alone; so is the value of an assignment that is used where it stands (#3723).</item>
/// <item>A variable or a parameter is a <c>u64</c> where every read of it gives a word or needs its low bits alone.</item>
/// <item>A function that others than the module can call too has a copy for the calls inside the module (#3400), and so has a method for the calls of its class (#3558).</item>
/// </list>
/// Arrays and lists that never leave the module hold words (<see cref="JvmWordArrays"/>, #3420), and so do the internal
/// fields of a class (<see cref="JvmWordFields"/>, #3577), also those of arrays (#3588) and those of which only the low
/// 64 bits are read (#3611), as <c>x &gt;&gt; 56 &amp; 255</c> does (#3713). A number of which the 64 bits above are wanted too, as those of a product of two words, is two
/// words (#3629), in an internal field as well (#3630), and so is one that is compared (#3866). Other ones keep their <c>BigInteger</c>: they are part of the
/// interface of the generated classes. That what they hold is a word is proven for the code of the module; the conversion to <c>long</c> checks it, so
/// that another number, which only a caller can have put there, is an <c>ArithmeticException</c> and no wrong result.
/// </summary>
internal static partial class JvmWords {

  /// <summary>The module with its words in <c>u64</c>.</summary>
  /// <param name="module">The module, its alternatives selected.</param>
  /// <returns>The module rebuilt, or itself where it computes no arbitrary-precision integer or is too large to follow.</returns>
  public static IrModule Run(IrModule module) => Run(module, JvmWordFacts.Budget);

  /// <summary>The module with its words in <c>u64</c>, found within a budget of its own.</summary>
  /// <param name="module">The module, its alternatives selected.</param>
  /// <param name="budget">The most expressions a search visits.</param>
  /// <returns>The module rebuilt, or itself.</returns>
  internal static IrModule Run(IrModule module, int budget) {
    if (!module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).Any(node => node is IrBinary { Type.IsBigInt: true } or IrUnary { Type.IsBigInt: true }))
      return module;

    var inlined = Constants.Run(module);
    inlined = FieldConstants.Run(new Inliner(inlined).Run(inlined));
    var facts = new JvmWordFacts(inlined, budget);
    var copies = new Copies(inlined, facts);
    if (!copies.IsEmpty) {
      var copied = copies.AddTo(inlined);
      if (Rebuilt(copied, budget) is { } rebuilt)
        return copies.Kept(rebuilt);
    }

    return Rebuilt(inlined, budget) ?? module;
  }

  /// <summary>The module with the words that are found in it, and with the functions that give 128 bits written where they are called; <see langword="null"/> where the budget does not suffice.</summary>
  private static IrModule? Rebuilt(IrModule module, int budget) {
    var facts = new JvmWordFacts(module, budget);
    if (!facts.Find())
      return null;

    var placer = new Placer(module, facts);
    if (!placer.IsEmpty) {
      var placed = placer.Run(module);
      var more = new JvmWordFacts(placed, budget);
      if (more.Find())
        return new Rewriter(more).Run(placed);
    }

    return new Rewriter(facts).Run(module);
  }

  /// <summary>A walk that rebuilds the functions of a module from the inside out.</summary>
  internal abstract class Mapper {

    protected abstract IrExpr Value(IrExpr expression);

    protected virtual IrStmt Statement(IrStmt statement) => statement is IrBlock block
      ? this.Block(block)
      : IrTree.With(statement, [.. IrTree.Expressions(statement).Select(this.Value)], [.. IrTree.Blocks(statement).Select(this.Block)]);

    protected IrBlock Block(IrBlock block) => new([.. block.Statements.SelectMany(this.Statements)]) { Origins = block.Origins };

    /// <summary>What stands in place of a statement of a block.</summary>
    protected virtual IEnumerable<IrStmt> Statements(IrStmt statement) => [this.Statement(statement)];

    /// <summary>The expression with its operands and the statements inside it rebuilt.</summary>
    protected virtual IrExpr Inside(IrExpr expression) => expression switch {
      IrLambda lambda => lambda with { Body = this.Block(lambda.Body) },
      IrBlockValue value => new IrBlockValue(this.Block(value.Body), this.Value(value.Value)) { Origins = value.Origins },
      _ when IrTree.Operands(expression) is { Count: > 0 } operands => IrTree.With(expression, [.. operands.Select(this.Value)]),
      _ => expression
    };

  }

  /// <summary>The most bits of a constant that is computed: the mask of 128 bits is one less than a number of 129.</summary>
  private const int FoldLimit = 256;

  /// <summary>
  /// Writes a constant of more than 64 bits, as the mask of 128 of a generator, where the module reads the global that
  /// holds it (#3630): one of the module itself that no function writes. A static field of a class may be written by others.
  /// So is a constant that is computed, as <c>(1n &lt;&lt; 128n) - 1n</c>.
  /// </summary>
  /// <param name="values">The numbers by the names of the globals.</param>
  internal sealed class Constants(Dictionary<string, IrBigConst> values) : Mapper {

    public static IrModule Run(IrModule module) {
      var folding = new Constants([]);
      var values = new Dictionary<string, IrBigConst>(StringComparer.Ordinal);
      foreach (var global in module.Globals)
        if (global.Initializer is { } initializer && folding.Value(initializer) is IrBigConst constant)
          values.Add(global.Name, constant);
      foreach (var field in module.Types.OfType<IrClassType>().SelectMany(type => type.StaticFields))
        values.Remove(field.Name);
      foreach (var written in module.Functions.SelectMany(function => JvmWordWalk.Statements(function.Body)).OfType<IrGlobalAssign>())
        values.Remove(written.Global.Name);
      foreach (var place in module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrRef>().Select(reference => reference.Place).OfType<IrGlobalRef>())
        values.Remove(place.Global.Name);
      return values.Count == 0 ? module : new Constants(values).Module(module);
    }

    private IrModule Module(IrModule module) => module with { Functions = [.. module.Functions.Select(function => function with { Body = this.Block(function.Body) })] };

    protected override IrExpr Value(IrExpr expression)
      => expression is IrGlobalRef { Global: var global } && values.TryGetValue(global.Name, out var value) ? value with { Origins = expression.Origins } : Folded(this.Inside(expression));

    /// <summary>The constant an operator gives on two constants, up to <see cref="FoldLimit"/>; any other expression as it is.</summary>
    public static IrExpr Folded(IrExpr expression) {
      if (expression is not IrBinary { Type.IsBigInt: true, Left: IrBigConst { Value: var left }, Right: var right } binary || Number(right) is not { } number)
        return expression;
      BigInteger? value = binary.Op switch {
        IrBinaryOp.Add => left + number,
        IrBinaryOp.Subtract => left - number,
        IrBinaryOp.And => left & number,
        IrBinaryOp.Or => left | number,
        IrBinaryOp.ShiftLeft when number.Sign >= 0 && number <= FoldLimit => left << (int)number,
        _ => null
      };
      return value is { } folded && folded.GetBitLength() <= FoldLimit ? new IrBigConst(folded) { Origins = expression.Origins } : expression;
    }

    /// <summary>The number of a constant, also of one that is converted to types that hold it, as the count of a shift is.</summary>
    private static BigInteger? Number(IrExpr expression) => expression switch {
      IrBigConst constant => constant.Value,
      IrConst { Type.Integral.IsInteger: true } constant => constant.Value,
      IrConvert { Type: var type, Operand: var operand } when Number(operand) is { Sign: >= 0 } number && (type.IsBigInt || type.Integral.IsInteger && number.GetBitLength() < type.Integral.Bits) => number,
      _ => null
    };

  }

  /// <summary>Writes the small functions of arbitrary-precision integers where they are called.</summary>
  private sealed class Inliner : Mapper {

    private readonly Dictionary<string, IrFunction> _small;

    public Inliner(IrModule module) => this._small = module.Functions.Where(IsSmall).ToDictionary(function => function.Name, StringComparer.Ordinal);

    public IrModule Run(IrModule module) => module with { Functions = [.. module.Functions.Select(function => function with { Body = this.Block(function.Body) })] };

    /// <summary>
    /// Whether a function is one expression that reads its parameters in their order, each once at most, and traps only
    /// behind the last one: then its arguments are evaluated as they were in front of the call.
    /// </summary>
    private static bool IsSmall(IrFunction function) {
      if (!function.ReturnType.IsBigInt || function.Body.Statements is not [IrReturn { Value: { } result }])
        return false;

      var (next, traps) = (0, false);
      return Reads(result);

      bool Reads(IrExpr expression) {
        if (expression is IrLocalRef { Local: var parameter }) {
          var index = function.Parameters.ToList().IndexOf(parameter);
          var isNext = index >= next && !traps;
          next = index + 1;
          return isNext;
        }

        if (expression is not (IrUnary or IrBinary { Op: <= IrBinaryOp.ShiftRightLogical } or IrConvert or IrConst or IrBigConst) || !IrTree.Operands(expression).All(Reads))
          return false;
        // A NaN is no arbitrary-precision integer, whatever the conversion says.
        traps |= expression is IrConvert { Contract: IrConversion.Trap } or IrConvert { Operand.Type.IsFloat: true, Type.IsBigInt: true } or IrUnary { Op: IrUnaryOp.NegateChecked } or IrBinary { Op: IrBinaryOp.AddChecked or IrBinaryOp.SubtractChecked or IrBinaryOp.MultiplyChecked or IrBinaryOp.Divide or IrBinaryOp.Remainder };
        return true;
      }
    }

    protected override IrExpr Value(IrExpr expression) {
      var inside = Constants.Folded(this.Inside(expression));
      if (inside is not IrCall call || !this._small.TryGetValue(call.Function, out var function))
        return inside;

      var result = ((IrReturn)function.Body.Statements[0]).Value!;
      var read = IrTree.Nodes(result).OfType<IrLocalRef>().Select(reference => reference.Local).ToHashSet();
      var arguments = function.Parameters.Zip(call.Arguments).ToDictionary(pair => pair.First, pair => pair.Second);
      return arguments.All(pair => read.Contains(pair.Key) || pair.Value is IrConst or IrBigConst or IrLocalRef) ? Placed(result) : inside;

      IrExpr Placed(IrExpr part) => part is IrLocalRef { Local: var parameter } ? arguments[parameter]
        : IrTree.Operands(part) is { Count: > 0 } operands ? Constants.Folded(IrTree.With(part, [.. operands.Select(Placed)]))
        : part;
    }

  }

  /// <summary>Rebuilds the functions with the words the facts prove.</summary>
  private sealed partial class Rewriter(JvmWordFacts facts) : Mapper {

    /// <summary>The bits of a word.</summary>
    private const int WordBits = 64;

    private JvmWordWalk? _walk;
    private Dictionary<IrLocal, IrLocal> _words = [];

    /// <summary>The variables that hold an array of words, each with the one in its place; the emitter tells variables apart by reference.</summary>
    private Dictionary<IrLocal, IrLocal> _arrays = [];
    private bool _returnsWord;
    private string _name = "";

    /// <summary>The fields that hold an array of words, each with the one in its place (#3588).</summary>
    private readonly Dictionary<IrField, IrField> _fields = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether a variable that was held in a <c>long</c> turned out to be read whole.</summary>
    private bool _widened;

    /// <summary>
    /// Rebuilds the module as if every variable were a word until no read contradicts that: what needs a number whole is
    /// where the rebuilding itself asks for it, and a variable taken back can ask for the ones it is assigned.
    /// </summary>
    public IrModule Run(IrModule module) {
      while (true) {
        this._widened = false;
        this._fieldsBack.Clear();
        this._shifts = new(module.Functions.Select(function => function.Name).ToHashSet(StringComparer.Ordinal));
        var rebuilt = module with { Functions = [.. module.Functions.Select(this.Function)] };
        if (!this._widened)
          return Classes.Run(rebuilt with { Functions = [.. rebuilt.Functions, .. this._shifts.Functions] }, this._fields, this._halves.Where(pair => facts.IsPairField(pair.Key)).ToDictionary(pair => pair.Key, pair => pair.Value, (IEqualityComparer<IrField>)ReferenceEqualityComparer.Instance));
      }
    }

    private IrFunction Function(IrFunction function) {
      this._name = function.Name;
      this._walk = facts.WalkOf(function.Name);
      this._words = facts.WordsOf(function.Name).ToDictionary(local => local, local => local with { Type = IrType.U64 });
      this._arrays = function.Parameters.Concat(function.Locals).Where(local => facts.Arrays.IsHeld(function.Name, local)).Distinct().ToDictionary(local => local, local => local with { Type = JvmWordArrays.Narrow(local.Type) });
      this._returnsWord = facts.ReturnsWord(function.Name);
      this.FindPairs(function);
      var body = this.Block(function.Body);
      return function with {
        ReturnType = this._returnsWord ? IrType.U64 : facts.Arrays.ReturnsHeld(function.Name) ? JvmWordArrays.Narrow(function.ReturnType) : function.ReturnType,
        Parameters = [.. function.Parameters.SelectMany(parameter => this._pairs.TryGetValue(parameter, out var pair) ? new[] { pair.Low, pair.High } : [this.Local(parameter)])],
        Locals = [.. function.Locals.Where(local => !this._pairs.ContainsKey(local)).Select(this.Local), .. this._made],
        Body = body
      };
    }

    private IrLocal Local(IrLocal local) => this._arrays.GetValueOrDefault(local) ?? this._words.GetValueOrDefault(local, local);

    /// <summary>The field in place of one that holds an array or a list of words.</summary>
    private IrField Field(IrField field) {
      if (!this._fields.TryGetValue(field, out var made))
        this._fields[field] = made = field with { Type = JvmWordArrays.Narrow(field.Type) };
      return made;
    }

    /// <summary>Whether an expression gives an array or a list of words.</summary>
    private bool IsHeld(IrExpr array) => facts.Arrays.IsHeld(this._name, array);

    /// <summary>Whether an expression reads an array or a list of words.</summary>
    private bool IsHeldLoad(IrExpr expression) => expression.Type.IsBigInt && JvmWordFacts.IsLoad(expression) && this.IsHeld(JvmWordArrays.Holder(expression));

    protected override IrStmt Statement(IrStmt statement) => statement switch {
      IrDeclare declare when this._words.TryGetValue(declare.Local, out var word) => declare with { Local = word, Initializer = declare.Initializer is null ? null : this.Low(declare.Initializer) },
      IrAssign assign when this._words.TryGetValue(assign.Local, out var word) => assign with { Local = word, Value = this.Low(assign.Value) },
      IrDeclare declare when this._arrays.TryGetValue(declare.Local, out var array) => declare with { Local = array, Initializer = declare.Initializer is null ? null : this.Value(declare.Initializer) },
      IrAssign assign when this._arrays.TryGetValue(assign.Local, out var array) => assign with { Local = array, Value = this.Value(assign.Value) },
      IrStore store when this.IsHeld(store.Array) => store with { Array = this.Value(store.Array), Index = this.Value(store.Index), Value = this.Low(store.Value) },
      // The last element of a list, taken off and not used.
      IrExprStmt { Expression: IrCollection { Op: IrCollectionOp.ListRemoveLast, Arguments: [var list] } last } evaluated when this.IsHeld(list)
        => evaluated with { Expression = last with { Type = IrType.Optional(IrType.U64), Arguments = [this.Value(list)] } },
      // The emitter writes a field as a long whose every store is a word made whole.
      IrFieldStore store when facts.IsHeldField(store.Field) => store with { Target = this.Value(store.Target), Value = this.Made(store.Value) },
      IrFieldStore store when facts.Arrays.IsHeld(store.Field) => new IrFieldStore(this.Value(store.Target), this.Field(store.Field), this.Value(store.Value)),
      IrReturn { Value: { } value } result when this._returnsWord => result with { Value = this.Low(value) },
      _ => base.Statement(statement)
    };

    /// <summary>The values an expression has; every number where it never runs.</summary>
    private JvmWholeRange Range(IrExpr expression) => this._walk?.Seen(expression) ?? JvmWholeRange.All;

    private bool IsWord(IrExpr expression) => this.Range(expression).IsIn(JvmWholeRange.Word);

    /// <summary>Whether an arbitrary-precision integer is computed as a word.</summary>
    private bool IsComputed(IrExpr expression) => expression switch {
      IrLocalRef reference => this._words.ContainsKey(reference.Local) || this._pairs.ContainsKey(reference.Local),
      IrBind bind => this._words.ContainsKey(bind.Local),
      IrCall call => facts.ReturnsWord(call.Function),
      IrFieldLoad load => facts.IsHeldField(load.Field) || facts.IsPairField(load.Field),
      IrBinary or IrUnary or IrConditional => this.IsWord(expression),
      IrBlockValue block => this.IsWord(expression) && this.IsComputed(block.Value),
      _ => this.IsHeldLoad(expression)
    };

    protected override IrExpr Value(IrExpr expression) => expression switch {
      { Type.IsBigInt: true } when this.IsComputed(expression) => this.Whole(expression),
      IrConvert { Operand: { Type.IsBigInt: true } operand } convert => this.FromWord(convert, operand, WordBits) ?? this.Inside(expression),
      IrBinary { Op: IrBinaryOp.And } or IrConvert { Contract: IrConversion.Wrap, Operand.Type.Integral.IsInteger: true } or IrIntrinsic { Op: IrIntrinsicOp.SignExtend or IrIntrinsicOp.ZeroExtend } when expression.Type.Integral.IsInteger => this.Cut(expression, expression.Type.Integral.Bits),
      IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual, Left: { Type.IsBigInt: true } left, Right: var right } comparison when this.IsWord(left) && this.IsWord(right) && (this.IsComputed(left) || this.IsComputed(right))
        => comparison with { Left = this.Low(left), Right = this.Low(right) },
      IrBinary { Op: >= IrBinaryOp.Equal and <= IrBinaryOp.GreaterOrEqual, Left.Type.IsBigInt: true } comparison => this.OfPairs(comparison) ?? this.Inside(expression),
      _ => this.Inside(expression)
    };

    /// <summary>The arbitrary-precision integer of what is computed as a word, for a place that needs all of it.</summary>
    private IrConvert Whole(IrExpr expression) {
      if (!this.IsWord(expression))
        switch (expression) {
          case IrLocalRef reference:
            this.TakeBack(reference.Local);
            break;
          case IrBind bind:
            this.TakeBack(bind.Local);
            break;
          case IrFieldLoad load:
            this.TakeBack(load.Field);
            break;
        }

      return this.Made(expression);
    }

    /// <summary>The arbitrary-precision integer made of the low 64 bits of an expression.</summary>
    private IrConvert Made(IrExpr expression) => new(IrType.BigInt, this.Low(expression)) { Origins = expression.Origins };

    protected override IrExpr Inside(IrExpr expression) {
      switch (expression) {
        case IrCall call:
          if (Enumerable.Range(0, call.Arguments.Count).Any(index => facts.PairTaking(call.Function, index) is not null))
            return this.WithPairs(call);
          return call with {
            Type = facts.ReturnsWord(call.Function) ? IrType.U64 : facts.Arrays.ReturnsHeld(call.Function) ? JvmWordArrays.Narrow(call.Type) : call.Type,
            Arguments = [.. call.Arguments.Select((argument, index) => facts.TakesWord(call.Function, index) ? this.Low(argument) : this.Value(argument))]
          };
        case IrLocalRef { Local: var local } reference when this.IsHeld(reference):
          return new IrLocalRef(this.Local(local)) { Origins = reference.Origins };
        case IrBind { Local: var local } bind when this.IsHeld(bind):
          return new IrBind(this.Local(local), this.Value(bind.Value)) { Origins = bind.Origins };
        case IrFieldLoad load when this.IsHeld(load):
          return new IrFieldLoad(this.Value(load.Target), this.Field(load.Field)) { Origins = load.Origins };
        case IrNull nothing when this.IsHeld(nothing):
          return nothing with { Type = JvmWordArrays.Narrow(nothing.Type) };
        case IrNewArray creation when this.IsHeld(creation):
          return creation with { Type = JvmWordArrays.Narrow(creation.Type), Length = this.Value(creation.Length) };
        case IrIntrinsic intrinsic when this.IsHeld(JvmWordArrays.Holder(intrinsic)):
          return intrinsic with { Type = Narrow(intrinsic.Type), Arguments = this.Elements(intrinsic.Arguments) };
        case IrCollection collection when this.IsHeld(JvmWordArrays.Holder(collection)):
          return collection with { Type = Narrow(collection.Type), Arguments = this.Elements(collection.Arguments) };
        case IrLambda: {
          var returns = this._returnsWord;
          this._returnsWord = false;
          ++this._closures;
          var rebuilt = base.Inside(expression);
          --this._closures;
          this._returnsWord = returns;
          return rebuilt;
        }
        default:
          return base.Inside(expression);
      }
    }

    private static IrType Narrow(IrType type) => type.IsBigInt ? IrType.U64 : JvmWordArrays.IsArray(type) ? JvmWordArrays.Narrow(type) : type;

    /// <summary>The operands of an operation on an array of words: the numbers among them are its elements.</summary>
    private IReadOnlyList<IrExpr> Elements(IReadOnlyList<IrExpr> operands) => [.. operands.Select(operand => operand.Type.IsBigInt ? this.Low(operand) : this.Value(operand))];

    /// <summary>A conversion of an arbitrary-precision integer to a number, of the word it is computed as; <see langword="null"/> where it is none.</summary>
    /// <param name="convert">The conversion.</param>
    /// <param name="operand">What it converts.</param>
    /// <param name="wanted">How many low bits of the result are wanted, where it is an integer that wraps around.</param>
    private IrExpr? FromWord(IrConvert convert, IrExpr operand, int wanted) {
      var (type, range) = (convert.Type, this.Range(operand));
      if (!this.IsComputed(operand) && operand is not (IrConvert or IrBinary or IrUnary or IrConditional or IrBlockValue))
        return null;
      if (convert.Contract == IrConversion.Wrap && type.Integral.IsInteger)
        return convert with { Operand = this.Low(operand, Math.Min(wanted, type.Integral.Bits)) };
      if (!range.IsIn(JvmWholeRange.Word))
        return null;

      // A long that is not negative has a conversion of its own, an unsigned one needs more.
      var low = this.Low(operand);
      if (type.IsFloat)
        return convert with { Operand = range.High <= long.MaxValue ? new IrConvert(IrType.I64, low) : low };
      return convert with { Operand = low, Contract = type.Integral.IsInteger && range.IsIn(JvmWholeRange.Of(type.Integral)) ? IrConversion.Wrap : convert.Contract };
    }

    /// <summary>The low 64 bits of an arbitrary-precision integer, as a <c>u64</c>.</summary>
    /// <param name="expression">The number.</param>
    /// <param name="wanted">How many of the bits are wanted; those above them may be any.</param>
    private IrExpr Low(IrExpr expression, int wanted = WordBits) {
      switch (expression) {
        case IrBigConst constant:
          return new IrConst(IrType.U64, IrBigInts.Wrap(IrType.U64, constant.Value));
        case IrLocalRef reference when this._words.TryGetValue(reference.Local, out var word):
          return new IrLocalRef(word) { Origins = expression.Origins };
        case IrLocalRef reference when this._pairs.TryGetValue(reference.Local, out var pair):
          return new IrLocalRef(pair.Low) { Origins = expression.Origins };
        case IrBind bind when this._words.TryGetValue(bind.Local, out var word):
          return new IrBind(word, this.Low(bind.Value)) { Origins = expression.Origins };
        case IrCall call when facts.ReturnsWord(call.Function):
          return this.Inside(call);
        case IrFieldLoad load when facts.IsPairField(load.Field):
          return this.LowOf(load);
        case var load when this.IsHeldLoad(load):
          return this.Inside(load);
        case IrBlockValue block:
          return new IrBlockValue(this.Block(block.Body), this.Low(block.Value, wanted)) { Origins = expression.Origins };
        case IrConditional choice:
          return new IrConditional(this.Value(choice.Condition), this.Low(choice.WhenTrue, wanted), this.Low(choice.WhenFalse, wanted)) { Origins = expression.Origins };
        case IrConvert { Operand: var operand } when operand.Type.Integral.IsInteger:
          var integer = this.Cut(operand, Math.Min(wanted, operand.Type.Integral.Bits));
          return operand.Type == IrType.U64 ? integer : new IrConvert(IrType.U64, integer);
        case IrConvert { Operand: { Type.Kind: IrTypeKind.F64 } operand } when this.IsWord(operand):
          // Whole numbers below 2^53.
          return new IrConvert(IrType.U64, new IrConvert(IrType.I64, this.Value(operand), IrConversion.Saturate));
        case IrUnary { Op: IrUnaryOp.BitNot } not:
          return new IrUnary(IrUnaryOp.BitNot, this.Low(not.Operand, wanted)) { Origins = expression.Origins };
        case IrUnary { Op: IrUnaryOp.Negate } negation:
          return new IrBinary(IrBinaryOp.Subtract, new IrConst(IrType.U64, 0), this.Low(negation.Operand, wanted)) { Origins = expression.Origins };
        case IrBinary { Op: IrBinaryOp.And } mask:
          var (left, right) = this.Unmasked(mask, wanted);
          return new IrBinary(IrBinaryOp.And, this.Low(mask.Left, left), this.Low(mask.Right, right)) { Origins = expression.Origins };
        case IrBinary { Op: IrBinaryOp.ShiftRight } shift when this.Range(shift.Right) is var count && (count.IsIn(new(0, WordBits - wanted)) || this.IsLow(shift)):
          return new IrBinary(IrBinaryOp.ShiftRight, this.Low(shift.Left, Math.Min(WordBits, wanted + (int)count.High)), this.Value(shift.Right)) { Origins = expression.Origins };
        case IrBinary { Op: IrBinaryOp.ShiftLeft } shift when this.IsLow(shift):
          return new IrBinary(IrBinaryOp.ShiftLeft, this.Low(shift.Left, wanted), this.Value(shift.Right)) { Origins = expression.Origins };
        case IrBinary binary when this.IsLow(binary):
          var rest = binary.Op is IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Or or IrBinaryOp.Xor ? wanted : WordBits;
          return new IrBinary(binary.Op, this.Low(binary.Left, rest), this.Low(binary.Right, rest)) { Origins = expression.Origins };
        case IrBinary { Op: IrBinaryOp.ShiftRight } shift when this.CountOf(shift.Right) is >= 1 and var count && this.IsPairToShift(shift.Left, count):
          return this.LowOfShifted(shift, count);
        case IrBinary { Op: IrBinaryOp.ShiftLeft or IrBinaryOp.ShiftRight } shift when this.IsLowByAnyCount(shift):
          return this._shifts.Of(shift.Op, this.Low(shift.Left), this.Value(shift.Right)) with { Origins = expression.Origins };
        default:
          return new IrConvert(IrType.U64, this.Inside(expression), facts.IsWordLoad(this._name, expression) ? IrConversion.Trap : IrConversion.Wrap);
      }
    }

    /// <summary>
    /// The bits wanted of the operands of an <c>&amp;</c> (#3713): of one no more are wanted than the other one has, as in
    /// <c>x &gt;&gt; 56 &amp; 255</c>. Only of one: what is above them has to meet zeros.
    /// </summary>
    private (int Left, int Right) Unmasked(IrBinary mask, int wanted) {
      var (left, right) = (this.BitsOf(mask.Left), this.BitsOf(mask.Right));
      return right <= left ? (Math.Min(wanted, right), wanted) : (wanted, Math.Min(wanted, left));
    }

    /// <summary>
    /// An integer of a fixed width of which only the low bits are wanted (#3713), so that a number of BigInt inside of it
    /// gives no more: O0062 has made <c>x &gt;&gt; 56 &amp; 255</c> an <c>&amp;</c> on a <c>long</c> already.
    /// </summary>
    /// <param name="expression">The integer.</param>
    /// <param name="wanted">How many of its bits are wanted, no more than it has; those above them may be any.</param>
    private IrExpr Cut(IrExpr expression, int wanted) {
      switch (expression) {
        case IrConvert { Contract: IrConversion.Wrap, Operand: { Type.IsBigInt: true } operand } convert:
          return this.FromWord(convert, operand, wanted) ?? this.Inside(convert);
        case IrConvert { Contract: IrConversion.Wrap, Operand: { Type.Integral: { IsInteger: true } type } operand } convert:
          return convert with { Operand = this.Cut(operand, Math.Min(wanted, type.Bits)) };
        case IrBinary { Op: IrBinaryOp.And } mask:
          var (left, right) = this.Unmasked(mask, wanted);
          return mask with { Left = this.Cut(mask.Left, left), Right = this.Cut(mask.Right, right) };
        case IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Or or IrBinaryOp.Xor } binary:
          return binary with { Left = this.Cut(binary.Left, wanted), Right = this.Cut(binary.Right, wanted) };
        case IrBinary { Op: IrBinaryOp.ShiftLeft } shift:
          return shift with { Left = this.Cut(shift.Left, wanted), Right = this.Value(shift.Right) };
        case IrBinary { Op: IrBinaryOp.ShiftRight or IrBinaryOp.ShiftRightLogical } shift when this.Range(shift.Right) is var count && count.IsIn(new(0, shift.Type.Integral.Bits - wanted)):
          return shift with { Left = this.Cut(shift.Left, wanted + (int)count.High), Right = this.Value(shift.Right) };
        case IrUnary { Op: IrUnaryOp.BitNot or IrUnaryOp.Negate } unary:
          return unary with { Operand = this.Cut(unary.Operand, wanted) };
        // The sign is the last of the bits that are extended.
        case IrIntrinsic { Op: IrIntrinsicOp.SignExtend or IrIntrinsicOp.ZeroExtend, Arguments: [var value, var bits] } extension when this.Range(bits) is var count && count.Low >= 1:
          return extension with { Arguments = [this.Cut(value, (int)Int128.Min(wanted, count.High)), this.Value(bits)] };
        case IrBlockValue block:
          return new IrBlockValue(this.Block(block.Body), this.Cut(block.Value, wanted)) { Origins = block.Origins };
        case IrConditional choice:
          return choice with { Condition = this.Value(choice.Condition), WhenTrue = this.Cut(choice.WhenTrue, wanted), WhenFalse = this.Cut(choice.WhenFalse, wanted) };
        default:
          return this.Value(expression);
      }
    }

    /// <summary>How many bits an expression has at most, one or more; as many as an <see cref="Int128"/> where it may be negative.</summary>
    private int BitsOf(IrExpr expression) => this.Range(expression) is { Low: var low, High: var high } && low >= 0 ? Math.Max(1, 128 - (int)Int128.LeadingZeroCount(high)) : 128;

    /// <summary>Whether the operator on words gives the low 64 bits of its result: by the low bits of its operands alone, or because they are words.</summary>
    private bool IsLow(IrBinary binary) => binary.Op switch {
      IrBinaryOp.Add or IrBinaryOp.Subtract or IrBinaryOp.Multiply or IrBinaryOp.Or or IrBinaryOp.Xor => true,
      IrBinaryOp.ShiftLeft => this.Range(binary.Right).IsIn(new(0, 63)),
      IrBinaryOp.ShiftRight => this.Range(binary.Right).IsIn(new(0, 63)) && this.IsWord(binary.Left),
      _ => this.IsWord(binary.Left) && this.IsWord(binary.Right)
    };

  }

}
