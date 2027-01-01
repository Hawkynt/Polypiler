using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Optimize.Target;

public static partial class FloatCounters {

  /// <summary>
  /// The objects only the module makes for itself (#4244): <c>new Match(distance, length)</c> stores what the caller passes, so
  /// the values of such a field are those of the arguments, whatever others give the constructor for objects of their own.
  /// </summary>
  /// <param name="Constructors">By the function of a constructor, the fields it gives an argument as it is, and the index of that argument behind the object.</param>
  /// <param name="Outside">The functions only others call, and what they make there goes back to them.</param>
  public sealed record OwnObjects(IReadOnlyDictionary<string, IReadOnlyList<(string Field, int Argument)>> Constructors, IReadOnlySet<string> Outside) {

    /// <summary>No such objects.</summary>
    public static OwnObjects None { get; } = new(new Dictionary<string, IReadOnlyList<(string Field, int Argument)>>(), new HashSet<string>());

  }

  private sealed partial class Walk {

    /// <summary>Whether a constructor hands on an argument there, which counts where the object is made.</summary>
    private bool IsHandedOn(IrFieldStore store)
      => store.Value is IrLocalRef value && calls!.Objects.Constructors.TryGetValue(function!.Name, out var stores)
        && stores.Any(stored => stored.Field == store.Field.Name && function.Parameters[stored.Argument + 1] == value.Local);

    /// <summary>An object made: its fields take the values of the arguments.</summary>
    private Visited Made(IrNew made) {
      var arguments = made.Arguments.Select(this.Visit).ToList();
      if (!calls!.Objects.Outside.Contains(function!.Name))
        foreach (var (field, argument) in calls.Objects.Constructors[made.Constructor.Function])
          this.Keep(field, arguments[argument].Range);
      return new(made with { Arguments = [.. arguments.Select(argument => argument.Expression)] }, null);
    }

  }

}
