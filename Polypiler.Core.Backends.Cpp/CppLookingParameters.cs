using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// The parameters that only look into the container they are given (#4089): their function works with the elements where
/// they are, or passes the container on to such a parameter, and never gives it a second name that outlives the call.
/// They are the largest set with this property, so functions that call each other may be in it. The methods of a slot
/// look alike, as C++ passes their parameters alike.
/// </summary>
internal sealed class CppLookingParameters {

  private readonly CppCalledWrites _calls;

  /// <summary>The functions whose bodies are known, and the methods that have none and never run.</summary>
  private readonly HashSet<string> _known;

  /// <summary>The parameters that may keep their container, or are given another one.</summary>
  private readonly HashSet<(string Function, int Parameter)> _keeps = [];

  /// <summary>Finds the parameters of a module.</summary>
  /// <param name="module">The module as it is written.</param>
  /// <param name="calls">What its calls run.</param>
  public CppLookingParameters(IrModule module, CppCalledWrites calls) {
    this._calls = calls;
    var methods = module.Types.OfType<IrClassType>().SelectMany(type => type.Methods).ToList();
    this._known = [
      .. module.Functions.Select(function => function.Name),
      .. methods.Where(method => method.Dispatch == IrDispatch.Abstract).Select(method => method.Function)
    ];

    var passes = new List<((string Function, int Parameter) From, (string Function, int Parameter) To)>();
    foreach (var function in module.Functions) {
      // The body of an iterator or of an asynchronous function runs after the call.
      var isLater = function.IsAsync || IrSequences.IsIterator(function);
      HashSet<IrLocal> given = [.. Given(function.Body), .. CppInPlace.Captured(function.Body)];
      foreach (var (index, parameter) in function.Parameters.Index().Where(parameter => CppForm.IsContainer(parameter.Item.Type)))
        if (isLater || parameter.IsReference || given.Contains(parameter) || this.Passes(function.Body, parameter) is not { } passed)
          this._keeps.Add((function.Name, index));
        else
          passes.AddRange(passed.Select(to => ((function.Name, index), to)));
    }

    var givers = passes.ToLookup(pass => pass.To, pass => pass.From);
    var slots = methods.SelectMany(method => method.Implements.Append(method.Root).Select(slot => (Slot: slot.Function, Method: method.Function)))
      .SelectMany(pair => new[] { pair, (Slot: pair.Method, Method: pair.Slot) }).ToLookup(pair => pair.Slot, pair => pair.Method);
    var open = new Queue<(string Function, int Parameter)>(this._keeps);
    while (open.TryDequeue(out var kept))
      foreach (var other in givers[kept].Concat(slots[kept.Function].Select(function => (Function: function, kept.Parameter))).Where(this._keeps.Add))
        open.Enqueue(other);
  }

  /// <summary>Whether everything that names a variable works with the elements of its container where they are, in the statements and in what they call.</summary>
  /// <param name="block">The statements.</param>
  /// <param name="local">The variable.</param>
  public bool OnlyLooks(IrBlock block, IrLocal local) => this.Passes(block, local) is { } passed && !passed.Any(this._keeps.Contains);

  /// <summary>The variables a block gives a value, by whatever does it.</summary>
  /// <param name="block">The block.</param>
  public static IEnumerable<IrLocal> Given(IrBlock block) => [
    .. CppInPlace.Statements(block).SelectMany(statement => statement switch {
      IrDeclare { Local: var local } => [local],
      IrAssign { Local: var local } => [local],
      IrUsing { Resource: var local } => [local],
      IrForEachSequence { Element: var local } => [local],
      IrForEachCollection loop => new[] { loop.Element, loop.Value }.OfType<IrLocal>(),
      _ => Enumerable.Empty<IrLocal>()
    }),
    .. IrTree.Nodes(block).Select(node => node switch {
      IrBind { Local: var local } => local,
      IrRef { Place: IrLocalRef { Local: var local } } => local,
      _ => null
    }).OfType<IrLocal>()
  ];

  /// <summary>The parameters a variable is passed to, or <see langword="null"/> where something else than a look or a known function names it.</summary>
  private List<(string Function, int Parameter)>? Passes(IrBlock block, IrLocal local) {
    var nodes = IrTree.Nodes(block).ToList();
    var passed = nodes.SelectMany(this.Arguments).Where(argument => Names(argument.Value, local)).ToList();
    var looks = nodes.SelectMany(LookedInto).Concat(CppInPlace.Statements(block).SelectMany(LookedInto)).Concat(Shown(block)).Count(node => Names(node, local));
    return nodes.Count(node => Names(node, local)) == looks + passed.Count ? [.. passed.SelectMany(argument => argument.To)] : null;
  }

  /// <summary>The containers of the views a block declares and only reads: such a view ends with the block.</summary>
  private static IEnumerable<IrExpr> Shown(IrBlock block) => CppInPlace.Statements(block).OfType<IrDeclare>()
    .Where(declare => declare is { Local.Type.Kind: IrTypeKind.ReadOnlySpan, Initializer: not null } && CppReadSlices.OnlyRead(block, declare.Local))
    .SelectMany(declare => ViewsIn(declare.Initializer!)).Select(view => view.Arguments[0]);

  /// <summary>The read-only views of containers a value is made of: itself, or what the function that makes it is given.</summary>
  private static IEnumerable<IrIntrinsic> ViewsIn(IrExpr value) => (value is IrCall call ? call.Arguments : [value]).SelectMany(CppReadViews.Views)
    .Where(view => view.Op == IrIntrinsicOp.ViewOf && CppReadViews.IsReadOnly(view.Type));

  private static bool Names(IrExpr node, IrLocal local) => node is IrLocalRef { Local: var named } && named == local;

  /// <summary>The arguments of a call of functions that are known, each with the parameters it may be given to.</summary>
  private IEnumerable<(IrExpr Value, IEnumerable<(string Function, int Parameter)> To)> Arguments(IrExpr node) {
    var (arguments, called, first) = node switch {
      IrCall call => (call.Arguments, [call.Function], 0),
      IrNew creation => (creation.Arguments, [creation.Constructor.Function], 1),
      IrMethodCall call => (call.Arguments, [.. this._calls.Selected(call)], call.Target is null ? 0 : 1),
      _ => ((IReadOnlyList<IrExpr>)[], (List<string>)[], 0)
    };
    return called.All(this._known.Contains) ? arguments.Select((value, index) => (value, called.Select(function => (function, index + first)))) : [];
  }

  private static IEnumerable<IrExpr> LookedInto(IrStmt statement) => statement switch {
    IrStore store => [store.Array],
    IrForEachCollection loop => [loop.Collection],
    _ => []
  };

  private static IEnumerable<IrExpr> LookedInto(IrExpr node) => node switch {
    IrArrayLoad load => [load.Array],
    IrArrayLength length => [length.Array],
    IrIsNull test => [test.Value],
    IrCollection { Op: not IrCollectionOp.ListOf, Arguments: [var collection, ..] } => [collection],
    IrIntrinsic { Op: IrIntrinsicOp.ArrayCopy } copy => [copy.Arguments[0], copy.Arguments[2]],
    IrIntrinsic { Op: IrIntrinsicOp.ArrayFill or IrIntrinsicOp.ArrayClear or IrIntrinsicOp.LoadLittle or IrIntrinsicOp.LoadBig or IrIntrinsicOp.StoreLittle or IrIntrinsicOp.StoreBig } work => [work.Arguments[0]],
    // A view that ends with the operation that reads it.
    IrIntrinsic operation => CppReadViews.Read(operation).Where(view => view.Op == IrIntrinsicOp.ViewOf).Select(view => view.Arguments[0]),
    _ => []
  };

}
