using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.Analysis.Dataflow;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The part of O0350 the C++ backend runs (#4739): calls of a pure function that loops, whose arguments are constants but for
/// one that is from 0 to at most 255, <c>gf256_mul(s0, 2)</c>, are elements of a table of its answers. The conditions are those of
/// <c>LookupTableGeneration</c> of PB-Compiler: the table reaches to the largest argument of all its calls, there are two
/// calls at least, and no table where one evaluation fails. A function without a branch is left alone: its time may be
/// meant to tell nothing of its argument, and where a table is read does. One more argument may be an element of a small
/// constant table, <c>gf256_mul(T[k], s0)</c> (#4743): the answers for each of its elements are a row of the one table.
/// </summary>
internal sealed class CppLookupTables : CppMapper {

  /// <summary>The largest argument a table has an element for.</summary>
  private const int Largest = 255;

  /// <summary>The fewest calls a table is made for.</summary>
  private const int Calls = 2;

  /// <summary>The most elements of a constant table that are an argument, each a row of answers.</summary>
  private const int Rows = 16;

  /// <summary>The most steps one evaluation takes, as for O0002.</summary>
  private const long Steps = 10_000;

  /// <summary>The calls one table answers.</summary>
  /// <param name="Function">The function.</param>
  /// <param name="Position">The argument that is no constant.</param>
  /// <param name="Constants">The others, in order.</param>
  /// <param name="Table">The constant table another argument is an element of, or <see langword="null"/>.</param>
  /// <param name="Row">The place of that argument.</param>
  /// <param name="Elements">The elements as the function is given them: a conversion may cut them.</param>
  private readonly record struct Key(string Function, int Position, string Constants, IrModuleConst? Table, int Row, string Elements);

  private readonly Dictionary<IrCall, (IrModuleConst Table, int Width, Key Key)> _tables = new(ReferenceEqualityComparer.Instance);

  /// <summary>The module with such calls written as elements of tables, without the functions that leaves without a call.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The module rebuilt, or itself where it has no such call.</returns>
  public static IrModule Run(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var programs = Programs(module);
    if (programs.Count == 0)
      return module;

    var written = new CppLookupTables();
    var constants = module.Constants.ToList();
    var names = constants.Select(constant => constant.Name).Concat(module.Functions.Select(function => function.Name)).Concat(module.Globals.Select(global => global.Name)).ToHashSet(StringComparer.Ordinal);
    foreach (var calls in new Arguments(module, programs).Found.GroupBy(call => KeyOf(call.Call)!.Value).Where(calls => calls.Key.Table is not null || calls.Sum(call => call.Count) >= Calls)) {
      var width = calls.Max(call => call.Most) + 1;
      if (Table(programs[calls.Key.Function], calls.First().Call, calls.Key, width) is not var (type, values))
        continue;

      var name = string.Join('_', new[] { calls.Key.Function, calls.Key.Table?.Name ?? "", calls.Key.Table is null && calls.Key.Constants.Length == 0 ? "table" : calls.Key.Constants }.Where(part => part.Length > 0));
      var table = new IrModuleConst(Enumerable.Range(1, int.MaxValue).Select(number => number == 1 ? name : $"{name}_{number}").First(names.Add), IrType.Array(type), values);
      constants.Add(table);
      foreach (var (call, _, _) in calls)
        written._tables[call] = (table, width, calls.Key);
    }

    return written._tables.Count == 0 ? module
      : CppOperatorCalls.WithoutEmptied(module, module with { Constants = constants, Functions = [.. module.Functions.Select(function => IrTree.Nodes(function.Body).OfType<IrCall>().Any(written._tables.ContainsKey) ? function with { Body = written.Block(function.Body) } : function)] });
  }

  protected override IrExpr Value(IrExpr expression) => expression is IrCall call && this._tables.TryGetValue(call, out var found)
    ? IrOrigins.Replace(Converted(call.Type, new IrArrayLoad(new IrConstRef(found.Table), this.Index(call, found.Width, found.Key))), call)
    : this.Inside(expression);

  /// <summary>Where the answer of a call is in its table; the arguments are evaluated in their order.</summary>
  private IrExpr Index(IrCall call, int width, Key key) {
    var column = Converted(IrType.I32, Plain(this.Value(call.Arguments[key.Position])));
    if (key.Table is null)
      return column;

    var row = new IrBinary(IrBinaryOp.Multiply, Converted(IrType.I32, Plain(this.Value(ElementOf(call.Arguments[key.Row])!.Index))), new IrConst(IrType.I32, width));
    return key.Row < key.Position ? new IrBinary(IrBinaryOp.Add, row, column) : new IrBinary(IrBinaryOp.Add, column, row);
  }

  private static IrExpr Converted(IrType type, IrExpr value) => value.Type == type ? value : new IrConvert(type, value, IrConversion.Wrap);

  /// <summary>An argument in front of the conversions that keep every value of it.</summary>
  private static IrExpr Plain(IrExpr argument)
    => argument is IrConvert { Operand: { Type: { IsInteger: true, IsEnum: false } } operand } && CppRangeWalk.Covers(argument.Type, operand.Type) ? Plain(operand) : argument;

  /// <summary>The functions a table may be made of, each with the module it is evaluated in: it and what it calls.</summary>
  private static Dictionary<string, IrModule> Programs(IrModule module) {
    // The code of a library stays called: the notices of a package name what is in it.
    var copied = module.Implementations.Select(pair => pair.Function).ToHashSet(StringComparer.Ordinal);
    var functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
    var effects = IrEffectQuery.Of(module);
    var programs = new Dictionary<string, IrModule>(StringComparer.Ordinal);
    foreach (var function in module.Functions.Where(function => IsOfIntegers(function) && !copied.Contains(function.Name) && effects.Function(function.Name).IsPure)) {
      var reached = new List<IrFunction> { function };
      for (var index = 0; index < reached.Count; ++index)
        reached.AddRange(IrTree.Nodes(reached[index].Body).OfType<IrCall>().Select(call => functions[call.Function]).Distinct().Except(reached).ToList());

      var nodes = reached.SelectMany(each => IrTree.Nodes(each.Body)).ToList();
      var statements = reached.SelectMany(each => IrBodies.Statements(each.Body)).ToList();
      // A host may compute a float otherwise than the target.
      if (statements.Any(statement => statement is IrWhile or IrDoWhile or IrFor) && (statements.Any(statement => statement is IrIf or IrSwitch) || nodes.Any(node => node is IrConditional)) && !nodes.Any(node => node.Type.IsFloat))
        programs[function.Name] = new(module.Name, reached, module.Constants) { Types = module.Types };
    }

    return programs;
  }

  private static bool IsOfIntegers(IrFunction function)
    => function.ReturnType is { IsInteger: true, IsEnum: false } && function.Parameters.Count > 0 && function.Parameters.All(parameter => parameter is { IsReference: false, Type: { IsInteger: true, IsEnum: false } });

  /// <summary>The element of a constant table of few integers an argument is, also behind conversions that never fail; <see langword="null"/> for another argument.</summary>
  private static IrArrayLoad? ElementOf(IrExpr argument) => argument switch {
    IrConvert { Contract: IrConversion.Wrap, Type: { IsInteger: true, IsEnum: false } } convert => ElementOf(convert.Operand),
    IrArrayLoad { Type: { IsInteger: true, IsEnum: false }, Array: IrConstRef { Constant.Values.Count: <= Rows } } load => load,
    _ => null
  };

  /// <summary>What an argument that is an element of a table is for one element.</summary>
  private static long Given(IrExpr argument, long element) {
    var value = Host(argument.Type, argument is IrConvert convert ? Given(convert.Operand, element) : element);
    return value is ulong word ? unchecked((long)word) : Convert.ToInt64(value, CultureInfo.InvariantCulture);
  }

  /// <summary>The table that answers a call; <see langword="null"/> where not exactly one argument is no constant and no element of a small table.</summary>
  private static Key? KeyOf(IrCall call) {
    var numbers = call.Arguments.Select(argument => argument is IrConst constant ? IrOperators.Number(constant.Type, constant.Value) : (Int128?)null).ToList();
    var open = Enumerable.Range(0, numbers.Count).Where(index => numbers[index] is null).ToList();
    var row = open.Count == 2 ? open.FindIndex(index => ElementOf(call.Arguments[index]) is not null) : -1;
    if (open.Count != 1 && row < 0)
      return null;

    var constants = string.Join('_', numbers.Where(number => number is not null).Select(number => number!.Value.ToString(CultureInfo.InvariantCulture).Replace('-', 'm')));
    if (row < 0)
      return new(call.Function, open[0], constants, null, 0, "");

    var table = ((IrConstRef)ElementOf(call.Arguments[open[row]])!.Array).Constant;
    return new(call.Function, open[1 - row], constants, table, open[row], string.Join(' ', table.Values.Select(element => Given(call.Arguments[open[row]], element))));
  }

  /// <summary>What a function gives for the first numbers from 0 on, for each element of the other table in turn; <see langword="null"/> where it fails for one or needs too many steps.</summary>
  private static (IrType Type, IReadOnlyList<long> Values)? Table(IrModule program, IrCall call, Key key, int width) {
    var parameters = program.Functions[0].Parameters;
    var arguments = call.Arguments.Select((argument, index) => argument is IrConst constant ? Host(parameters[index].Type, constant.Value) : 0).ToArray();
    var values = new List<Int128>();
    try {
      for (var row = 0; row < (key.Table?.Values.Count ?? 1); ++row) {
        if (key.Table is { } table)
          arguments[key.Row] = Host(parameters[key.Row].Type, Given(call.Arguments[key.Row], table.Values[row]));
        for (var number = 0; number < width; ++number) {
          arguments[key.Position] = Host(parameters[key.Position].Type, number);
          var answer = IrInterpreter.Call(program, call.Function, arguments, Steps)!;
          values.Add(answer is ulong word ? word : Convert.ToInt64(answer, CultureInfo.InvariantCulture));
        }
      }
    } catch (Exception exception) when (exception is IrException or IrBudgetException) {
      // The trap happens where the program has it.
      return null;
    }

    var type = values.Min() < 0 ? call.Type : new[] { IrType.U8, IrType.U16, IrType.U32, IrType.U64 }.First(type => values.Max() <= (ulong)IrOperators.Maximum(type));
    return (type, [.. values.Select(value => unchecked((long)(ulong)value))]);
  }

  /// <summary>A number as the interpreter takes it: a .NET value of exactly its type.</summary>
  private static object Host(IrType type, long number) => type.Kind switch {
    IrTypeKind.I8 => unchecked((sbyte)number),
    IrTypeKind.U8 => unchecked((byte)number),
    IrTypeKind.I16 => unchecked((short)number),
    IrTypeKind.U16 => unchecked((ushort)number),
    IrTypeKind.I32 => unchecked((int)number),
    IrTypeKind.U32 => unchecked((uint)number),
    IrTypeKind.U64 => unchecked((ulong)number),
    _ => number
  };

  /// <summary>The calls of a module whose one argument that is no constant is small enough for a table, each with its largest value and the places it stands in.</summary>
  private sealed class Arguments : CppRangeWalk {

    private static readonly ValueRange _numbers = new(0, Largest);

    private readonly Dictionary<string, IrModule> _programs;

    /// <summary>The calls in the order they are met; one that stands somewhere with a larger argument has no number.</summary>
    private readonly Dictionary<IrCall, (int? Most, int Count)> _calls = new(ReferenceEqualityComparer.Instance);

    public Arguments(IrModule module, Dictionary<string, IrModule> programs) {
      this._programs = programs;
      this.Walk(module, DefaultBudget);
    }

    public IEnumerable<(IrCall Call, int Most, int Count)> Found => this._calls.Where(pair => pair.Value.Most is not null).Select(pair => (pair.Key, pair.Value.Most!.Value, pair.Value.Count));

    protected override void Note(IrExpr node, FactState<ValueRange>? state) {
      if (node is not IrCall call || !this._programs.ContainsKey(call.Function) || KeyOf(call) is not { } key)
        return;

      var range = RangeOf(call.Arguments[key.Position], state);
      // Where nothing ever gets, the argument may be any number.
      int? most = !range.IsEmpty && _numbers.Covers(range) && (key.Table is null || Chooses(ElementOf(call.Arguments[key.Row])!.Index, key.Table, state)) ? (int)range.Max : null;
      this._calls[call] = this._calls.TryGetValue(call, out var known) ? (known.Most is { } before && most is { } now ? int.Max(before, now) : null, known.Count + 1) : (most, 1);
    }

    /// <summary>Whether an index is inside a table and may be more than one: then the call is made for several elements.</summary>
    private static bool Chooses(IrExpr index, IrModuleConst table, FactState<ValueRange>? state)
      => RangeOf(index, state) is { IsEmpty: false } range && range.Min < range.Max && new ValueRange(0, table.Values.Count - 1).Covers(range);

  }

}
