using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Go.Passes;

// What a piece of code writes, with the functions it calls.
public static partial class GoWholeFields {

  private sealed partial class Fields {

    /// <summary>The functions that do nothing but step a field of the object they are given, <c>v = o.f; o.f = v + 1; return v</c>, as the JavaScript frontend writes <c>o.f++</c> inside an expression.</summary>
    private readonly Dictionary<string, IrStep> _steps = new(StringComparer.Ordinal);

    /// <summary>The fields a function writes itself or by what it calls; <see langword="null"/> where that may be any.</summary>
    private readonly Dictionary<string, HashSet<IrField>?> _written = new(StringComparer.Ordinal);

    private Dictionary<string, IrFunction>? _functions;

    public bool IsStep(string function) => this._steps.ContainsKey(function);

    /// <summary>The step an expression is, itself or by the function it calls; <see langword="null"/> for any other expression.</summary>
    public IrStep? StepOf(IrExpr expression) => expression switch {
      IrStep step => step,
      IrCall { Arguments: [var target] } call when this._steps.TryGetValue(call.Function, out var step) => step with { Target = new IrFieldLoad(target, ((IrFieldLoad)step.Target).Field) },
      _ => null
    };

    private void Steps(IReadOnlyList<IrBlock> bodies) {
      var named = bodies.SelectMany(IrTree.Nodes).OfType<IrFunctionRef>().Select(reference => reference.Function).ToHashSet(StringComparer.Ordinal);
      foreach (var function in this._module.Functions.Where(function => !function.IsPublic && !named.Contains(function.Name)))
        if (function is {
          Parameters: [var target], Body.Statements: [
                IrDeclare { Local: var before, Initializer: IrFieldLoad { Target: IrLocalRef { Local: var read }, Type.Kind: IrTypeKind.F64 } place },
                IrDeclare { Local: var after, Initializer: IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Subtract, Left: IrLocalRef { Local: var from }, Right: IrConst by } sum },
                IrFieldStore { Target: IrLocalRef { Local: var written }, Value: IrLocalRef { Local: var value } } store,
                IrReturn { Value: IrLocalRef { Local: var given } }]
        } && read == target && written == target && from == before && value == after && (given == before || given == after) && ReferenceEquals(store.Field, place.Field) && BitConverter.Int64BitsToDouble(by.Value) == 1)
          this._steps.Add(function.Name, new(place, sum.Op == IrBinaryOp.Add, given == before, false));
    }

    /// <summary>The fields a function writes itself or by what it calls; <see langword="null"/> where that may be any.</summary>
    public IReadOnlySet<IrField>? WrittenBy(string name) {
      if (this._written.TryGetValue(name, out var known))
        return known;

      this._functions ??= this._module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
      HashSet<IrField>? all = new(ReferenceEqualityComparer.Instance);
      var seen = new HashSet<string>(StringComparer.Ordinal) { name };
      var pending = new Queue<string>(seen);
      while (all is not null && pending.TryDequeue(out var next)) {
        if (!this._functions.TryGetValue(next, out var function)) {
          // A function of the library knows no class of the module.
          all = IrExceptionClass.ConstructorOf(next) is null ? null : all;
          continue;
        }

        var own = new Written(this, [.. IrTree.Nodes(function.Body)], AllStatements(function.Body), false);
        if (own.IsAll)
          all = null;
        all?.UnionWith(own.Fields);
        foreach (var called in own.Called.Where(seen.Add))
          pending.Enqueue(called);
      }

      return this._written[name] = all;
    }

    /// <summary>The functions a call of a method may reach.</summary>
    public IEnumerable<string> Reached(IrMethodCall call) => call.Kind == IrMethodCallKind.Direct ? [call.Method.Function]
      : this._module.Types.OfType<IrClassType>().SelectMany(type => type.Methods).Where(method => ReferenceEquals(method.Root, call.Method.Root)).Select(method => method.Function);

  }

  /// <summary>What a piece of code may write.</summary>
  private sealed class Written {

    private readonly Fields _fields;
    private readonly HashSet<IrLocal> _locals = [];
    private readonly HashSet<IrField> _own = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> _called = new(StringComparer.Ordinal);

    /// <param name="fields">The fields of the module.</param>
    /// <param name="expressions">The expressions that run, with every node in them.</param>
    /// <param name="statements">The statements that run.</param>
    /// <param name="follows">Whether the functions called are followed, or only <see cref="Called"/>.</param>
    public Written(Fields fields, IEnumerable<IrExpr> expressions, IEnumerable<IrStmt> statements, bool follows = true) {
      this._fields = fields;
      foreach (var statement in statements)
        this.Statement(statement);
      foreach (var node in expressions) {
        this.Node(node);
        if (node is IrBlockValue value)
          foreach (var statement in AllStatements(value.Body))
            this.Statement(statement);
      }

      if (!follows)
        return;

      foreach (var name in this._called)
        if (fields.WrittenBy(name) is { } all)
          this._own.UnionWith(all);
        else
          this.IsAll = true;
    }

    /// <summary>Whether that may be any field.</summary>
    public bool IsAll { get; private set; }

    public IEnumerable<IrField> Fields => this._own;

    public IEnumerable<string> Called => this._called;

    public bool IsNone => !this.IsAll && this._locals.Count == 0 && this._own.Count == 0;

    /// <summary>Whether a place may have another value. A settled field has its value whatever runs, but for the store of the constructor.</summary>
    public bool Reaches(Place place)
      => this._locals.Contains(place.Local) || (place.Field is { } field && (this._own.Contains(field) || (this.IsAll && !this._fields.IsSettled(field))));

    private void Statement(IrStmt statement) {
      switch (statement) {
        case IrDeclare declaration:
          this._locals.Add(declaration.Local);
          break;
        case IrAssign assignment:
          this._locals.Add(assignment.Local);
          break;
        case IrFieldStore store:
          this._own.Add(store.Field);
          break;
        case IrForEachCollection loop:
          this._locals.UnionWith(new[] { loop.Element, loop.Value }.OfType<IrLocal>());
          break;
        case IrTry attempt:
          this._locals.UnionWith(attempt.Catches.Select(clause => clause.Local).OfType<IrLocal>());
          break;
        case IrWriteLine line when IsNumber(line.Value.Type) || line.Value.Type.IsString || line.Value.Type == IrType.Bool:
          break;
        case IrForEachSequence or IrUsing or IrRefStore or IrYield or IrYieldFrom or IrWriteLine:
          this.IsAll = true;
          break;
      }
    }

    private void Node(IrExpr node) {
      switch (node) {
        case IrStep { Target: IrLocalRef target }:
          this._locals.Add(target.Local);
          break;
        case IrStep { Target: IrFieldLoad target }:
          this._own.Add(target.Field);
          break;
        case IrBind bind:
          this._locals.Add(bind.Local);
          break;
        case IrCall call:
          this._called.Add(call.Function);
          break;
        case IrNew creation when !IrExceptionClass.IsLibrary(creation.Constructor):
          this._called.Add(creation.Constructor.Function);
          break;
        case IrMethodCall { Kind: IrMethodCallKind.Direct or IrMethodCallKind.Virtual } call:
          this._called.UnionWith(this._fields.Reached(call));
          break;
        case IrMethodCall or IrInvoke or IrAwait or IrAsync or IrSequence or IrCursor or IrForeignCall or IrGenericEquals or IrGenericCompare or IrRef or IrBoundMethod or IrFunctionRef:
        case IrIntrinsic or IrHost or IrCollection when IrTree.Operands(node).Any(argument => argument.Type.IsFunction || argument.Type.IsObject):
          this.IsAll = true;
          break;
      }
    }

  }

}
