using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  private sealed partial class Writer {

    /// <summary>The type of the argument that selects the constructor of a skipped class which runs nothing.</summary>
    private const string Unmade = "ply_unmade";

    /// <summary>
    /// The classes whose constructors a derived class's constructor runs none of (<see cref="IrConstructor.SkipsBase"/>,
    /// #3228), each with whether the default constructor C++ calls for a base class nobody names would run statements
    /// of the source, its own or those of a class above it.
    /// </summary>
    private readonly Dictionary<IrClassType, bool> _skippedClasses = new(ReferenceEqualityComparer.Instance);

    /// <summary>Finds the skipped classes among the classes of the module, which stand base classes first.</summary>
    private void FindSkippedClasses(List<IrClassType> classes) {
      var skipped = new HashSet<IrClassType>(ReferenceEqualityComparer.Instance);
      foreach (var skipping in classes.Where(type => SkipsBase(type) && !this._twoSteps.ContainsKey(type)))
        for (var above = skipping.Base; above is not null; above = above.Base)
          skipped.Add(above);

      foreach (var type in classes.Where(skipped.Contains))
        this._skippedClasses[type] = this.Parameterless(type) is { } own
          ? own.Body.Statements.Count > 0
          : type.Base is { } above && this._skippedClasses[above];
    }

    private static bool SkipsBase(IrClassType type) => type.Base is not null && type.Constructors.Any(constructor => constructor.SkipsBase);

    /// <summary>The function of the constructor of a class that takes nothing but the new object; <see langword="null"/> when it has none.</summary>
    private IrFunction? Parameterless(IrClassType type)
      => type.Constructors.Select(constructor => this._functionMap[constructor.Function]).FirstOrDefault(function => function.Parameters.Count == 1);

    /// <summary>
    /// The protected constructor of a skipped class, which leaves its fields at their defaults: the default constructor
    /// where the source has none without parameters, one with an argument of its own type where that would run statements.
    /// </summary>
    private void EmitSkippedConstructor(IrClassType type, StringBuilder text) {
      if (!this._skippedClasses.TryGetValue(type, out var runs))
        return;

      var name = this._typeNames[type];
      if (!runs) {
        // A class without constructors has the default one already, and one without statements does no more.
        if (type.Constructors.Count > 0 && this.Parameterless(type) is null)
          text.Append("\nprotected:\n  ").Append(name).Append("() = default;\n");
        return;
      }

      text.Append("\nprotected:\n");
      if (type.Base is { } above && this._skippedClasses[above])
        text.Append("  explicit ").Append(name).Append('(').Append(Unmade).Append(" unmade) : ").Append(this._typeNames[above]).Append("(unmade) {}\n");
      else
        text.Append("  struct ").Append(Unmade).Append(" {};\n  explicit ").Append(name).Append('(').Append(Unmade).Append(") {}\n");
    }

    /// <summary>The initializer list of a constructor that skips its base classes; empty where the default constructor of the base class runs nothing.</summary>
    private string SkippingInitializer(IrClassType type)
      => SkipsBase(type) && this._skippedClasses[type.Base!] ? $" : {this._typeNames[type.Base!]}({Unmade}{{}})" : "";

  }

}
