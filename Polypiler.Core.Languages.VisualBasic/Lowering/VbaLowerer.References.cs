using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// VBScript's parameters passed by reference (#1745). A parameter is <c>ByRef</c> unless declared
/// <c>ByVal</c>; one a procedure of the module assigns, or passes on to another such parameter, stays a
/// value in the signature the host calls, and the procedure leaves its last value in its outputs, an array
/// of a global, however it ends. A call that passes a variable or an element of an array writes the output
/// back to it after the call, also where the call fails; the last procedure to end is the one called, as a
/// recursive call ends before its caller does. An expression, a parenthesized variable and a constant are
/// passed by value. What a copy cannot tell from a reference is refused: one variable passed twice, a
/// module-level variable the procedure reaches itself, a field of a class.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>The module-level variables each procedure reads or writes, itself or through the procedures it calls, by name.</summary>
  private readonly Dictionary<string, HashSet<string>> _touches = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>The outputs of the procedures with parameters passed by reference: the values they end with, by procedure.</summary>
  private readonly Dictionary<string, IrGlobal> _outputs = new(StringComparer.OrdinalIgnoreCase);

  /// <summary>Marks the parameters of VBScript's procedures that are passed by reference, until no call passes on another.</summary>
  private void PassByReference(List<VbaProcedure> procedures) {
    if (!this.Script)
      return;

    var modular = procedures.Where(procedure => !this._ownerOf.ContainsKey(procedure.Name)).ToList();
    var references = modular.ToDictionary(procedure => procedure.Name, procedure => new bool[procedure.Parameters.Count], StringComparer.OrdinalIgnoreCase);
    for (var changed = true; changed;) {
      changed = false;
      foreach (var procedure in modular) {
        for (var index = 0; index < procedure.Parameters.Count; ++index) {
          var parameter = procedure.Parameters[index];
          if (parameter.ByVal || references[procedure.Name][index] || !(Assigns(procedure.Body, parameter.Name, false) || PassesOn(procedure.Body, parameter.Name, references)))
            continue;
          references[procedure.Name][index] = true;
          changed = true;
        }
      }
    }

    foreach (var (name, passed) in references.Where(pair => pair.Value.Any(value => value)))
      this._procedures[name] = this._procedures[name] with { ByReference = passed };
  }

  /// <summary>Whether a body passes a name to a parameter passed by reference.</summary>
  private static bool PassesOn(IReadOnlyList<VbaStatement> body, string name, Dictionary<string, bool[]> references) {
    bool Passes(VbaExpr target, IReadOnlyList<VbaExpr> arguments)
      => target is VbaName callee && references.TryGetValue(callee.Name, out var passed)
        && arguments.Take(passed.Length).Where((argument, index) => passed[index] && argument is VbaName named && string.Equals(named.Name, name, StringComparison.OrdinalIgnoreCase)).Any();

    return All(body).Any(statement => statement is VbaCallStatement call && Passes(call.Target, call.Arguments)
      || Roots(statement).SelectMany(Expressions).Any(expression => expression is VbaCall call && Passes(call.Target, call.Arguments)));
  }

  /// <summary>The outputs of a procedure: a global array of a <c>Variant</c> for each parameter.</summary>
  private IrGlobal Outputs(VbaProcedure procedure) {
    if (!this._outputs.TryGetValue(procedure.Name, out var outputs)) {
      var type = VbaType.ArrayOf(VbaType.Variant, 0).Ir;
      this._outputs[procedure.Name] = outputs = new IrGlobal($"plyRef{procedure.Name}", type, new IrNewArray(type, I32(procedure.Parameters.Count)));
    }

    return outputs;
  }

  /// <summary>
  /// The module-level variables a procedure reads or writes, itself or through what it calls; one that
  /// reaches a member of an object reaches every procedure of a class.
  /// </summary>
  private HashSet<string> Touches(string procedure) {
    if (this._touches.TryGetValue(procedure, out var known))
      return known;

    var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var queue = new Queue<string>([procedure]);
    while (queue.TryDequeue(out var next)) {
      if (!seen.Add(next) || this._procedures[next].Source is not { } source)
        continue;
      var own = new HashSet<string>(source.Parameters.Select(parameter => parameter.Name).Concat(Dims(source.Body).SelectMany(dim => dim.Variables).Select(variable => variable.Name)), StringComparer.OrdinalIgnoreCase);
      var statements = All(source.Body).ToList();
      var expressions = statements.SelectMany(Roots).SelectMany(Expressions).ToList();
      var names = expressions.OfType<VbaName>().Select(name => name.Name)
        .Concat(statements.OfType<VbaFor>().Select(loop => loop.Variable)).Concat(statements.OfType<VbaForEach>().Select(loop => loop.Variable));
      foreach (var name in names.Where(name => !own.Contains(name))) {
        if (this._globals.ContainsKey(name) || this._held.ContainsKey(name))
          touched.Add(name);
        else if (this._procedures.ContainsKey(name))
          queue.Enqueue(name);
      }

      if (expressions.Any(expression => expression is VbaMember))
        foreach (var member in this._ownerOf.Keys)
          queue.Enqueue(member);
    }

    return this._touches[procedure] = touched;
  }

  /// <summary>
  /// An argument passed by reference: its value, the variable it names and the write-back of an output
  /// to it; <see langword="null"/> for one passed by value.
  /// </summary>
  private (VbaValue Value, string Root, bool Global, Func<VbaValue, IrStmt> WriteBack)? Referenced(VbaExpr argument, int line) {
    switch (argument) {
      case VbaName name when this.IsClassName(name.Name):
        if (this._class!.Fields.ContainsKey(name.Name))
          throw this.Unsupported(line, $"the field '{name.Name}' passed by reference, which the copy of a parameter does not reach");
        return null;
      case VbaName name when this.Lookup(name.Name) is { } variable:
        if (variable.Global is not null && variable.Type.IsArray)
          throw this.Unsupported(line, $"the module-level array '{name.Name}' passed by reference, which the IR's globals cannot replace");
        if (variable.Held is not null)
          throw this.Unsupported(line, $"the module-level array '{name.Name}' passed by reference, which the parameter's copy does not reach");
        return (this.Expression(name), name.Name, variable.Global is not null, value => this.WrittenBack(name.Name, value, line));
      case VbaCall { Target: VbaName array, Arguments: [var index] } when this.Lookup(array.Name) is { Type.IsArray: true } variable:
        var held = this.Name(array);
        var position = new IrLocalRef(this.Temporary(IrType.I32, this.Index(index, held.Type, line)));
        var element = held.Type.Element!;
        return (this.Element(new IrArrayLoad(held.Expr, position), element), array.Name, variable.Global is not null || variable.Held is not null,
          value => new IrStore(held.Expr, position, this.Coerce(value, element, line)));
      default:
        return null;
    }
  }

  /// <summary>The write-back of an output to a variable a call passed: stored as <c>Set</c> stores it, an object as the object.</summary>
  private IrStmt WrittenBack(string name, VbaValue value, int line) {
    var variable = this.Lookup(name)!.Value;
    // The inference sees the output, of any kind; a local it typed takes it converted.
    this.Record(name, value);
    var coerced = this.Coerce(value, variable.Type, line);
    // A local an Erase releases holds what the procedure left it, released or not as the call says (#1914).
    return this.Holding(name, this.Write(variable, coerced));
  }

  /// <summary>
  /// The write-back of an argument passed by reference after the call; one variable passed twice, or a
  /// module-level one the procedure reaches itself, is refused, as a copy would tell it from a reference.
  /// </summary>
  private void WriteBack(Signature signature, int index, (VbaValue Value, string Root, bool Global, Func<VbaValue, IrStmt> WriteBack) passed, List<IrStmt> after, HashSet<string> roots, int line) {
    var procedure = signature.Source!;
    if (!roots.Add(passed.Root))
      throw this.Unsupported(line, $"'{passed.Root}' passed by reference twice to '{procedure.Name}'");
    if (passed.Global && this.Touches(procedure.Name).Contains(passed.Root))
      throw this.Unsupported(line, $"the module-level variable '{passed.Root}' passed by reference to '{procedure.Name}', which reaches it itself");
    after.Add(passed.WriteBack(this.Element(new IrArrayLoad(new IrGlobalRef(this.Outputs(procedure)), I32(index)), VbaType.Variant)));
  }

  /// <summary>A call that writes outputs back: the write-backs run after it, also where it fails.</summary>
  private static IrStmt WritingBack(IrStmt call, List<IrStmt> after)
    => after.Count == 0 ? call : new IrTry(new IrBlock([call]), [], new IrBlock(after));

  /// <summary>The value of a call that writes outputs back, held in a local the write-backs come after.</summary>
  private VbaValue WritingBack(VbaValue called, List<IrStmt> after, int line) {
    if (after.Count == 0)
      return called;

    var held = new IrLocal($"ply{++this._temporaries}", called.Expr.Type);
    this._declared.Add(held);
    this._pending.Add(new IrDeclare(held, this.Default(called.Type, line)));
    this._pending.Add(WritingBack(new IrAssign(held, called.Expr), after));
    return called with { Expr = new IrLocalRef(held) };
  }

}
