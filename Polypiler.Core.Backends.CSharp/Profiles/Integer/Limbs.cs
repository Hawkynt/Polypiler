using System.Collections.Generic;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.CSharp;

internal static partial class CSharpIntegerRows {

  /// <summary>
  /// The two 32-bit limbs of a <c>long</c>, which C# writes with a shift and the casts that keep the
  /// bits: the high limb taken out, and the <c>long</c> joined from a high and a low one; and the narrow
  /// limbs of a <c>uint</c> or <c>ulong</c>, read and written by a helper.
  /// </summary>
  private static IEnumerable<CSharpCapability> Limbs => [
    Written(IrIntrinsicOp.HighWord, IrTypeKind.I64, "(uint)((ulong){0} >> 32)"),
    Written(IrIntrinsicOp.JoinWords, IrTypeKind.U32, "(long)(((ulong){0} << 32) | {1})"),
    Accessed(IrIntrinsicOp.Limb, IrTypeKind.U32, "{h}({0}, {1}, {2})", CSharpLimbHelpers.Limb32),
    Accessed(IrIntrinsicOp.Limb, IrTypeKind.U64, "{h}({0}, {1}, {2})", CSharpLimbHelpers.Limb64),
    Accessed(IrIntrinsicOp.WithLimb, IrTypeKind.U32, "{h}({0}, {1}, {2}, {3})", CSharpLimbHelpers.WithLimb32),
    Accessed(IrIntrinsicOp.WithLimb, IrTypeKind.U64, "{h}({0}, {1}, {2}, {3})", CSharpLimbHelpers.WithLimb64)
  ];

  /// <summary>
  /// A limb access of the narrow test profiles (ADR 0303): a helper of the backend that the class
  /// declares, written the same in every profile, though only a profile with narrow limbs legalizes into it.
  /// </summary>
  private static CSharpCapability Accessed(IrIntrinsicOp op, IrTypeKind kind, string template, CSharpHelper helper)
    => CSharpCapability.OfOperation($"{op} of {Type(kind)}", CSharpProfile.Net20, op, [kind], new CSharpForm(null, Template: template), null, helper);

}
