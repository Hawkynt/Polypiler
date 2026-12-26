using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VBScript;

public static partial class VBScriptEmitter {

  private sealed partial class Writer {

    /// <summary>The variable of the script that holds the <c>RegExp</c> of each pattern and flags, in the order of their first use.</summary>
    private readonly Dictionary<(string Pattern, string Flags), string> _regexes = [];

    /// <summary>The test of a regular expression (#3379): <c>Test</c> of a <c>RegExp</c> the script makes once.</summary>
    private string EmitRegexTest(IrIntrinsic intrinsic, string subject) {
      var key = RegexOperations.Of(intrinsic);
      if (!this._regexes.TryGetValue(key, out var name))
        this._regexes[key] = name = VBScriptNaming.Free("ply_rx" + (this._regexes.Count + 1).ToString(CultureInfo.InvariantCulture), this._moduleTaken);
      return $"{name}.Test({subject})";
    }

    /// <summary>
    /// The declarations of the regular expressions and the statements that make them. .NET's form of a
    /// pattern writes every set of characters out and escapes every character that is no letter or
    /// digit, so its <c>\z</c> is the end anchor alone: VBScript's <c>$</c>, which without
    /// <c>MultiLine</c> matches at the end of the text and nowhere else.
    /// </summary>
    private (string Dims, string Init) EmitRegexes() => (
      string.Concat(this._regexes.Values.Select(name => $"Dim {name}\n")),
      string.Concat(this._regexes.Select(regex => $"  Set {regex.Value} = {this.Use(VBScriptHelpers.Regex)}({VBScriptNaming.StringLiteral(RegexOperations.ToDotNet(regex.Key.Pattern, regex.Key.Flags).Replace(@"\z", "$", StringComparison.Ordinal))})\n")));

    /// <summary>ECMA-262's <c>parseInt</c> (#3380), the radix 0 where none is given.</summary>
    private string EmitParseInt(string[] args, string zeroForNaN)
      => $"{this.Use(VBScriptHelpers.ParseInt)}({args[0]}, {(args.Length > 1 ? args[1] : "0")}, {zeroForNaN})";

    /// <summary>
    /// The operand of <c>ToInt32</c> and <c>ToUint32</c> that is a <c>parseInt</c>: they make 0 of the
    /// NaN VBScript has no value for. <see langword="null"/> for any other operand or operation.
    /// </summary>
    private string? EmitIntegerSource(IrIntrinsicOp op, IrExpr operand, StringBuilder pre, int indent)
      => op is IrIntrinsicOp.ToInt32 or IrIntrinsicOp.ToUint32 && operand is IrIntrinsic { Op: IrIntrinsicOp.ParseIntEcma } parse
        ? this.EmitParseInt([.. parse.Arguments.Select(argument => this.EmitExpr(argument, pre, indent))], "True")
        : null;

  }

}
