using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>
/// Private copies of functions that others than the module can call, which take and give small arrays of a known length as
/// <c>std::array</c> (#4054): <see cref="CppFrameArrays"/> leaves the arrays of the functions themselves on the heap.
/// </summary>
internal sealed class CppFrameCopies : CppCopies {

  /// <summary>The most nodes of a function that gets a copy: what the round of a cipher has.</summary>
  internal const int Limit = 1000;

  private readonly IReadOnlySet<string> _steps;

  /// <summary>The functions of the module last looked at as they are written, by their names, and the forms of their places.</summary>
  private Dictionary<string, IrFunction> _written = [];
  private CppForms _forms = null!;

  private CppFrameCopies(IrModule module, IReadOnlySet<string> steps, IReadOnlySet<string> inner)
    : base(module, "Frames", Limit, function => !function.IsAsync && !IrSequences.IsIterator(function)
      && (CppFrameArrays.IsArray(function.ReturnType) || function.Parameters.Any(parameter => !parameter.IsReference && CppFrameArrays.IsArray(parameter.Type))), inner) => this._steps = steps;

  /// <summary>The module with its copies; itself where none has an array in a frame.</summary>
  /// <param name="module">The legalized module.</param>
  /// <param name="steps">The constructors of the classes made in two steps.</param>
  public static IrModule Run(IrModule module, IReadOnlySet<string> steps) {
    var copies = new CppFrameCopies(module, steps, Inner(module, steps));
    if (copies.Names.Count == 0)
      return module;

    var copied = copies.Run();
    return copies.Names.Count == 0 ? module : copied;
  }

  /// <summary>
  /// The copies O0030 made of functions others can call (<c>$words</c>, <c>$whole</c>) that have an array on the heap: one
  /// call that gives them such an array, or returns theirs to others (#4331), keeps it there for all of them.
  /// </summary>
  private static HashSet<string> Inner(IrModule module, IReadOnlySet<string> steps) {
    var copies = module.Functions.Where(function => IsNumberCopy(function.Name) && (CppFrameArrays.IsArray(function.ReturnType) || function.Parameters.Any(parameter => !parameter.IsReference && CppFrameArrays.IsArray(parameter.Type)))).Select(function => function.Name).ToHashSet();
    if (copies.Count == 0)
      return copies;

    var (written, forms) = Forms(module, steps);
    copies.RemoveWhere(name => written.Functions.Single(function => function.Name == name) is var function
      && (!CppFrameArrays.IsArray(function.ReturnType) || forms.ResultOf(function) is { Length: not null })
      && function.Parameters.Where(parameter => !parameter.IsReference && CppFrameArrays.IsArray(parameter.Type)).All(parameter => forms.Of(name, parameter) is { Length: not null }));
    return copies;
  }

  private static bool IsNumberCopy(string name) => name.Contains("$words", StringComparison.Ordinal) || name.Contains("$whole", StringComparison.Ordinal);

  /// <summary>The module as the writer has it, which holds operands and views of its own first, and the forms of its places.</summary>
  private static (IrModule Written, CppForms Forms) Forms(IrModule module, IReadOnlySet<string> steps) {
    var written = CppViewOwners.Hold(CppOperandOrder.Keep(CppReadViews.Narrow(module), steps, CppReadPlaces.None.Parameters, out _), (_, _) => { });
    var tables = new CppTables(written);
    var forms = CppForms.Of(written, tables);
    _ = new CppFrameArrays(written, tables, forms);
    return (written, forms);
  }

  protected override bool TellsCallsApart => true;

  /// <summary>Finds the arrays as the writer does.</summary>
  protected override IrModule Look(IrModule module) {
    if (this.Names.Count == 0)
      return module;

    (var written, this._forms) = Forms(module, this._steps);
    this._written = written.Functions.ToDictionary(function => function.Name);
    return module;
  }

  protected override bool IsUseful(IrFunction copy) => this._written[copy.Name] is var written
    && (this._forms.ResultOf(written) is { Length: not null } || written.Parameters.Any(parameter => this._forms.Of(written.Name, parameter) is { Length: not null }));

}
