using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.Frontends.Python.Resolution;
using Polypiler.Core.Frontends.Python.Typing;
using Polypiler.Core.IR;
using static Polypiler.Core.Frontends.Python.Lowering.Ir;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// <c>type(x)</c> (#1927) where the static type of <c>x</c> answers what is read of it: its
/// <c>__name__</c> and <c>__qualname__</c>, an exact test against classes named, its text and a new
/// object of it. A value of a built-in type and an object of a class without subclasses in the import
/// have one class; an object of a class with subclasses is tested against each of them, the deepest
/// first. <c>x</c> is evaluated once, where <c>type(x)</c> stands.
/// </summary>
internal sealed partial class FunctionLowering {

  /// <summary>One class a value can be of: the test that it is of exactly that class, none for the last, its name, and its name qualified by its module.</summary>
  private sealed record ClassCase(IrExpr? Test, ClassModel? Class, string Name, string Qualified);

  /// <summary>Whether a node is a call of the built-in <c>type</c> with one argument.</summary>
  private bool TypeCall(PyNode node)
    => node.Is("Call") && node.Node("func") is { Kind: "Name" } callee && callee.Text("id") == "type" && this.Scope.Resolve(callee) == Binding.Unknown
      && node.Nodes("args").Count == 1;

  /// <summary>The classes the operand of <c>type(x)</c> can be of, the one with no test last.</summary>
  private List<ClassCase> ClassCases(PyNode call) {
    var operand = call.Nodes("args")[0];
    var before = this._effects;
    var value = this.Value(operand);
    var type = value.Type;
    if (type.Kind is PyKind.Object or PyKind.Enum) {
      var declared = type.Class!;
      if (!this._context.ClassModules.TryGetValue(declared, out var home))
        throw this.Unsupported(call, $"type() of a value of the built-in class {declared.Name}, which can be of any of its subclasses,");

      var deeper = this._context.ClassModules.Keys.Where(other => other != declared && other.DerivesFrom(declared)).OrderByDescending(Depth).ToList();
      var held = deeper.Count == 0 ? this.Evaluated(operand, value, before) : this.Kept(operand, value, before).Value;
      var cases = deeper.Select(other => new ClassCase(new IrTypeTest(held, other.Reference), other, other.Name, this._context.ClassModules[other] + "." + other.Name)).ToList();
      cases.Add(new ClassCase(null, declared, declared.Name, home + "." + declared.Name));
      return cases;
    }

    var name = type.Kind switch {
      PyKind.Bool or PyKind.Int or PyKind.Float or PyKind.Str or PyKind.Bytes or PyKind.ByteArray or PyKind.List or PyKind.Tuple or PyKind.Dict or PyKind.Set => type.ToString().Split('[')[0],
      _ => throw this.Unsupported(call, $"type() of a value of the type {type}")
    };
    this.Evaluated(operand, value, before);
    return [new ClassCase(null, null, name, name)];
  }

  /// <summary>
  /// An operand whose value the answer does not need, evaluated for what it does: as a statement
  /// before the one it stands in, where that cannot be told from evaluating it in place.
  /// </summary>
  private IrExpr Evaluated(PyNode operand, (IrExpr Value, PyType Type) value, int before) {
    if (value.Value is IrConst or IrBigConst or IrLocalRef or IrStrConst or IrConstRef)
      return value.Value;

    var reordered = this._effects > before && before > System.Math.Max(this._statementEffects, this._heldEffects);
    if (this._conditional > 0 || reordered)
      throw this.Unsupported(operand, $"{this.Quote(operand)} evaluated where it cannot be evaluated first");

    this._prefix.Add(new IrExprStmt(value.Value));
    this._heldEffects = this._effects;
    return value.Value;
  }

  private static int Depth(ClassModel type) {
    var depth = 0;
    for (var current = type.Base; current is not null; current = current.Base)
      ++depth;

    return depth;
  }

  /// <summary>One value per class the operand can be of: the value of the last where no test holds.</summary>
  private static IrExpr ByClass(List<ClassCase> cases, System.Func<ClassCase, IrExpr> value)
    => cases.Take(cases.Count - 1).Reverse().Aggregate(value(cases[^1]), (rest, item) => Choose(item.Test!, value(item), rest));

  /// <summary><c>type(x).__name__</c> and <c>type(x).__qualname__</c>: a class of the import is a top-level one, so both are its name.</summary>
  private (IrExpr, PyType) ClassName(PyNode call)
    => (ByClass(this.ClassCases(call), item => new IrStrConst(item.Name)), PyType.Str);

  /// <summary><c>type(x)</c> where its text is read: <c>&lt;class 'name'&gt;</c>, the name of a class of the import qualified by its module.</summary>
  private (IrExpr, PyType) ClassText(PyNode call)
    => (ByClass(this.ClassCases(call), item => new IrStrConst($"<class '{item.Qualified}'>")), PyType.ClassOfValue);

  /// <summary>
  /// <c>type(x) is C</c>, <c>is not</c>, <c>==</c>, <c>!=</c>, <c>in (C, D)</c> and <c>not in</c>: whether
  /// the class of <c>x</c> is one of the classes named, a built-in one or one of the import.
  /// </summary>
  private IrExpr ClassComparison(PyNode compare) {
    var ops = compare.Nodes("ops");
    var right = compare.Nodes("comparators")[0];
    var op = ops[0].Kind;
    if (ops.Count > 1 || (op is "In" or "NotIn") != right.Is("Tuple") || op is not ("Is" or "IsNot" or "Eq" or "NotEq" or "In" or "NotIn"))
      throw this.Unsupported(compare, $"the comparison {this.Quote(compare)} of a class");

    var named = (right.Is("Tuple") ? right.Nodes("elts") : [right]).Select(node => this.NamedClass(compare, node)).ToList();
    var cases = this.ClassCases(compare.Node("left")!);
    IrExpr? result = null;
    foreach (var item in cases.Where(item => named.Any(name => name is ClassModel type ? item.Class == type : item.Class is null && (string)name == item.Name))) {
      // Of exactly the class: of it, and of none of the classes that derive from it.
      var deeper = cases.Where(other => other.Class != item.Class && other.Class!.DerivesFrom(item.Class!)).Select(other => (IrExpr)Not(other.Test!)).ToList();
      var test = deeper.Prepend(item.Test).OfType<IrExpr>().DefaultIfEmpty(Bool(true)).Aggregate((all, next) => Binary(IrBinaryOp.LogicalAnd, all, next));
      result = result is null ? test : Binary(IrBinaryOp.LogicalOr, result, test);
    }

    result ??= Bool(false);
    return op is "IsNot" or "NotEq" or "NotIn" ? Not(result) : result;
  }

  /// <summary>A class a class is compared with: a class of the import, or the name of a built-in one.</summary>
  private object NamedClass(PyNode compare, PyNode node) {
    if (node.Is("Name") && this.Scope.Resolve(node) == Binding.Class && this.Scope.Class(node) is { } type)
      return type;

    return node.Is("Name") && SubsetCheck.TypeNames.Contains(node.Text("id")!) && this.Scope.Resolve(node) == Binding.BuiltIn ? node.Text("id")!
      : throw this.Unsupported(compare, $"the comparison {this.Quote(compare)} of a class with {this.Quote(node)}");
  }

  /// <summary><c>type(self)(…)</c>: a new object of the class of a value, which has no subclasses in the import.</summary>
  private (IrExpr, PyType) NewOfClass(PyNode call, PyNode typeCall) {
    var cases = this.ClassCases(typeCall);
    if (cases is not [{ Class: { IsRecord: true } type }])
      throw this.Unsupported(call, $"{this.Quote(call)}, a new object of a class that is not one known class of the module,");

    return this.Construct(call, type);
  }

}
