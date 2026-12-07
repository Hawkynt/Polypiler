using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Analysis.Dynamic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.Specialize;

public static partial class DeDynamicize {

  private sealed partial class Walker {

    /// <summary>
    /// The locals the walk makes optionals (#2029): each with its new local, of one exact type and the
    /// missing values it is proven to hold besides, such as Visual Basic's <c>Empty</c> and <c>Null</c>.
    /// </summary>
    private Dictionary<IrLocal, OptionalLocal> Optionals { get; } = [];

    /// <summary>The boxes the rewrite made of the optional locals, each with the reference it boxes and its local, so that a payload read of the box is the value it holds.</summary>
    private readonly Dictionary<IrExpr, (IrLocalRef Read, OptionalLocal Target)> _optionalBoxes = new(ReferenceEqualityComparer.Instance);

    /// <summary>A local made an optional: its new local, the exact type of its value, its missing values and its element.</summary>
    private sealed record OptionalLocal(IrLocal Local, DynamicExact Present, IrMissing Missing, DynamicOptional Element);

    /// <summary>The missing values of the dynamic lattice as those of the IR, flag by flag.</summary>
    private static IrMissing MissingOf(DynamicMissing missing)
      => ((missing & DynamicMissing.Null) != 0 ? IrMissing.Null : IrMissing.None)
        | ((missing & DynamicMissing.Undefined) != 0 ? IrMissing.Undefined : IrMissing.None)
        | ((missing & DynamicMissing.Empty) != 0 ? IrMissing.Empty : IrMissing.None);

    /// <summary>The tag of a variant that holds one missing value.</summary>
    private static IrVariantTag TagOf(IrMissing missing) => missing switch {
      IrMissing.Null => IrVariantTag.Null,
      IrMissing.Undefined => IrVariantTag.Undefined,
      _ => IrVariantTag.Empty
    };

    /// <summary>The missing values of a set one by one, in their order.</summary>
    private static IEnumerable<IrMissing> Each(IrMissing set) => new[] { IrMissing.Null, IrMissing.Undefined, IrMissing.Empty }.Where(missing => (set & missing) != 0);

    /// <summary>
    /// Makes a local an optional where every read sees one exact type of a value an optional holds or
    /// one of the missing values, and every value assigned it is one of those: its initial <c>Empty</c>
    /// among them.
    /// </summary>
    private void MakeOptional(IrLocal local, DynamicFact fact, HashSet<DynamicType> values) {
      if (fact is not { IsStatic: true, Type.Plain: DynamicOptional { Value: DynamicExact { BoxTag: not null } present } optional }
          || !present.Type.IsOptionalValue)
        return;
      var missing = MissingOf(optional.Missing);
      bool Fits(DynamicType value) => value.Plain == present
        || value.Plain is DynamicOptional { Value: var held } absent && (held is DynamicNothing || held == present) && (MissingOf(absent.Missing) & ~missing) == IrMissing.None
        || DynamicType.Meet(value.Plain, optional, this._domain.Policy) is DynamicNothing;
      if (values.All(Fits))
        this.Optionals[local] = new(local with { Type = IrType.Optional(present.Type, missing) }, present, missing, optional);
    }

    /// <summary>
    /// A value of an optional local from an expression of the dynamic type: none of the missing value a
    /// variant of it holds, or its payload as the value. A value the facts do not pin down is tested by
    /// its tag, read once.
    /// </summary>
    private IrExpr Optional(IrExpr value, DynamicState<IrLocal>? state, OptionalLocal target) {
      var rewritten = this.Rewritten(value, state);
      var type = target.Local.Type;
      if (this._optionalBoxes.TryGetValue(rewritten, out var source) && source.Target == target)
        return source.Read;
      IrExpr None(IrMissing missing) => new IrNone(type) { Missing = missing };
      IrExpr Some(IrExpr boxed, bool tested) => new IrSome(new IrVariantValue(boxed, target.Present.BoxTag!.Value) { IsTested = tested }, target.Missing);
      switch (rewritten) {
        case IrVariantOf { Value: null } absentBox when Each(target.Missing).FirstOrDefault(candidate => TagOf(candidate) == absentBox.Tag) is var absent and not IrMissing.None:
          return None(absent);
        case IrVariantOf { Value: { } payload } presentBox when presentBox.Tag == target.Present.BoxTag:
          return new IrSome(payload, target.Missing);
      }

      DynamicFact? fact = state is null ? null : this.Eval(value, state);
      if (fact is { IsStatic: true, Type.Plain: var plain } && plain == target.Present)
        return Some(rewritten, true);
      var (first, again) = this.Once(rewritten);
      var held = fact is { IsStatic: true, Type.Plain: DynamicOptional { Missing: var some } } ? MissingOf(some) & target.Missing : target.Missing;
      var missings = Each(held).ToList();
      var made = Some(again, true);
      for (var index = missings.Count - 1; index >= 0; --index)
        made = new IrConditional(new IrBinary(IrBinaryOp.Equal, new IrVariantTagOf(index == 0 ? first : again), new IrConst(IrType.I32, (long)TagOf(missings[index]))), None(missings[index]), made);
      return missings.Count == 0 ? Some(first, true) : made;
    }

    /// <summary>The initial value of an optional local declared without one: <c>Empty</c> where it may hold it, as a variant starts.</summary>
    private static IrExpr? Initial(OptionalLocal target)
      => (target.Missing & IrMissing.Empty) != 0 ? new IrNone(target.Local.Type) { Missing = IrMissing.Empty } : null;

    /// <summary>A read of an optional local where a variant is expected: the variant of the missing value it holds, or of its value.</summary>
    private IrExpr Boxed(IrLocalRef reference, OptionalLocal target) {
      var read = new IrLocalRef(target.Local) { Origins = reference.Origins };
      IrExpr boxed = new IrVariantOf(target.Present.BoxTag!.Value, new IrUnwrap(read) { IsTested = true });
      foreach (var missing in Each(target.Missing).Reverse())
        boxed = new IrConditional(new IrIsNone(read) { Missing = missing }, new IrVariantOf(TagOf(missing), null), boxed);
      this._optionalBoxes[boxed] = (read, target);
      return boxed;
    }

    /// <summary>A payload read of a box of an optional local whose tag the facts prove: the value the local holds; <see langword="null"/> for any other.</summary>
    private IrExpr? Unwrapped(IrVariantValue value)
      => value.IsTested && this._optionalBoxes.TryGetValue(value.Value, out var box) && box.Target.Present.BoxTag == value.Tag
        ? new IrUnwrap(box.Read) { IsTested = true }
        : null;

    /// <summary>The payload of a variant whose tag the facts prove: the value an optional local holds where the variant is its box.</summary>
    private IrExpr Payload(IrExpr boxed, IrVariantTag tag) {
      var value = new IrVariantValue(boxed, tag) { IsTested = true };
      return this.Unwrapped(value) ?? value;
    }

    /// <summary>Whether a value assigned an optional local is one it holds: one that is not reaches no read.</summary>
    private bool Holds(IrExpr value, DynamicState<IrLocal>? state, OptionalLocal target)
      => state is null || DynamicType.Meet(this.Eval(value, state).Type.Plain, target.Element, this._domain.Policy) is not DynamicNothing;

  }

}
