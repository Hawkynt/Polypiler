using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// The classes made in two steps (#3281), each with the names of its factory and of the method that holds the
    /// statements of its constructors. A C++ constructor runs before a <c>std::shared_ptr</c> owns the object and
    /// before the object is one of its own class; the constructors of these classes need both.
    /// </summary>
    private readonly Dictionary<IrClassType, (string Make, string Construct)> _twoSteps = new(ReferenceEqualityComparer.Instance);

    /// <summary>Names the members of the hierarchies made in two steps among the classes of the module, which stand base classes first.</summary>
    /// <param name="steps">The constructors <see cref="CppTwoSteps"/> found.</param>
    /// <param name="classes">The classes.</param>
    private void NameTwoSteps(IReadOnlySet<string> steps, List<IrClassType> classes) {
      this._twoSteps.Clear();
      foreach (var hierarchy in classes.GroupBy(type => type.Lineage.Last(), ReferenceEqualityComparer.Instance)) {
        if (!hierarchy.Any(type => type.Constructors.Any(constructor => steps.Contains(constructor.Function))))
          continue;

        // One pair of names for the hierarchy: a derived class's hide those of its base class, and no other member has them.
        var taken = hierarchy.SelectMany(type => this._memberNames[type]).ToHashSet(StringComparer.Ordinal);
        var make = CppNaming.Free("make", taken.Contains);
        var construct = CppNaming.Free("construct", taken.Contains);
        foreach (var type in hierarchy) {
          this._twoSteps[type] = (make, construct);
          this._memberNames[type].UnionWith([make, construct]);
        }
      }
    }

    /// <summary>The functions of the constructors of a class.</summary>
    private IEnumerable<IrFunction> ConstructorsOf(IrClassType type) => type.Constructors.Select(constructor => this._functionMap[constructor.Function]);

    /// <summary>Declares the factories of a class made in two steps, where another class has its constructors; an abstract one has none.</summary>
    private void EmitFactoryDeclarations(IrClassType type, StringBuilder text) {
      if (type.IsAbstract)
        return;

      foreach (var function in this.ConstructorsOf(type))
        text.Append("  static std::shared_ptr<").Append(this._typeNames[type]).Append("> ").Append(this.FormatConstruction(this._twoSteps[type].Make, function)).Append(";\n");
    }

    /// <summary>
    /// Ends a class made in two steps with the methods that hold the statements of its constructors and the C++ constructor,
    /// which nobody outside the hierarchy can call: its argument is of a type only the hierarchy can name.
    /// </summary>
    private void EmitTwoStepMembers(IrClassType type, StringBuilder text) {
      var name = this._typeNames[type];
      text.Append("\nprotected:\n");
      if (type.Base is null)
        text.Append("  struct ").Append(Unmade).Append(" { explicit ").Append(Unmade).Append("() = default; };\n");
      foreach (var function in this.ConstructorsOf(type))
        text.Append("  void ").Append(this.FormatConstruction(this._twoSteps[type].Construct, function)).Append(";\n");
      text.Append("\npublic:\n  explicit ").Append(name).Append('(').Append(Unmade);
      text.Append(type.Base is { } above ? $" unmade) : {this._typeNames[above]}(unmade) {{}}\n" : ") {}\n");
    }

    /// <summary>Defines the factory of a constructor, whose parameters have their names already.</summary>
    private void EmitFactoryDefinition(IrClassType type, IrFunction constructor, HashSet<string> taken, StringBuilder text) {
      var (name, (make, construct)) = (this._typeNames[type], this._twoSteps[type]);
      var modes = this._forms.Modes(constructor);
      var parameters = constructor.Parameters.Skip(1).Select((parameter, index) => $"{this.FormatParamType(constructor, parameter, modes[index + 1], inHeader: false)} {this._locals[parameter]}");
      var arguments = constructor.Parameters.Skip(1).Select((parameter, index) => this.Forwarded(parameter, modes[index + 1]));
      var made = CppNaming.Free("made", taken.Contains);
      this._sourceIncludes.Add("<memory>");
      text.Append("std::shared_ptr<").Append(name).Append("> ").Append(name).Append("::").Append(make).Append('(').AppendJoin(", ", parameters).Append(") {\n")
        .Append("  auto ").Append(made).Append(" = std::make_shared<").Append(name).Append(">(").Append(Unmade).Append("{});\n")
        .Append("  ").Append(made).Append("->").Append(construct).Append('(').AppendJoin(", ", arguments).Append(");\n")
        .Append("  return ").Append(made).Append(";\n}\n\n");
    }

    /// <summary>A parameter handed on by its last reader: one passed by value is moved unless it is a number.</summary>
    private string Forwarded(IrLocal parameter, ParamMode mode) {
      var name = this._locals[parameter];
      if (mode != ParamMode.Value || parameter.Type.IsFloat || parameter.Type.IsInteger || parameter.Type.Representation == IrType.Bool)
        return name;

      this._sourceIncludes.Add("<utility>");
      return $"std::move({name})";
    }

  }

}
