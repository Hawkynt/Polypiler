using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Rust;

public static partial class RustEmitter {

  private sealed partial class Writer {

    /// <summary>The first values of the globals whose initializers the module computes, as the interpreter computed them.</summary>
    private Dictionary<string, IrExpr>? _folded;

    /// <summary>The module as the writer was given it, before its own passes, which the interpreter runs.</summary>
    private IrModule _source = new("module", []);

    /// <summary>
    /// The first value of a global as a static of Rust takes it: the initializer itself where it is a
    /// constant, a list of constants or an array of a constant length; else, where the initializer
    /// writes nothing and the interpreter computes a number, a truth value or an array of them, those
    /// constants - a table the module computes at load, <c>HASH_SIZE = 1 &lt;&lt; HASH_BITS</c>, a
    /// computed S-box - so the static is made with them. A static of Rust can run no code of the module,
    /// and the value does not depend on when it is computed: what it reads is the globals before it, as
    /// they start out.
    /// </summary>
    private IrExpr? FirstValue(IrGlobal global) {
      if (global.Initializer is null || IsFirstValue(global.Initializer))
        return global.Initializer;

      this._folded ??= Folded(this._source);
      return this._folded.GetValueOrDefault(global.Name) ?? global.Initializer;
    }

    /// <summary>Whether a static takes an initializer as it is.</summary>
    private static bool IsFirstValue(IrExpr initializer) => initializer switch {
      IrConst or IrStrConst or IrNewArray { Length: IrConst } => true,
      IrIntrinsic { Op: IrIntrinsicOp.ArrayOf } listed => listed.Arguments.All(argument => argument is IrConst or IrStrConst),
      _ => false
    };

    /// <summary>Whether a global of a type is folded: a number, a truth value, or an array of them.</summary>
    private static bool IsFoldable(IrType type)
      => type.IsNumeric || type.Representation == IrType.Bool || type.IsArray && type.Element is { } element && (element.IsNumeric || element.Representation == IrType.Bool);

    /// <summary>The first values the interpreter computes, of the globals whose initializers write nothing; none where an initializer traps.</summary>
    private static Dictionary<string, IrExpr> Folded(IrModule module) {
      var folded = new Dictionary<string, IrExpr>(StringComparer.Ordinal);
      var effects = IrEffectQuery.Of(module);
      var candidates = module.Globals.Where(global => global.Initializer is { } initializer && !IsFirstValue(initializer) && IsFoldable(global.Type)
        && Unseen(module, effects.Expression(initializer))).ToList();
      if (candidates.Count == 0)
        return folded;

      // The globals up to the last one folded, as they start out: the module's initializer does not run.
      var last = module.Globals.ToList().IndexOf(candidates[^1]);
      var probes = candidates.Select((global, index) => new IrFunction("$first" + index.ToString(CultureInfo.InvariantCulture), true, global.Type, [], [],
        new IrBlock([new IrReturn(new IrGlobalRef(global))]))).ToList();
      var probed = module with { Functions = [.. module.Functions, .. probes], Globals = [.. module.Globals.Take(last + 1)], Initializer = null };
      if (IrVerifier.Verify(probed).Count > 0)
        return folded;

      IrModuleInstance instance;
      try {
        instance = IrInterpreter.Instantiate(probed);
      } catch (IrException) {
        return folded;
      } catch (InvalidOperationException) {
        return folded;
      }

      for (var index = 0; index < candidates.Count; ++index)
        if (Constant(candidates[index].Type, instance.Call(probes[index].Name)) is { } value)
          folded[candidates[index].Name] = value;

      return folded;
    }

    /// <summary>
    /// Whether what an initializer does is seen by nothing but its value: it has no observable event and
    /// writes only its own variables and the elements of arrays - those it makes, where it reads no global
    /// that may hold an array or an object whose arrays it could write.
    /// </summary>
    private static bool Unseen(IrModule module, IrEffects effects) {
      if (effects.WritesEverything || effects.ReadsEverything || effects.HasObservableEvent || effects.Writes.Any(place => place.Kind is not (IrPlaceKind.Local or IrPlaceKind.Elements)))
        return false;

      if (!effects.Writes.Any(place => place.Kind == IrPlaceKind.Elements))
        return true;

      var read = effects.Reads.Where(place => place.Kind == IrPlaceKind.Global).Select(place => place.Name).ToHashSet(StringComparer.Ordinal);
      return module.Globals.Where(global => read.Contains(global.Name)).All(global => global.Type.IsNumeric || global.Type.Representation == IrType.Bool || global.Type.IsString);
    }

    /// <summary>A value of the interpreter as a constant of a type: a number, a truth value, an array of them as the list of its elements.</summary>
    private static IrExpr? Constant(IrType type, object? value) {
      if (type.IsArray)
        return value is Array elements && elements.Cast<object?>().Select(element => Constant(type.Element!, element)).ToList() is var values && values.All(element => element is not null)
          ? new IrIntrinsic(IrIntrinsicOp.ArrayOf, type, [.. values.OfType<IrExpr>()])
          : null;

      return value switch {
        bool truth => new IrConst(type, truth ? 1 : 0),
        float single => new IrConst(type, IrOperators.Bits(type, single)),
        double number => new IrConst(type, IrOperators.Bits(type, number)),
        sbyte or byte or short or ushort or int or uint or long or char => new IrConst(type, IrOperators.Wrap(type, System.Convert.ToInt64(value, CultureInfo.InvariantCulture))),
        ulong word => new IrConst(type, unchecked((long)word)),
        _ => null
      };
    }

  }

}
