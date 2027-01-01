using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VBScript;

public static partial class VBScriptEmitter {

  /// <summary>
  /// The arrays a function value is given or gives back (#3606). A call does not name the function it runs,
  /// so a function type has one place for each parameter that holds an array and one for such a result; the
  /// parameters and results of every function of the module that is a value of the type join them. A type
  /// nothing in the module makes comes from another script, which takes VBScript arrays: its places are pinned.
  /// </summary>
  private sealed partial class Writer {

    /// <summary>The place of each parameter, and of the result at -1, of the function types.</summary>
    private readonly Dictionary<(IrFunctionType Type, int Index), object> _signatureSlots = [];

    /// <summary>The parameters of the functions of the module that are values of a function type.</summary>
    private readonly Dictionary<IrFunctionType, List<IReadOnlyList<IrLocal>>> _signatureParameters = [];

    /// <summary>The function types whose values a public function takes: another script may give one.</summary>
    private readonly HashSet<IrFunctionType> _foreignSignatures = [];

    /// <summary>The place of a parameter of a function type, or of its result at -1; <see langword="null"/> where it holds no array.</summary>
    private object? SignatureSlot(IrFunctionType type, int index) {
      if (!HoldsArray(index < 0 ? type.Result : type.Parameters[index]))
        return null;
      if (!this._signatureSlots.TryGetValue((type, index), out var slot)) {
        this._signatureSlots[(type, index)] = slot = new object();
        if (!this._signatureParameters.ContainsKey(type))
          this._pinnedSlots.Add(slot);
      }

      return slot;
    }

    /// <summary>The place a function value of the module returns into.</summary>
    private object? ResultSlot(IrLambda lambda) => this.SignatureSlot(lambda.Type.Signature!, -1);

    /// <summary>Joins the parameters and the results of the functions that are used as values with the places of their types.</summary>
    private void JoinFunctionValues(IrModule module) {
      this._foreignSignatures.UnionWith(module.Functions.Where(function => function.IsPublic).SelectMany(function => function.Parameters).Select(parameter => (parameter.Type.Underlying ?? parameter.Type).Signature).OfType<IrFunctionType>());
      var values = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).SelectMany(this.ValuesOf).ToList();
      foreach (var (type, parameters, _) in values) {
        if (!this._signatureParameters.TryGetValue(type, out var known))
          this._signatureParameters[type] = known = [];
        known.Add(parameters);
      }

      foreach (var (type, parameters, result) in values) {
        for (var index = 0; index < parameters.Count; ++index)
          this.JoinSlots(this.SignatureSlot(type, index), parameters[index]);
        this.JoinSlots(this.SignatureSlot(type, -1), result);
      }
    }

    /// <summary>The type, the parameters without a receiver and the place of the result of each function an expression makes a value of.</summary>
    private IEnumerable<(IrFunctionType Type, IReadOnlyList<IrLocal> Parameters, object? Result)> ValuesOf(IrExpr node) => node switch {
      IrLambda lambda => [(lambda.Type.Signature!, lambda.Parameters, null)],
      IrFunctionRef reference when this._functionMap.GetValueOrDefault(reference.Function) is { } function => [(reference.Type.Signature!, function.Parameters, function)],
      IrBoundMethod bound => this.Implementations(bound.Method).Select(method => (bound.Type.Signature!, (IReadOnlyList<IrLocal>)[.. method.Parameters.Skip(bound.Method.IsStatic ? 0 : 1)], (object?)method)),
      _ => []
    };

    /// <summary>
    /// Joins the arguments of the call of a function value with the parameters of its type. An argument
    /// that is no variable is a copy in VBScript, as is what a buffer or a cell holds.
    /// </summary>
    private void JoinInvocation(IrInvoke invoke, List<object> observed, List<object> changed) {
      var type = invoke.Callee.Type.Signature!;
      var functions = this._signatureParameters.GetValueOrDefault(type) ?? [];
      for (var index = 0; index < invoke.Arguments.Count; ++index) {
        if (this.SignatureSlot(type, index) is not { } place)
          continue;
        var argument = invoke.Arguments[index];
        var parameters = functions.Select(function => function[index]).ToList();
        this._passedParameters.UnionWith(parameters);
        foreach (var source in Sources(argument)) {
          var slot = this.Slot(source);
          if (!this.JoinSlots(slot, place)) {
            if (slot is not null)
              changed.Add(slot);
          } else if (IsHolder(source) && parameters.Any(parameter => IsPassedByValue(argument, parameter)) || parameters.Any(parameter => this.IsSeenTwice(source, invoke.Arguments, parameter, false))) {
            observed.Add(place);
          }
        }

        if (this._foreignSignatures.Contains(type))
          changed.Add(place);
      }
    }

    /// <summary>The innermost lambda each block of a body belongs to; the blocks of the body itself are left out.</summary>
    private static Dictionary<IrBlock, IrLambda> LambdaBlocks(IrBlock body) {
      var lambdas = new Dictionary<IrBlock, IrLambda>(ReferenceEqualityComparer.Instance);
      // A lambda around another holds the blocks of both, so the inner one comes later.
      foreach (var (lambda, blocks) in IrTree.Nodes(body).OfType<IrLambda>().Select(lambda => (lambda, Blocks: Blocks(lambda.Body).ToList())).OrderByDescending(pair => pair.Blocks.Count))
        foreach (var block in blocks)
          lambdas[block] = lambda;
      return lambdas;
    }

    /// <summary>The locals of a body and of the lambdas within it.</summary>
    private static IEnumerable<IrLocal> AllLocals(IrFunction function)
      => function.Locals.Concat(IrTree.Nodes(function.Body).OfType<IrLambda>().SelectMany(lambda => lambda.Locals));

    /// <summary>The prefix that stores what a function gives back: a holder with <c>Set</c>.</summary>
    private string ResultPrefix(IrType result, object? place) => this.IsShared(place) ? "Set " : AssignPrefix(result);

    /// <summary>The argument of a function value that takes a shared array: its holder.</summary>
    private string EmitInvokedHolder(IrExpr argument, StringBuilder pre, int indent) {
      var holder = this.EmitHolder(argument, pre, indent);
      if (argument is IrLocalRef or IrGlobalRef)
        return holder;
      var held = this.NewTemp("ply_ca");
      pre.Append(SetHolder(held, holder, Indent(indent)));
      return held;
    }

    /// <summary>The declarations of the parameters of a function or a lambda; what gives each its buffer or its cell goes to the prologue.</summary>
    private List<string> EmitParameters(IReadOnlyList<IrLocal> parameters, IrBlock body, System.Func<IrLocal, string> passing, StringBuilder prologue, string pad) {
      var declarations = new List<string>(parameters.Count);
      foreach (var p in parameters) {
        var pname = VBScriptNaming.Free(VBScriptNaming.Identifier(p.Name), this._localTaken);
        this._locals[p] = pname;
        if (this._boxedLocals.Contains(p)) {
          this.Use(VBScriptHelpers.Cell);
          var rawName = VBScriptNaming.Free("ply_p_" + pname, this._localTaken);
          declarations.Add(this.CellParameter(body, p, rawName, pname));
          this._declaredDims.Add(pname);
          prologue.Append(pad).Append("Set ").Append(pname).Append(" = New ply_Cell\n");
          prologue.Append(this.IsShared(p) ? SetHolder(pname + ".Val", rawName, pad) : this.Store(p.Type, pname + ".Val", rawName, pad, true));
        } else if (this._addrBoxedLocals.Contains(p)) {
          this.Use(VBScriptHelpers.SpanSupport);
          var rawName = VBScriptNaming.Free("ply_p_" + pname, this._localTaken);
          declarations.Add($"ByVal {rawName}");
          this._declaredDims.Add(pname);
          prologue.Append(pad).Append("Set ").Append(pname).Append(" = ply_buf_single(").Append(rawName).Append(", ")
            .Append(ElemKindCode(p.Type)).Append(", ").Append(Invariant(p.Type.Size)).Append(")\n");
        } else if (this._arrayBoxedLocals.Contains(p)) {
          this.Use(VBScriptHelpers.SpanSupport);
          var rawName = VBScriptNaming.Free("ply_p_" + pname, this._localTaken);
          declarations.Add($"ByRef {rawName}");
          this._declaredDims.Add(pname);
          var original = pname;
          if (IsReplaced(body, p))
            this._declaredDims.Add(original = VBScriptNaming.Free("ply_o_" + pname, this._localTaken));
          this._arrayParamSyncs.Add($"If Not {original}.IsNullArr Then {rawName} = {original}.Data\n");
          var elem = p.Type.Element!;
          prologue.Append(pad).Append("Set ").Append(pname).Append(" = ply_buf_wrap(").Append(rawName).Append(", ")
            .Append(ElemKindCode(elem)).Append(", ").Append(Invariant(elem.Size)).Append(")\n");
          // The caller gets the buffer of its own array back, not of one the parameter is given later.
          if (original != pname)
            prologue.Append(SetHolder(original, pname, pad));
        } else {
          declarations.Add($"{passing(p)} {pname}");
        }
      }

      return declarations;
    }

    private static string Invariant(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

  }

}
