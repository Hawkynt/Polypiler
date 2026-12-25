using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

internal sealed partial class VbNetWriter {

  /// <summary>The type of the field of a regular expression, which every framework has.</summary>
  private const string RegexType = "System.Text.RegularExpressions.Regex";

  /// <summary>The field of each regular expression of the module, by pattern and flags.</summary>
  private readonly Dictionary<(string Pattern, string Flags), string> _regexes = [];

  /// <summary>
  /// The fields of the regular expressions the module tests (#3270), each pattern with its flags made
  /// once, in the order of first use: a <c>Regex</c> of the pattern <see cref="RegexOperations.ToDotNet"/>
  /// converted, which matches what ECMAScript matches. They are named before any procedure is written,
  /// so that no local hides one, and declared before every other field, whose initial value may test one.
  /// </summary>
  private List<VnField> RegexFields(IrModule module) {
    var fields = new List<VnField>();
    foreach (var test in module.Functions.SelectMany(function => IrTree.Nodes(function.Body))
      .Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes))
      .OfType<IrIntrinsic>().Where(intrinsic => RegexOperations.IsRegex(intrinsic.Op)).Select(RegexOperations.Of).Distinct()) {
      var name = this.Take($"Pattern{fields.Count + 1}");
      this._regexes[test] = name;
      fields.Add(new("Private ReadOnly", name, RegexType, new VnNew(RegexType, [
        new VnString(RegexOperations.ToDotNet(test.Pattern, test.Flags)),
        new VnName("System.Text.RegularExpressions.RegexOptions." + RegexOperations.Options)
      ])));
    }

    return fields;
  }

  /// <summary>The test of a regular expression: <c>IsMatch</c> of its field.</summary>
  private VnInvoke RegexTest(IrIntrinsic intrinsic, VnExpression subject)
    => Method(this.Outer(this._regexes[RegexOperations.Of(intrinsic)]), "IsMatch", subject);

}
