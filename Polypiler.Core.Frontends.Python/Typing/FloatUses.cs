using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Resolution;

namespace Polypiler.Core.Frontends.Python.Typing;

/// <summary>
/// The parameters whose uses prove them a <c>float</c> (#1742). Python converts an <c>int</c> or a
/// <c>bool</c> operand to <c>float</c>, correctly rounded, wherever it meets a <c>float</c> in
/// <c>+ - * / // % **</c> (Language Reference §6.1). A parameter whose every read is such an operand,
/// its partner a float whatever the arguments are, therefore computes the same typed <c>float</c> as
/// for any <c>int</c> argument. A comparison is no proof, since it compares an <c>int</c> and a
/// <c>float</c> exactly (§6.10.1), and neither is another such parameter: <c>a * b</c> of two
/// <c>int</c>s is an exact product, where two <c>float</c>s round each operand first.
/// </summary>
internal static class FloatUses {

  private sealed record Context(FunctionModel Function, ModuleModel Module, List<(PyNode Node, IReadOnlyList<PyNode> Parents)> Nodes);

  private static readonly HashSet<string> _arithmetic = ["Add", "Sub", "Mult", "Div", "FloorDiv", "Mod", "Pow"];

  /// <summary>The parameters of a function without a hint, a default or a type that its uses prove a <c>float</c>.</summary>
  public static IEnumerable<Variable> Proven(FunctionModel function, ModuleModel module) {
    var body = function.Node.Nodes("body");
    var nodes = body.SelectMany(Tree).ToList();
    foreach (var parameter in function.Parameters.Where(parameter => parameter is { Hint: null, Default: null } && parameter.Type.Kind == PyKind.Unknown)) {
      var reads = nodes.Where(entry => entry.Node.Is("Name") && entry.Node.Text("id") == parameter.Name).ToList();
      if (reads.Count > 0 && reads.All(read => Operand(read.Node, read.Parents, new(function, module, nodes))))
        yield return parameter;
    }
  }

  /// <summary>Whether a read of a parameter is, past any unary sign, an arithmetic operand whose partner is a float.</summary>
  private static bool Operand(PyNode read, IReadOnlyList<PyNode> parents, Context context) {
    var child = read;
    var index = parents.Count - 1;
    while (index >= 0 && parents[index].Is("UnaryOp") && parents[index].Operator() is "USub" or "UAdd")
      child = parents[index--];

    if (index < 0 || !parents[index].Is("BinOp") || !_arithmetic.Contains(parents[index].Operator()))
      return false;

    var operation = parents[index];
    var partner = ReferenceEquals(operation.Node("left"), child) ? operation.Node("right")! : operation.Node("left")!;
    return Float(partner, context, []);
  }

  /// <summary>Whether an expression is a <c>float</c> whatever the arguments of the function are.</summary>
  private static bool Float(PyNode expression, Context context, HashSet<string> visiting) => expression.Kind switch {
    "Constant" => expression.ConstantKind == "float",
    "UnaryOp" => expression.Operator() is "USub" or "UAdd" && Float(expression.Node("operand")!, context, visiting),
    "BinOp" => _arithmetic.Contains(expression.Operator()) && (Float(expression.Node("left")!, context, visiting) || Float(expression.Node("right")!, context, visiting)),
    "Call" => expression.Node("func") is { Kind: "Name" } callee && callee.Text("id") == "float" && ScopeResolver.Resolve(context.Function, context.Module, "float") == Binding.BuiltIn,
    "Name" => Local(expression.Text("id")!, context, visiting),
    _ => false
  };

  /// <summary>
  /// Whether a name is a <c>float</c>: a parameter hinted <c>float</c>, or a local every binding of
  /// which is a plain assignment of a float.
  /// </summary>
  private static bool Local(string name, Context context, HashSet<string> visiting) {
    if (context.Function.Parameters.FirstOrDefault(parameter => parameter.Name == name) is { } parameter)
      return parameter.Hint is not null && parameter.Type.Kind == PyKind.Float;

    if (!visiting.Add(name))
      return false;

    var stores = context.Nodes.Where(entry => entry.Node.Is("Name") && entry.Node.Text("id") == name && entry.Node.Node("ctx")?.Kind == "Store").ToList();
    var proven = stores.Count > 0 && stores.All(store => store.Parents is [.., var statement] && Assigned(statement, store.Node) is { } value && Float(value, context, visiting));
    visiting.Remove(name);
    return proven;
  }

  /// <summary>The value an <c>x = value</c> or <c>x: T = value</c> assigns to its one name target; <see langword="null"/> for any other binding.</summary>
  private static PyNode? Assigned(PyNode statement, PyNode target) => statement.Kind switch {
    "Assign" when statement.Nodes("targets") is [var only] && ReferenceEquals(only, target) => statement.Node("value"),
    "AnnAssign" when ReferenceEquals(statement.Node("target"), target) => statement.Node("value"),
    _ => null
  };

  /// <summary>Every node of a statement with its ancestors, nested functions and lambdas included.</summary>
  private static IEnumerable<(PyNode Node, IReadOnlyList<PyNode> Parents)> Tree(PyNode root) {
    var pending = new Stack<(PyNode Node, PyNode[] Parents)>([(root, [])]);
    while (pending.Count > 0) {
      var (node, parents) = pending.Pop();
      yield return (node, parents);
      PyNode[] inner = [.. parents, node];
      foreach (var (_, value) in node.Fields) {
        if (value is PyNode child)
          pending.Push((child, inner));
        else if (value is IEnumerable<PyNode> children)
          foreach (var item in children)
            pending.Push((item, inner));
      }
    }
  }

}
