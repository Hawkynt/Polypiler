using System;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Tests.Frontends.Perl;

/// <summary>
/// Calls into a lowered Perl module as perl would: a parameter that is a scalar of any kind takes its
/// argument as a variant - an IV, an NV, a string, <c>undef</c> - and a result that is one comes back as
/// its payload, so a test reads the number or the text perl would print.
/// </summary>
internal static class PerlScalars {

  /// <summary>A .NET value as perl's scalar: an integer as an IV, a <see cref="ulong"/> as a UV, a double as an NV, <see langword="null"/> as <c>undef</c>.</summary>
  public static IrVariant Box(object? value) => value switch {
    null => new IrVariant(IrVariantTag.Undefined, null),
    IrVariant variant => variant,
    string text => new IrVariant(IrVariantTag.String, text),
    bool truth => new IrVariant(IrVariantTag.Bool, truth),
    double number => new IrVariant(IrVariantTag.F64, number),
    ulong unsigned => new IrVariant(IrVariantTag.U64, unsigned),
    _ => new IrVariant(IrVariantTag.I64, Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture))
  };

  /// <summary>A result as a .NET value: a variant's payload, anything else as it is.</summary>
  public static object? Unbox(object? value) => value is IrVariant variant ? variant.Value : value;

  /// <summary>Calls a function of the module, boxing the arguments its variant parameters take and unboxing a variant result.</summary>
  public static object? Call(IrModule module, string function, params object?[] arguments) {
    var target = module.Functions.First(f => f.Name == function);
    var passed = arguments.Select((argument, index) => (index < target.Parameters.Count && target.Parameters[index].Type.IsVariant ? Box(argument) : argument)!).ToArray();
    return Unbox(IrInterpreter.Call(module, function, passed));
  }

}
