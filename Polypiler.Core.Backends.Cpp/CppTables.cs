using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The tables of a module (#3351): the constants, the globals and the variables of a function that hold an
/// array or a list of numbers, truth values or members of an enum written down in the source, and that are only read -
/// an element, a word of its bytes (#4714), the length, a search (#4541), a copy from them, a view nobody writes through, which a parameter or a variable may be (<see cref="CppTableViews"/>). C++ keeps such a table as a
/// <c>constexpr std::array</c>, which needs no storage of its own when the program runs and whose length the
/// compiler knows. So does it an array of rows of one length (#4532), whose rows are read the same way, also by
/// a variable that is a reference to one (<see cref="CppRowReferences"/>). A table with any other use is an array
/// like every other one.
/// </summary>
internal sealed class CppTables {

  /// <summary>The number of elements of each table, and of the rows in it, those of the innermost ones last.</summary>
  private readonly Dictionary<object, IReadOnlyList<int>> _ofModule = new(ReferenceEqualityComparer.Instance);
  private readonly Dictionary<(string Function, IrLocal Local), IReadOnlyList<int>> _ofFunctions = [];

  /// <summary>The same of the variables that are references to a row of a table.</summary>
  private readonly Dictionary<(string Function, IrLocal Local), IReadOnlyList<int>> _rows = [];

  /// <summary>The functions with a parameter that is a table of rows.</summary>
  private readonly HashSet<string> _taking;

  /// <summary>Finds the tables of a module.</summary>
  /// <param name="module">The module as it is written, its operands in order.</param>
  public CppTables(IrModule module) {
    this.Rows = new(module);
    var parameters = new CppTableParameters(module).Given;
    while (!this.Find(module, parameters)) {
      this._ofModule.Clear();
      this._ofFunctions.Clear();
      this._rows.Clear();
    }

    this._taking = [.. parameters.Keys.Select(parameter => parameter.Function)];
  }

  /// <summary>Finds the tables where parameters are tables of rows, and leaves out those that are none.</summary>
  /// <param name="module">The module.</param>
  /// <param name="parameters">The parameters, with what they are given.</param>
  /// <returns>Whether each of them is one; where not, a table one of the others is given may be none either.</returns>
  private bool Find(IrModule module, Dictionary<(string Function, IrLocal Local), List<(string Function, IrExpr Value)>> parameters) {
    var uses = new Uses();
    foreach (var global in module.Globals)
      if (global.Initializer is { } initializer)
        uses.Add(IrTree.Nodes(initializer));

    var passed = parameters.Values.SelectMany(given => given).ToLookup(given => given.Function, given => given.Value);
    var written = new HashSet<(string Function, IrLocal Local)>();
    var references = module.Functions.Select(function => this.AddFunction(function, uses, passed[function.Name], [.. parameters.Keys.Where(parameter => parameter.Function == function.Name).Select(parameter => parameter.Local)], written)).ToList();
    foreach (var constant in module.Constants)
      if (constant.Type.IsArray && IsNumber(constant.Type.Element!) && uses.OnlyRead(constant))
        this._ofModule[constant] = [constant.Values.Count];
    // A static field is declared in the header, whose types stay as they are.
    var fields = module.Types.OfType<IrClassType>().SelectMany(type => type.StaticFields).ToHashSet<object>(ReferenceEqualityComparer.Instance);
    foreach (var global in module.Globals)
      if (!fields.Contains(global) && Lengths(global.Initializer) is { } lengths && uses.OnlyRead(global))
        this._ofModule[global] = lengths;

    int known;
    do {
      known = this._ofFunctions.Count;
      foreach (var (function, local, row) in references.SelectMany(found => found))
        if (this.LengthsOf(function, row) is { } lengths)
          this._rows[(function, local)] = lengths;
      // A parameter may be given the one of the function that calls.
      foreach (var (parameter, given) in parameters)
        if (given.Count > 0 && !written.Contains(parameter) && this.LengthsOf(given[0].Function, given[0].Value) is { } lengths
            && given.All(other => this.LengthsOf(other.Function, other.Value) is { } others && others.SequenceEqual(lengths)))
          this._ofFunctions[parameter] = lengths;
    } while (this._ofFunctions.Count > known);

    var none = parameters.Keys.Where(parameter => !this._ofFunctions.ContainsKey(parameter)).ToList();
    none.ForEach(parameter => parameters.Remove(parameter));
    return none.Count == 0;
  }

  /// <summary>The variables of the module that are references to a row.</summary>
  public CppRowReferences Rows { get; }

  /// <summary>Whether a constant of the module is a table.</summary>
  public bool Holds(IrModuleConst constant) => this._ofModule.ContainsKey(constant);

  /// <summary>Whether a global of the module is a table.</summary>
  public bool Holds(IrGlobal global) => this._ofModule.ContainsKey(global);

  /// <summary>Whether a variable of a function is a table.</summary>
  public bool Holds(string function, IrLocal local) => this._ofFunctions.ContainsKey((function, local));

  /// <summary>The number of elements of a table of rows a parameter is given, and of the rows in it; <see langword="null"/> for any other parameter.</summary>
  public IReadOnlyList<int>? LengthsOf(string function, IrLocal parameter) => this._ofFunctions.GetValueOrDefault((function, parameter));

  /// <summary>Whether a parameter of a function is a table of rows.</summary>
  /// <param name="function">The name of the function.</param>
  public bool Takes(string function) => this._taking.Contains(function);

  /// <summary>Whether an expression names a table or a row of one.</summary>
  /// <param name="function">The function the expression stands in; empty for the initializer of a global.</param>
  /// <param name="expression">The expression.</param>
  public bool Holds(string function, IrExpr expression) => this.LengthsOf(function, expression) is not null;

  /// <summary>The number of elements of the table or the row an expression names; <see langword="null"/> where it names none.</summary>
  /// <param name="function">The function the expression stands in.</param>
  /// <param name="expression">The expression.</param>
  public int? LengthOf(string function, IrExpr expression) => this.LengthsOf(function, expression)?[0];

  private IReadOnlyList<int>? LengthsOf(string function, IrExpr expression) => expression switch {
    IrConstRef reference => this._ofModule.GetValueOrDefault(reference.Constant),
    IrGlobalRef reference => this._ofModule.GetValueOrDefault(reference.Global),
    IrLocalRef reference => this._ofFunctions.GetValueOrDefault((function, reference.Local)) ?? this._rows.GetValueOrDefault((function, reference.Local)),
    _ => HolderOf(expression) is { } holder && this.LengthsOf(function, holder) is { } lengths ? [.. lengths.Skip(1)] : null
  };

  /// <summary>The elements of an array or a list the source writes down with a constant for each; <see langword="null"/> for any other value.</summary>
  /// <param name="value">The value.</param>
  public static IReadOnlyList<long>? Elements(IrExpr? value)
    => Listed(value) is { } elements && IsNumber(value!.Type.Element!) && elements.All(element => element is IrConst)
      ? [.. elements.Cast<IrConst>().Select(element => element.Value)]
      : null;

  /// <summary>The elements or rows of an array or a list the source writes down; <see langword="null"/> for any other value.</summary>
  /// <param name="value">The value.</param>
  public static IReadOnlyList<IrExpr>? Listed(IrExpr? value) => value switch {
    IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } array => array.Arguments,
    IrCollection { Op: IrCollectionOp.ListOf } list => list.Arguments,
    IrCollection { Op: IrCollectionOp.ListFromArray, Arguments: [IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } elements] } => elements.Arguments,
    _ => null
  };

  /// <summary>What a row is read from; <see langword="null"/> for what is no row.</summary>
  internal static IrExpr? HolderOf(IrExpr? expression) => expression is { Type: { IsArray: true } or { IsList: true } } ? LoadedFrom(expression) : null;

  /// <summary>The array or the list an element is read from; <see langword="null"/> for what is no element of one.</summary>
  private static IrExpr? LoadedFrom(IrExpr? expression) => expression switch {
    IrArrayLoad load => load.Array,
    IrCollection { Op: IrCollectionOp.ListGet, Arguments: [var list, _] } => list,
    _ => null
  };

  /// <summary>
  /// The number of elements of an array or a list the source writes down, and of the rows in it, which are all of one length;
  /// <see langword="null"/> for any other value.
  /// </summary>
  internal static IReadOnlyList<int>? Lengths(IrExpr? value) {
    if (Elements(value) is { } elements)
      return [elements.Count];
    if (Listed(value) is not [var first, ..] rows || Lengths(first) is not { } inner)
      return null;

    return rows.All(row => Lengths(row) is { } others && others.SequenceEqual(inner)) ? [rows.Count, .. inner] : null;
  }

  private static bool IsNumber(IrType type) => type.IsEnum || type.IsInteger || type.IsFloat || type.Representation == IrType.Bool;

  /// <summary>Counts the uses of a function and finds the tables among its variables.</summary>
  /// <returns>The variables that are references to a row of an array and only read it, each behind those its row is in.</returns>
  /// <param name="function">The function.</param>
  /// <param name="ofModule">The counts of the module, to add to.</param>
  /// <param name="passed">What the function gives to parameters that only read it.</param>
  /// <param name="parameters">Its own parameters that may be tables.</param>
  /// <param name="written">Takes those with another use than to be read.</param>
  private List<(string Function, IrLocal Local, IrExpr Row)> AddFunction(IrFunction function, Uses ofModule, IEnumerable<IrExpr> passed, IReadOnlyList<IrLocal> parameters, HashSet<(string Function, IrLocal Local)> written) {
    var nodes = IrTree.Nodes(function.Body).ToList();
    ofModule.Add(nodes);
    var statements = nodes.OfType<IrLambda>().Select(lambda => lambda.Body).Prepend(function.Body).SelectMany(Statements).ToList();
    var declares = statements.OfType<IrDeclare>().ToList();
    var uses = new Uses();
    uses.Add(nodes);
    foreach (var table in passed) {
      uses.AddRead(table);
      ofModule.AddRead(table);
    }

    // The row of a row is declared behind it: what it is read by is known first.
    var references = new List<(string Function, IrLocal Local, IrExpr Row)>();
    foreach (var local in Enumerable.Reverse(declares).Select(declare => declare.Local))
      if (this.Rows.Of(function.Name, local) is { } row && uses.OnlyRead(local)) {
        uses.AddRead(row);
        ofModule.AddRead(row);
        references.Add((function.Name, local, row));
      }

    references.Reverse();
    written.UnionWith(parameters.Where(parameter => !uses.OnlyRead(parameter)).Select(parameter => (function.Name, parameter)));
    var declared = declares.ToLookup(declare => Lengths(declare.Initializer) is not null, declare => declare.Local);
    var candidates = declared[true].ToHashSet();
    // Tables of one name in blocks beside each other are told apart by nothing here: each of them has to be one, and the shortest counts.
    candidates.ExceptWith(declared[false]);
    if (candidates.Count == 0)
      return references;

    candidates.ExceptWith(CppInPlace.Captured(function.Body));
    candidates.ExceptWith(statements.OfType<IrAssign>().Select(assign => assign.Local));
    candidates.ExceptWith(nodes.OfType<IrBind>().Select(bind => bind.Local));
    foreach (var local in candidates)
      if (uses.OnlyRead(local))
        this._ofFunctions[(function.Name, local)] = declares.Where(declare => declare.Local.Equals(local)).Select(declare => Lengths(declare.Initializer)!)
          .Aggregate((one, other) => [.. one.Zip(other, Math.Min)]);
    return references;
  }

  /// <summary>The statements of a block and of the blocks in it, those of a lambda aside.</summary>
  internal static IEnumerable<IrStmt> Statements(IrBlock block)
    => block.Statements.SelectMany(statement => statement is IrBlock inner ? Statements(inner) : IrTree.Blocks(statement).SelectMany(Statements).Prepend(statement));

  /// <summary>How often each place, or a row in it, is named, and how often only to read what is in it.</summary>
  internal sealed class Uses {

    /// <summary>A variable is the one of its name and type, a constant and a global are themselves.</summary>
    private sealed class ByPlace : IEqualityComparer<object> {

      public static ByPlace Instance { get; } = new();

      public new bool Equals(object? left, object? right) => ReferenceEquals(left, right) || (left is IrLocal local && local.Equals(right));

      public int GetHashCode(object place) => place is IrLocal local ? local.GetHashCode() : RuntimeHelpers.GetHashCode(place);

    }

    private readonly Dictionary<object, (int Named, int Read)> _counts;

    public Uses() => this._counts = new(ByPlace.Instance);

    /// <summary>The same counts, to go on with.</summary>
    public Uses(Uses other) => this._counts = new(other._counts, ByPlace.Instance);

    /// <summary>Adds the counts of a part of the module.</summary>
    public void Add(Uses other) {
      foreach (var (place, (named, read)) in other._counts)
        this.Add(place, named, read);
    }

    public void Add(IEnumerable<IrExpr> nodes) {
      foreach (var node in nodes) {
        this.Count(node, 1, 0);
        this.Count(ReadBy(node), 0, 1);
        // The load of an element that is stepped is a node of its own, and no read.
        if (node is IrStep stepped)
          this.Count(LoadedFrom(stepped.Target), 0, -1);
        // Nor is the one of an element passed by reference.
        if (node is IrRef passed)
          this.Count(LoadedFrom(passed.Place), 0, -1);
      }
    }

    /// <summary>Counts a variable that is a reference to a row, and only read, as a read of it.</summary>
    public void AddRead(IrExpr row) => this.Count(row, 0, 1);

    /// <summary>Whether a place is read, and nothing else is done with it. One nobody names is no table, as compilers warn of a constant without a use.</summary>
    public bool OnlyRead(object place) => this._counts.TryGetValue(place, out var count) && count.Named == count.Read;

    private void Count(IrExpr? expression, int named, int read) {
      while (HolderOf(expression) is { } holder)
        expression = holder;
      object? place = expression switch {
        IrConstRef reference => reference.Constant,
        IrGlobalRef reference => reference.Global,
        IrLocalRef reference => reference.Local,
        _ => null
      };
      if (place is not null)
        this.Add(place, named, read);
    }

    private void Add(object place, int named, int read) {
      var count = this._counts.GetValueOrDefault(place);
      this._counts[place] = (count.Named + named, count.Read + read);
    }

    private static IrExpr? ReadBy(IrExpr node) => node switch {
      IrArrayLength length => length.Array,
      IrCollection {
        Op: IrCollectionOp.ListCount or IrCollectionOp.ListContains or IrCollectionOp.ListIndexOfEquals or IrCollectionOp.ListIndexOfStrict or IrCollectionOp.ListIncludesSameValueZero
      } looking => looking.Arguments[0],
      IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy } copy => copy.Arguments[0],
      // A word of its bytes; a list is named in a copy, which the writer leaves out (CppWordCalls).
      IrIntrinsic { Op: IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig } load => load.Arguments[0] is IrCollection { Op: IrCollectionOp.ListCopyToArray, Arguments: [var list] } ? list : load.Arguments[0],
      IrIntrinsic { Op: IrIntrinsicOp.ViewOf, Type.Kind: IrTypeKind.ReadOnlySpan or IrTypeKind.ReadOnlyMemory } view => view.Arguments[0],
      _ => LoadedFrom(node)
    };

  }

}
