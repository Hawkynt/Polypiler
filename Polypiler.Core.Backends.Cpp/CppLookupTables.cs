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
/// meant to tell nothing of its argument, and where a table is read does.
/// </summary>
internal sealed class CppLookupTables : CppMapper {

  /// <summary>The largest argument a table has an element for.</summary>
  private const int Largest = 255;

  /// <summary>The fewest calls a table is made for.</summary>
  private const int Calls = 2;

  /// <summary>The most steps one evaluation takes, as for O0002.</summary>
  private const long Steps = 10_000;

  /// <summary>The calls one table answers.</summary>
  /// <param name="Function">The function.</param>
  /// <param name="Position">The argument that is no constant.</param>
  /// <param name="Constants">The others, in order.</param>
  private readonly record struct Key(string Function, int Position, string Constants);

  private readonly Dictionary<IrCall, (IrModuleConst Table, int Position)> _tables = new(ReferenceEqualityComparer.Instance);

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
    foreach (var calls in new Arguments(module, programs).Found.GroupBy(call => KeyOf(call.Call)!.Value).Where(calls => calls.Sum(call => call.Count) >= Calls)) {
      if (Table(programs[calls.Key.Function], calls.First().Call, calls.Key.Position, calls.Max(call => call.Most)) is not var (type, values))
        continue;

      var name = $"{calls.Key.Function}_{(calls.Key.Constants.Length == 0 ? "table" : calls.Key.Constants)}";
      var table = new IrModuleConst(Enumerable.Range(1, int.MaxValue).Select(number => number == 1 ? name : $"{name}_{number}").First(names.Add), IrType.Array(type), values);
      constants.Add(table);
      foreach (var (call, _, _) in calls)
        written._tables[call] = (table, calls.Key.Position);
    }

    return written._tables.Count == 0 ? module
      : CppOperatorCalls.WithoutEmptied(module, module with { Constants = constants, Functions = [.. module.Functions.Select(function => IrTree.Nodes(function.Body).OfType<IrCall>().Any(written._tables.ContainsKey) ? function with { Body = written.Block(function.Body) } : function)] });
  }

  protected override IrExpr Value(IrExpr expression) => expression is IrCall call && this._tables.TryGetValue(call, out var found)
    ? IrOrigins.Replace(Converted(call.Type, new IrArrayLoad(new IrConstRef(found.Table), Converted(IrType.I32, Plain(this.Value(call.Arguments[found.Position]))))), call)
    : this.Inside(expression);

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

  /// <summary>The table that answers a call; <see langword="null"/> where not exactly one argument is no constant.</summary>
  private static Key? KeyOf(IrCall call) {
    var others = call.Arguments.Select((argument, index) => (Number: argument is IrConst constant ? IrOperators.Number(constant.Type, constant.Value) : (Int128?)null, Index: index)).ToList();
    return others.Count(other => other.Number is null) == 1
      ? new(call.Function, others.Single(other => other.Number is null).Index, string.Join('_', others.Where(other => other.Number is not null).Select(other => other.Number!.Value.ToString(CultureInfo.InvariantCulture).Replace('-', 'm'))))
      : null;
  }

  /// <summary>What a function gives for every number from 0 on; <see langword="null"/> where it fails for one or needs too many steps.</summary>
  private static (IrType Type, IReadOnlyList<long> Values)? Table(IrModule program, IrCall call, int position, int most) {
    var parameters = program.Functions[0].Parameters;
    var arguments = call.Arguments.Select((argument, index) => index == position ? 0 : Host(parameters[index].Type, ((IrConst)argument).Value)).ToArray();
    var values = new List<Int128>();
    try {
      for (var number = 0; number <= most; ++number) {
        arguments[position] = Host(parameters[position].Type, number);
        var answer = IrInterpreter.Call(program, call.Function, arguments, Steps)!;
        values.Add(answer is ulong word ? word : Convert.ToInt64(answer, CultureInfo.InvariantCulture));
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
      int? most = !range.IsEmpty && _numbers.Covers(range) ? (int)range.Max : null;
      this._calls[call] = this._calls.TryGetValue(call, out var known) ? (known.Most is { } before && most is { } now ? int.Max(before, now) : null, known.Count + 1) : (most, 1);
    }

  }

}
