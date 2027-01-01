using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.Cpp;

public static partial class CppEmitter {

  // A number that is parsed for an integer (#4744).
  private sealed partial class Writer {

    /// <summary>A conversion of <c>parseInt</c> to an integer, without the double in between; <see langword="null"/> for any other one.</summary>
    /// <param name="convert">The conversion.</param>
    private string? EmitParsedInteger(IrConvert convert) {
      if (convert is not { Type.Integral: { IsInteger: true } type, Operand: IrIntrinsic { Op: IrIntrinsicOp.ParseIntEcma } parser })
        return null;

      var trap = convert.Contract == IrConversion.Trap ? "true" : "false";
      var helper = this.Helper(CppHelpers.FloatToInt, CppHelpers.ParseIntEcma, CppHelpers.ShortDigits, CppHelpers.ParseInt);
      return this.WrapEnum(convert.Type, $"{helper}<{this.CppType(type, inHeader: false)}, {trap}>({this.EmitParsedText(parser)})");
    }

    /// <summary>ToInt32 or ToUint32 of <c>parseInt</c>; <see langword="null"/> for any other operation.</summary>
    /// <param name="intrinsic">The operation.</param>
    private string? EmitParsedWord(IrIntrinsic intrinsic) {
      if (intrinsic is not { Op: IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32, Arguments: [IrIntrinsic { Op: IrIntrinsicOp.ParseIntEcma } parser] })
        return null;

      var word = $"{this.Helper(CppHelpers.ToInt32, CppHelpers.ParseIntEcma, CppHelpers.ShortDigits, CppHelpers.ParseInt32)}({this.EmitParsedText(parser)})";
      return intrinsic.Op == IrIntrinsicOp.ToInt32 ? word : $"static_cast<std::uint32_t>({word})";
    }

    /// <summary>The text and the radix <c>parseInt</c> is given.</summary>
    private string EmitParsedText(IrIntrinsic parser) => this.ParsedText(this.EmitArguments(parser, parser.Arguments));

    private string ParsedText(string[] arguments) => $"{this.NumberText(arguments[0], WhitespaceSet.Ecma)}, {(arguments.Length > 1 ? arguments[1] : "0")}";

  }

}
