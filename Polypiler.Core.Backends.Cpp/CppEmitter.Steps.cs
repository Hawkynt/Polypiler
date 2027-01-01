using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  /// <summary>
  /// Steps whose value is used (#3359). <c>x++</c> is C++'s own where it cannot overflow: for unsigned types,
  /// for integers narrower than <c>int</c>, which are computed in it and converted back, and for floating
  /// point. A wider signed integer calls a helper that computes in the unsigned type. A step of another value,
  /// a checked one or one of an enum, is an exchange of the variable.
  /// </summary>
  private sealed partial class Writer {

    private string EmitStep(IrStep step) {
      var isPlain = !step.Type.IsEnum && !(step.Trap && step.Type.IsInteger);
      var name = step.Target switch {
        IrLocalRef { Local: var local } => this.LocalAccess(local),
        IrGlobalRef { Global: var global } => this._globalNames[global],
        _ => null
      };
      if (name is not null) {
        if (isPlain)
          return this.PlainStep(step, name);

        if (!step.Postfix)
          return $"({name} = {this.NextOf(step, name)})";

        this._sourceIncludes.Add("<utility>");
        return $"std::exchange({name}, {this.NextOf(step, name)})";
      }

      var load = (IrArrayLoad)step.Target;
      if (isPlain && this.IsPlace(load.Array))
        return this.PlainStep(step, this.EmitArrayLoad(load));

      // The element of an array nothing else holds is stepped before the array ends with the expression.
      this.UseHelper(CppHelpers.ArrayAt);
      var (keep, array) = this.Kept(load.Array);
      var element = $"{keep}auto& ply_el = {CppHelpers.ArrayAt}({array}, {this.EmitIndex(load.Index)}); ";
      return step.Postfix
        ? $"[&]() {{ {element}auto ply_old = ply_el; ply_el = {this.NextOf(step, "ply_old")}; return ply_old; }}()"
        : $"[&]() {{ {element}ply_el = {this.NextOf(step, "ply_el")}; return ply_el; }}()";
    }

    /// <summary>The call of a function that steps a field of an object (<see cref="CppFieldSteps"/>), which is the step itself.</summary>
    private string EmitFieldStep(CppFieldSteps.Step step, IrExpr owner) {
      var stepped = this.PlainStep(step.Field.Type, step.IsUp, step.IsPostfix, this.EmitFieldLoad(new(owner, step.Field)));
      return step.Result == step.Field.Type ? stepped : $"static_cast<{this.CppType(step.Result, inHeader: false)}>({CppText.Alone(stepped)})";
    }

    /// <summary>
    /// An assignment used as a value (#3505). A variable a closure shares gives a copy: the closure may assign it
    /// while the value is still read. <c>x = x++</c> is in order, but gcc warns of it (-Wsequence-point), so a
    /// value that assigns the variable itself is held first.
    /// </summary>
    private string EmitBind(IrBind bind) {
      var name = this.LocalAccess(bind.Local);
      if (!CppOperandOrder.Assigns(bind.Value, bind.Local)) {
        var assignment = this.EmitAssignment(name, new IrLocalRef(bind.Local), bind.Value);
        return this._capturedLocals.Contains(bind.Local) ? $"[&]() {{ {assignment}; return {name}; }}()" : $"({assignment})";
      }

      var value = this.EmitAlone(bind.Value);
      var held = this.Temp("ply_held");
      return $"[&]() {{ auto {held} = {value}; {name} = {held}; return {name}; }}()";
    }

    /// <summary>A step of a number modulo 2^N, or of floating point, where it stands.</summary>
    private string PlainStep(IrStep step, string place) => this.PlainStep(step.Type.Integral, step.Increment, step.Postfix, place);

    private string PlainStep(IrType type, bool isUp, bool isPostfix, string place) {
      if (!type.IsInteger || !type.IsSigned || type.Bits < 32) {
        var op = isUp ? "++" : "--";
        return isPostfix ? place + op : $"({op}{place})";
      }

      var helper = (isPostfix, isUp) switch {
        (true, true) => CppHelpers.PostIncrement,
        (true, false) => CppHelpers.PostDecrement,
        (false, true) => CppHelpers.PreIncrement,
        _ => CppHelpers.PreDecrement
      };
      this.UseHelper(helper);
      return $"{helper}({place})";
    }

    /// <summary>The value after a step of <paramref name="current"/>, for a step that is not C++'s own.</summary>
    private string NextOf(IrStep step, string current) {
      var type = step.Type.Integral;
      var cppType = this.CppType(type, inHeader: false);
      var op = step.Increment ? "+" : "-";
      if (type.IsFloat)
        return $"({current} {op} {(type.Representation == IrType.F32 ? "1.0f" : "1.0")})";

      if (!step.Trap)
        return this.WrapEnum(step.Type, $"static_cast<{cppType}>(static_cast<{this.UnsignedCppType(type)}>({current}) {op} 1u)");

      var helper = step.Increment ? CppHelpers.CheckedAdd : CppHelpers.CheckedSub;
      this.UseHelper(helper);
      return this.WrapEnum(step.Type, $"{helper}<{cppType}>({this.UnwrapEnum(step.Type, current)}, 1)");
    }

  }

}
