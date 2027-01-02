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
      if (this._folded.GetValueOrDefault(global.Name) is { } folded)
        return folded;

      this.CheckFirstValue(global);
      return global.Initializer;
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
      var functions = module.Functions.ToDictionary(function => function.Name, StringComparer.Ordinal);
      var candidates = module.Globals.Where(global => global.Initializer is { } initializer && !IsFirstValue(initializer) && IsFoldable(global.Type)
        && (Unseen(module, effects.Expression(initializer)) || Confined(functions, initializer))).ToList();
      if (candidates.Count == 0)
        return folded;

      // Every global, as functions may name any of them; the module's own initializer does not run. An
      // initializer of a global only calls functions that touch no global (IrVerifier), so a later one
      // changes an array folded only where it hands that array to a call: such an array is not folded.
      var handed = module.Globals.SelectMany(global => global.Initializer is null ? [] : IrTree.Nodes(global.Initializer))
        .OfType<IrCall>().SelectMany(call => call.Arguments).OfType<IrGlobalRef>().Select(reference => reference.Global.Name).ToHashSet(StringComparer.Ordinal);
      candidates.RemoveAll(global => global.Type.IsArray && (handed.Contains(global.Name)
        || module.Globals.Any(alias => alias.Initializer is IrGlobalRef { Global.Name: var aliased } && aliased == global.Name && handed.Contains(alias.Name))));
      var probes = candidates.Select((global, index) => new IrFunction("$first" + index.ToString(CultureInfo.InvariantCulture), true, global.Type, [], [],
        new IrBlock([new IrReturn(new IrGlobalRef(global))]))).ToList();
      var probed = module with { Functions = [.. module.Functions, .. probes], Initializer = null };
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

    /// <summary>
    /// Whether an initializer the effect summary takes for the worst case - it fills an array or builds a
    /// list, which the summary does not follow - is still seen by nothing but its value: it and every
    /// function it calls write no field and no global, print nothing, run no host operation that is seen
    /// or reaches the outside, and call nothing they do not name - no function value, no method of an
    /// object, no constructor of the module. The arrays and lists of the globals it reads are never
    /// written: no element of a type they hold is stored into an array or a list, so every one written
    /// is one the initializer makes.
    /// </summary>
    private static bool Confined(Dictionary<string, IrFunction> functions, IrExpr initializer) {
      var seen = new HashSet<string>(StringComparer.Ordinal);
      var shared = new HashSet<IrType>();
      var written = new HashSet<IrType>();
      var pending = new Stack<IEnumerable<IrExpr>>();
      pending.Push(IrTree.Nodes(initializer));
      while (pending.Count > 0)
        foreach (var node in pending.Pop()) {
          switch (node) {
            case IrGlobalRef { Global.Type: var type } when !Scalar(type):
              if (!HeldTypes(type, shared))
                return false;

              break;
            case IrInvoke or IrMethodCall or IrForeignCall or IrLambda or IrBoundMethod or IrSequence or IrCursor or IrAwait or IrAsync or IrLastError:
            case IrNew { Type.ClassType.IsLibrary: false }:
            case IrIntrinsic intrinsic when intrinsic.Type.IsPointer || IrStreams.Touches(intrinsic)
              || intrinsic.Arguments.Any(argument => argument.Type.IsMemory || argument.Type.IsPointer):
              return false;
            case IrIntrinsic { Type.Representation: var representation } intrinsic when representation == IrType.Void:
              written.UnionWith(intrinsic.Arguments.Select(argument => argument.Type.Element).OfType<IrType>());
              break;
            case IrStep { Target: IrArrayLoad stepped }:
              written.Add(stepped.Array.Type.Element!);
              break;
            case IrCollection collection when IrCollections.Mutates(collection.Op):
              written.UnionWith(collection.Arguments.Take(1).Select(argument => argument.Type.Element).OfType<IrType>());
              break;
            case IrHost operation when IrHostEffects.Of(operation) is var host && (host.HasObservableEvent || host.WritesAnything || host.ReadsEverything):
              return false;
            case IrBlockValue block when !Confined(block.Body, pending, written):
              return false;
            case IrCall call when seen.Add(call.Function) && !Confined(functions[call.Function].Body, pending, written):
              return false;
          }
        }

      return !written.Overlaps(shared);
    }

    /// <summary>Whether a type is a number, a truth value or a string, which nothing writes in place.</summary>
    private static bool Scalar(IrType type) => type.IsNumeric || type.Representation == IrType.Bool || type.IsString;

    /// <summary>Adds the types of the elements an array or a list holds, at every depth; false for anything else that holds values, an object.</summary>
    private static bool HeldTypes(IrType type, HashSet<IrType> shared) {
      if (Scalar(type))
        return true;

      if (type.Element is not { } element || !(type.IsArray || type.IsCollection))
        return false;

      shared.Add(element);
      return HeldTypes(element, shared);
    }

    /// <summary>
    /// Whether the statements of a block only compute: they assign variables and array elements and
    /// branch and loop - a store through a reference is none of them, so a place lent to a call is never
    /// written. Their expressions are queued for the walk, and the elements they store noted.
    /// </summary>
    private static bool Confined(IrBlock body, Stack<IEnumerable<IrExpr>> pending, HashSet<IrType> written) {
      var statements = IrBodies.Statements(body).ToList();
      if (!statements.All(statement => statement is IrBlock or IrDeclare or IrAssign or IrStore or IrExprStmt or IrIf or IrWhile or IrDoWhile or IrFor
        or IrSwitch or IrReturn or IrBreak or IrContinue or IrForEachCollection or IrThrow))
        return false;

      written.UnionWith(statements.OfType<IrStore>().Select(store => store.Array.Type.Element).OfType<IrType>());
      pending.Push(statements.SelectMany(IrTree.Expressions).SelectMany(IrTree.Nodes));
      return true;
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
