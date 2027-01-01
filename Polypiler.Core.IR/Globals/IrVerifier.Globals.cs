using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

public static partial class IrVerifier {

  /// <summary>
  /// Checks the globals of a module: each under a name of its own, of a truth value, a number, a string
  /// or an array of them (never a view, which lives on the stack), an array with an initializer, and
  /// every initializer static - well-typed, of the global's type, naming only globals declared before
  /// it, and built of nothing but constants, operators, new arrays, listed arrays, operations of
  /// strings and calls of pure functions.
  /// </summary>
  /// <returns>The globals the functions may name.</returns>
  private static HashSet<IrGlobal> Globals(
    IrModule module,
    HashSet<string> names,
    Dictionary<string, IrFunction> functions,
    HashSet<IrModuleConst> constants,
    TypeTable types,
    List<Diagnostic> diagnostics) {
    var earlier = new HashSet<IrGlobal>(ReferenceEqualityComparer.Instance);
    if (module.Globals.Count == 0)
      return earlier;

    var impure = Impure(module);
    // The body of a member is reached through its class, never by a call of an initializer.
    impure.UnionWith(module.Types.OfType<IrClassType>().SelectMany(type => type.Functions));
    foreach (var global in module.Globals) {
      void Require(bool holds, string message) {
        if (!holds)
          diagnostics.Add(Error(global.Name, message));
      }

      Require(names.Add(global.Name), "the module declares the name twice");
      var element = global.Type.Element ?? global.Type;
      // A reference - an object, a collection - holds what the initializer of the module puts there (#1365).
      Require(global.Type.IsStorable && !element.IsStruct && !global.Type.IsView && !global.Type.IsMemory && (!element.IsObject || global.Type.IsObject || global.Type.IsCollection), $"a global of the type {global.Type}");
      Require(element.EnumType is not { } named || types.Declares(named), $"the type {element} is not among the types of the module");
      foreach (var problem in IrUnions.Problems(global.Type))
        Require(false, problem);
      if (global.Initializer is not { } initializer) {
        Require(!global.Type.IsArray && !global.Type.IsString, $"{(global.Type.IsArray ? "an array" : "a string")} global without an initializer");
      } else {
        var check = new FunctionCheck(new IrFunction(global.Name, false, global.Type, [], [], new IrBlock([])), functions, constants, types, diagnostics) {
          Globals = new HashSet<IrGlobal>(earlier, ReferenceEqualityComparer.Instance)
        };
        check.Initializer(initializer, global.Type);
        foreach (var node in IrTree.Nodes(initializer).Where(node => !IsStatic(node, impure)).Take(1))
          Require(false, node is IrCall call
            ? $"the initializer calls '{call.Function}', which reads or writes a global"
            : $"the initializer holds a {node.GetType().Name}, which is not static");
      }

      earlier.Add(global);
    }

    return earlier;
  }

  /// <summary>
  /// Whether every node of an expression may stand in the initializer of a global, as far as its kind goes: a call is
  /// taken as static here, since only the module knows which functions read or write a global (<see cref="Impure"/>).
  /// </summary>
  /// <param name="initializer">The expression.</param>
  /// <returns>Whether a global may be initialized with it, given that the functions it calls are pure.</returns>
  public static bool IsStaticInitializer(IrExpr initializer) {
    ArgumentNullException.ThrowIfNull(initializer);
    return IrTree.Nodes(initializer).All(node => IsStatic(node, []));
  }

  /// <summary>Whether a node may stand in the initializer of a global.</summary>
  private static bool IsStatic(IrExpr node, HashSet<string> impure) => node switch {
    IrConst or IrBigConst or IrStrConst or IrNull or IrNone or IrConstRef or IrGlobalRef or IrUnary or IrBinary or IrConvert or IrConditional or IrNewArray or IrVariantOf or IrVariantTagOf or IrVariantValue or IrUnionOf or IrUnionTagOf or IrUnionValue => true,
    // A numeric operation - Floor, Min, RotateLeft, … - computes from its operands alone, as a binary does (#2413).
    IrIntrinsic intrinsic => intrinsic.Op == IrIntrinsicOp.ArrayOf || intrinsic.Op is >= IrIntrinsicOp.Abs and <= IrIntrinsicOp.ModEuclid || StringOperations.IsString(intrinsic.Op) || Strings.StringOpcodes.Handles(intrinsic) || NumberTextOperations.IsNumberText(intrinsic.Op) || EnumOperations.IsEnum(intrinsic.Op)
      || RegexOperations.IsRegex(intrinsic.Op),
    // A new collection, empty or of static elements, observes nothing (#1365); an element or the count of a list
    // reads a global declared before, which no function has changed yet (#2377).
    IrCollection collection => IrCollections.Constructs(collection.Op) || collection.Op is IrCollectionOp.ListGet or IrCollectionOp.ListCount,
    IrCall call => !impure.Contains(call.Function),
    _ => false
  };

  /// <summary>
  /// The functions of a module that read or write a global, directly or through a function they call:
  /// the least fixed point over the calls.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <returns>The names of those functions.</returns>
  public static HashSet<string> Impure(IrModule module)
    => [.. GlobalsReached(module).Where(function => function.Value.Count > 0).Select(function => function.Key)];

  /// <summary>
  /// The globals each function of a module reads or writes, directly or through a function it calls (#2652): the least fixed point
  /// over the calls. A function that reaches none has an empty set.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <returns>The names of the globals by the name of the function.</returns>
  public static Dictionary<string, HashSet<string>> GlobalsReached(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    var reached = module.Functions.GroupBy(function => function.Name).ToDictionary(named => named.Key, named => named.SelectMany(function => IrTree.Nodes(function.Body).OfType<IrGlobalRef>()
      .Select(reference => reference.Global.Name).Concat(Statements(function.Body).OfType<IrGlobalAssign>().Select(assignment => assignment.Global.Name))).ToHashSet());
    var calls = module.Functions.Select(function => (function.Name, Callees: IrTree.Nodes(function.Body).Select(Callee).OfType<string>().Where(reached.ContainsKey).Distinct().ToList())).ToList();
    for (var changed = true; changed;) {
      changed = false;
      foreach (var (name, callees) in calls)
        foreach (var callee in callees)
          if (!reached[callee].IsSubsetOf(reached[name])) {
            reached[name].UnionWith(reached[callee]);
            changed = true;
          }
    }

    return reached;
  }

  /// <summary>The function a node calls: of a call, a method call or a new object; <see langword="null"/> for any other node.</summary>
  private static string? Callee(IrExpr node) => node switch {
    IrCall call => call.Function,
    IrMethodCall call => call.Method.Function,
    IrNew creation => creation.Constructor.Function,
    _ => null
  };

  /// <summary>Every statement within a statement, the statement first, those in the bodies of its block values included.</summary>
  private static IEnumerable<IrStmt> Statements(IrStmt statement)
    => (statement is IrBlock block ? block.Statements : IrTree.Blocks(statement).SelectMany(nested => nested.Statements)
      .Concat(IrTree.Expressions(statement).SelectMany(IrTree.Nodes).OfType<IrBlockValue>().SelectMany(value => value.Body.Statements)))
      .SelectMany(Statements).Prepend(statement);

  private sealed partial class FunctionCheck {

    /// <summary>Checks the initializer of a global as an expression of the global's type.</summary>
    public void Initializer(IrExpr initializer, IrType type) => this.Value(initializer, type, "the initializer");

  }

}
