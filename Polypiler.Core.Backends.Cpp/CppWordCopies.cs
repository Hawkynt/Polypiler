using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

/// <summary>Private copies of functions that others than the module can call, which take and give words of 64 bits (#3748).</summary>
/// <param name="module">The module.</param>
/// <param name="apart">Whether the functions that are no methods get their copies from <see cref="CppWordHelpers"/>, which tells their calls apart.</param>
internal sealed class CppWordCopies(IrModule module, bool apart)
  : CppCopies(module, "Words", Limit, function => (!apart || IsMethod(module, function)) && (CppWordArrays.Holds(function.ReturnType) || function.Parameters.Any(parameter => CppWordArrays.Holds(parameter.Type)))) {

  /// <summary>The most nodes of a function that gets a copy: what a helper of a hash or a generator has, so that the copies stay small beside the module.</summary>
  internal const int Limit = 200;

  private CppWordFacts _facts = null!;

  /// <summary>Whether a look at the module would have needed too many copies.</summary>
  private bool _isTooLarge;

  private static bool IsMethod(IrModule module, IrFunction function) => module.Types.OfType<IrClassType>().Any(type => type.Functions.Contains(function.Name));

  /// <summary>The module with its copies.</summary>
  /// <param name="module">The module.</param>
  /// <param name="facts">What is known of the module that is returned.</param>
  public static IrModule Run(IrModule module, out CppWordFacts facts) {
    var copies = new CppWordCopies(module, true);
    var copied = copies.Run();
    if (copies._isTooLarge) {
      copies = new(module, false);
      copied = copies.Run();
    }

    facts = copies._facts;
    return copied;
  }

  protected override IrModule Look(IrModule module) {
    var copied = CppWordHelpers.Run(module, this.Names, apart, out this._facts);
    this._isTooLarge |= copied is null;
    return copied ?? module;
  }

  protected override bool IsUseful(IrFunction copy) => this._facts.Returns(copy.Name) || copy.Parameters.Any(parameter => this._facts.Holds(copy.Name, parameter));

}
