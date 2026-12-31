using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.Target;

/// <summary>
/// Whole numbers in the fields of objects (#3987): <c>this.RATE_WORDS = config.RATE_BYTES / 4</c> is an <c>f64</c>, but every
/// store in the module writes 4, 6 or 8. A field keeps its type, which others may read; where the module converts or
/// compares what it reads, the values are those of an integer.
/// </summary>
public static partial class FloatCounters {

  private sealed partial class Calls {

    /// <summary>What the stores say of a field. A new object holds a zero in it.</summary>
    private sealed class Kept {

      private int _growths;

      /// <summary>The values of the field in any object; <see langword="null"/> where it may be anything.</summary>
      public Interval? Values { get; private set; } = new Interval(0, 0);

      /// <summary>Adds the values a function stores. Whether they are new.</summary>
      public bool Takes(Interval? values) {
        var joined = Joined(this._growths, this.Values, values);
        if (joined == this.Values)
          return false;

        this.Values = joined;
        ++this._growths;
        return true;
      }

    }

    private readonly Dictionary<string, Kept> _fields;

    /// <summary>
    /// The fields among some that only a store in the body of a function writes: a lambda runs when nobody knows, and a
    /// reference to a field may write it.
    /// </summary>
    private static HashSet<string> Followed(IrModule module, IReadOnlySet<string>? fields) {
      if (fields is null || fields.Count == 0)
        return [];

      var nodes = module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).ToList();
      var initial = module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes).ToList();
      var hidden = nodes.OfType<IrLambda>().SelectMany(lambda => IrTree.Nodes(lambda.Body).Prepend(lambda)).Concat(initial)
        .Select(node => node switch { IrLambda lambda => lambda.Body, IrBlockValue value => value.Body, _ => null }).OfType<IrBlock>();
      var others = hidden.SelectMany(IrBodies.Statements).OfType<IrFieldStore>().Select(store => store.Field)
        .Concat(nodes.Concat(initial).OfType<IrRef>().SelectMany(reference => IrTree.Nodes(reference.Place)).OfType<IrFieldLoad>().Select(load => load.Field))
        .Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
      return module.Types.SelectMany(type => type.Fields).Where(HasNumber).Select(field => field.Name).Where(fields.Contains).Except(others).ToHashSet(StringComparer.Ordinal);
    }

    private static bool HasNumber(IrField field) => field.Type == IrType.F64 || field.Type is { IsInteger: true, Bits: <= 64 };

    /// <summary>Whether the values of a field are found.</summary>
    public bool IsFollowed(IrField field) => HasNumber(field) && this.IsFollowed(field.Name);

    /// <summary>Whether the values of the numbers in the fields of a name are found.</summary>
    public bool IsFollowed(string field) => this._fields.ContainsKey(field);

    /// <summary>The objects only the module makes for itself.</summary>
    public OwnObjects Objects { get; }

    /// <summary>The values of a field in any object.</summary>
    public Interval? ValuesOf(string field) => this._fields[field].Values;

  }

  private sealed partial class Walk {

    /// <summary>The values stored in the fields that are followed, by their names.</summary>
    public Dictionary<string, Interval?> Kept { get; } = new(StringComparer.Ordinal);

    /// <summary>The fields that are followed and read, wherever.</summary>
    public HashSet<string> Fields { get; } = new(StringComparer.Ordinal);

    private IrFieldStore Stored(IrFieldStore store) {
      var (target, value) = (this.Visit(store.Target), this.Visit(store.Value));
      if (!this.IsHandedOn(store))
        this.Keep(store.Field.Name, value.Range);
      return store with { Target = target.Expression, Value = value.Expression };
    }

    /// <summary>Notes the values a field gets here.</summary>
    private void Keep(string field, Interval? values) {
      if (this._state is not null && !this._searching && calls!.IsFollowed(field))
        this.Kept[field] = !this.Kept.TryGetValue(field, out var before) ? values : before is { } some && values is { } more ? some.With(more) : null;
    }

    /// <summary>What a field holds; of a double, the integer it is as well.</summary>
    private Visited Loaded(IrFieldLoad load) {
      this.Fields.Add(load.Field.Name);
      IrExpr read = load with { Target = this.Visit(load.Target).Expression };
      return calls!.ValuesOf(load.Field.Name) is not { } range ? new(read, null)
        : range.IsExact && load.Type == IrType.F64 ? new(read, range, new IrConvert(range.Storage, read, IrConversion.Saturate) { Origins = load.Origins }, true)
        : new(read, range);
    }

  }

}
