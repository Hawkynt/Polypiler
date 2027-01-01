using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>Private copies of functions that others than the module can call, which take and give words of 64 bits (#3748).</summary>
/// <param name="module">The module.</param>
internal sealed class CppWordCopies(IrModule module)
  : CppCopies(module, "Words", Limit, function => CppWordArrays.Holds(function.ReturnType) || function.Parameters.Any(parameter => CppWordArrays.Holds(parameter.Type))) {

  /// <summary>The most nodes of a function that gets a copy: what a helper of a hash or a generator has, so that the copies stay small beside the module.</summary>
  internal const int Limit = 200;

  private CppWordFacts _facts = null!;

  /// <summary>The module with its copies.</summary>
  /// <param name="facts">What is known of the module that is returned.</param>
  public IrModule Run(out CppWordFacts facts) {
    var module = this.Run();
    facts = this._facts;
    return module;
  }

  protected override IrModule Look(IrModule module) => CppWordHelpers.Run(module, this.Names, out this._facts);

  protected override bool IsUseful(IrFunction copy) => this._facts.Returns(copy.Name) || copy.Parameters.Any(parameter => this._facts.Holds(copy.Name, parameter));

}
