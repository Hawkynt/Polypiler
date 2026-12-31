using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The tables of a module (#3351): the constants, the globals and the variables of a function that hold an
/// array of numbers, truth values or members of an enum written down in the source, and that are only read -
/// an element, the length, a copy from them, a view nobody writes through. C++ keeps such a table as a
/// <c>constexpr std::array</c>, which needs no storage of its own when the program runs and whose length the
/// compiler knows. A table with any other use is an array like every other one.
/// </summary>
internal sealed class CppTables {

  private readonly HashSet<object> _ofModule = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<(string Function, IrLocal Local), int> _ofFunctions = [];

  /// <summary>Finds the tables of a module.</summary>
  /// <param name="module">The module as it is written, its operands in order.</param>
  public CppTables(IrModule module) {
    var uses = new Uses();
    foreach (var global in module.Globals)
      if (global.Initializer is { } initializer)
        uses.Add(IrTree.Nodes(initializer));

    foreach (var function in module.Functions) {
      var nodes = IrTree.Nodes(function.Body).ToList();
      uses.Add(nodes);
      this.AddVariables(function, nodes);
    }

    this._ofModule.UnionWith(module.Constants.Where(constant => constant.Type.IsArray && IsNumber(constant.Type.Element!) && uses.OnlyRead(constant)));
    // A static field is declared in the header, whose types stay as they are.
    var fields = module.Types.OfType<IrClassType>().SelectMany(type => type.StaticFields).ToHashSet<object>(ReferenceEqualityComparer.Instance);
    this._ofModule.UnionWith(module.Globals.Where(global => !fields.Contains(global) && Elements(global.Initializer) is not null && uses.OnlyRead(global)));
  }

  /// <summary>Whether a constant of the module is a table.</summary>
  public bool Holds(IrModuleConst constant) => this._ofModule.Contains(constant);

  /// <summary>Whether a global of the module is a table.</summary>
  public bool Holds(IrGlobal global) => this._ofModule.Contains(global);

  /// <summary>Whether a variable of a function is a table.</summary>
  public bool Holds(string function, IrLocal local) => this._ofFunctions.ContainsKey((function, local));

  /// <summary>Whether an expression names a table.</summary>
  /// <param name="function">The function the expression stands in; empty for the initializer of a global.</param>
  /// <param name="expression">The expression.</param>
  public bool Holds(string function, IrExpr expression) => expression switch {
    IrConstRef reference => this.Holds(reference.Constant),
    IrGlobalRef reference => this.Holds(reference.Global),
    IrLocalRef reference => this.Holds(function, reference.Local),
    _ => false
  };

  /// <summary>The number of elements of the table an expression names; <see langword="null"/> where it names none.</summary>
  /// <param name="function">The function the expression stands in.</param>
  /// <param name="expression">The expression.</param>
  public int? LengthOf(string function, IrExpr expression) => expression switch {
    IrConstRef { Constant: var constant } when this.Holds(constant) => constant.Values.Count,
    IrGlobalRef { Global: var global } when this.Holds(global) => Elements(global.Initializer)!.Count,
    IrLocalRef { Local: var local } when this._ofFunctions.TryGetValue((function, local), out var length) => length,
    _ => null
  };

  /// <summary>The elements of an array the source writes down with a constant for each; <see langword="null"/> for any other value.</summary>
  /// <param name="value">The value.</param>
  public static IReadOnlyList<long>? Elements(IrExpr? value)
    => value is IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } list && IsNumber(list.Type.Element!) && list.Arguments.All(element => element is IrConst)
      ? [.. list.Arguments.Cast<IrConst>().Select(element => element.Value)]
      : null;

  private static bool IsNumber(IrType type) => type.IsEnum || type.IsInteger || type.IsFloat || type.Representation == IrType.Bool;

  private void AddVariables(IrFunction function, IReadOnlyList<IrExpr> nodes) {
    var statements = nodes.OfType<IrLambda>().Select(lambda => lambda.Body).Prepend(function.Body).SelectMany(Statements).ToList();
    var declared = statements.OfType<IrDeclare>().ToLookup(declare => Elements(declare.Initializer) is not null, declare => declare.Local);
    var candidates = declared[true].ToHashSet();
    // Tables of one name in blocks beside each other are told apart by nothing here: each of them has to be one, and the shortest counts.
    candidates.ExceptWith(declared[false]);
    if (candidates.Count == 0)
      return;

    candidates.ExceptWith(CppInPlace.Captured(function.Body));
    candidates.ExceptWith(statements.OfType<IrAssign>().Select(assign => assign.Local));
    candidates.ExceptWith(nodes.OfType<IrBind>().Select(bind => bind.Local));
    var uses = new Uses();
    uses.Add(nodes);
    foreach (var local in candidates)
      if (uses.OnlyRead(local))
        this._ofFunctions[(function.Name, local)] = statements.OfType<IrDeclare>().Where(declare => declare.Local.Equals(local)).Min(declare => Elements(declare.Initializer)!.Count);
  }

  /// <summary>The statements of a block and of the blocks in it, those of a lambda aside.</summary>
  internal static IEnumerable<IrStmt> Statements(IrBlock block)
    => block.Statements.SelectMany(statement => statement is IrBlock inner ? Statements(inner) : IrTree.Blocks(statement).SelectMany(Statements).Prepend(statement));

  /// <summary>How often each place is named, and how often only to read what is in it.</summary>
  private sealed class Uses {

    /// <summary>A variable is the one of its name and type, a constant and a global are themselves.</summary>
    private sealed class ByPlace : IEqualityComparer<object> {

      public static ByPlace Instance { get; } = new();

      public new bool Equals(object? left, object? right) => ReferenceEquals(left, right) || (left is IrLocal local && local.Equals(right));

      public int GetHashCode(object place) => place is IrLocal local ? local.GetHashCode() : RuntimeHelpers.GetHashCode(place);

    }

    private readonly Dictionary<object, (int Named, int Read)> _counts = new(ByPlace.Instance);

    public void Add(IEnumerable<IrExpr> nodes) {
      foreach (var node in nodes) {
        this.Count(node, 1, 0);
        this.Count(ReadBy(node), 0, 1);
        // The load of an element that is stepped is a node of its own, and no read.
        if (node is IrStep { Target: IrArrayLoad stepped })
          this.Count(stepped.Array, 0, -1);
        // Nor is the one of an element passed by reference.
        if (node is IrRef { Place: IrArrayLoad passed })
          this.Count(passed.Array, 0, -1);
      }
    }

    /// <summary>Whether a place is read, and nothing else is done with it. One nobody names is no table, as compilers warn of a constant without a use.</summary>
    public bool OnlyRead(object place) => this._counts.TryGetValue(place, out var count) && count.Named == count.Read;

    private void Count(IrExpr? expression, int named, int read) {
      object? place = expression switch {
        IrConstRef reference => reference.Constant,
        IrGlobalRef reference => reference.Global,
        IrLocalRef reference => reference.Local,
        _ => null
      };
      if (place is null)
        return;

      var count = this._counts.GetValueOrDefault(place);
      this._counts[place] = (count.Named + named, count.Read + read);
    }

    private static IrExpr? ReadBy(IrExpr node) => node switch {
      IrArrayLoad load => load.Array,
      IrArrayLength length => length.Array,
      IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy } copy => copy.Arguments[0],
      IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Type.Kind: IrTypeKind.ReadOnlySpan or IrTypeKind.ReadOnlyMemory } view => view.Arguments[0],
      _ => null
    };

  }

}
