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

  private CppFrameCopies(IrModule module, IReadOnlySet<string> steps)
    : base(module, "Frames", Limit, function => !function.IsAsync && !IrSequences.IsIterator(function)
      && (CppFrameArrays.IsArray(function.ReturnType) || function.Parameters.Any(parameter => !parameter.IsReference && CppFrameArrays.IsArray(parameter.Type)))) => this._steps = steps;

  /// <summary>The module with its copies; itself where none has an array in a frame.</summary>
  /// <param name="module">The legalized module.</param>
  /// <param name="steps">The constructors of the classes made in two steps.</param>
  public static IrModule Run(IrModule module, IReadOnlySet<string> steps) {
    var copies = new CppFrameCopies(module, steps);
    if (copies.Names.Count == 0)
      return module;

    var copied = copies.Run();
    return copies.Names.Count == 0 ? module : copied;
  }

  protected override bool TellsCallsApart => true;

  /// <summary>Finds the arrays as the writer does, which holds operands and views of its own first.</summary>
  protected override IrModule Look(IrModule module) {
    if (this.Names.Count == 0)
      return module;

    var written = CppViewOwners.Hold(CppOperandOrder.Keep(CppReadViews.Narrow(module), this._steps, out _), (_, _) => { });
    var tables = new CppTables(written);
    this._forms = CppForms.Of(written, tables);
    _ = new CppFrameArrays(written, tables, this._forms);
    this._written = written.Functions.ToDictionary(function => function.Name);
    return module;
  }

  protected override bool IsUseful(IrFunction copy) => this._written[copy.Name] is var written
    && (this._forms.ResultOf(written) is { Length: not null } || written.Parameters.Any(parameter => this._forms.Of(written.Name, parameter) is { Length: not null }));

}
