using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.VisualBasic.Net;

internal sealed partial class VbNetWriter {

  private const string WhiteSpace = "WhiteSpace";
  private const string Output = "Output";
  private const string ErrorOutput = "ErrorOutput";
  private const string Generator = "Generator";
  private const string SecureGenerator = "SecureGenerator";

  /// <summary>The names of the fields the host operations and the trims of the module share, by what each holds.</summary>
  private readonly Dictionary<string, string> _shared = [];

  /// <summary>Every node the module evaluates: those of its functions, methods among them, and of the initial values of its globals.</summary>
  private static IEnumerable<IrExpr> Evaluated(IrModule module) => module.Functions.SelectMany(function => IrTree.Nodes(function.Body))
    .Concat(module.Globals.Select(global => global.Initializer).OfType<IrExpr>().SelectMany(IrTree.Nodes));

  private static bool IsTrim(IrIntrinsic intrinsic, WhitespaceSet set)
    => intrinsic.Op is IrIntrinsicOp.StrTrim or IrIntrinsicOp.StrTrimStart or IrIntrinsicOp.StrTrimEnd && StringOperations.SetOf(intrinsic) == set;

  /// <summary>
  /// The fields the module needs, each made once: the white space of ECMA-262 (#3315), the streams of
  /// the console and the sources of random numbers (#3316, #3346). Like the regular expressions they are named
  /// before any procedure is written and declared before the globals, whose initial values may use them.
  /// </summary>
  private List<VnField> SharedFields(IrModule module) {
    var nodes = Evaluated(module).ToList();
    var operations = nodes.OfType<IrHost>().Select(operation => operation.Op).ToHashSet();
    var fields = new List<VnField>();
    void Field(bool isUsed, string name, string type, VnExpression value) {
      if (!isUsed)
        return;

      this._shared[name] = this.Take(name);
      fields.Add(new("Private ReadOnly", this._shared[name], type, value));
    }

    Field(nodes.OfType<IrIntrinsic>().Any(intrinsic => IsTrim(intrinsic, WhitespaceSet.Ecma)), WhiteSpace, "Char()",
      new VnNewArray("Char", null, [.. StringOperations.EcmaWhitespace.Select(unit => Character(new VnLiteral(((int)unit).ToString(CultureInfo.InvariantCulture))))]));
    Field(operations.Contains(IrHostOp.WriteOutput), Output, "System.IO.Stream", Call("System.Console.OpenStandardOutput"));
    Field(operations.Contains(IrHostOp.WriteError), ErrorOutput, "System.IO.Stream", Call("System.Console.OpenStandardError"));
    Field(operations.Contains(IrHostOp.Random), Generator, "System.Random", new VnNew("System.Random", []));
    Field(operations.Contains(IrHostOp.SecureRandomBytes), SecureGenerator, "System.Security.Cryptography.RandomNumberGenerator", Call("System.Security.Cryptography.RandomNumberGenerator.Create"));
    return fields;
  }

  /// <summary>An operation of the host (#3316): a write to the console or a random number, secure random bytes (#3346); any other is refused by its name.</summary>
  private VnExpression Host(IrHost operation) => operation.Op switch {
    IrHostOp.WriteOutput or IrHostOp.WriteError => new VnInvoke(this.Helper(this._module.StandardStreams == IrTextEncoding.Latin1 ? VbNetHelpers.WriteBytes : VbNetHelpers.Write),
      [this.Outer(this._shared[operation.Op == IrHostOp.WriteOutput ? Output : ErrorOutput]), this.Expression(operation.Arguments[0])]),
    IrHostOp.Random => new VnInvoke(this.Helper(VbNetHelpers.RandomNumber), [this.Outer(this._shared[Generator])]),
    IrHostOp.SecureRandomBytes => new VnInvoke(this.Helper(VbNetHelpers.SecureBytes), [this.Outer(this._shared[SecureGenerator]), this.Expression(operation.Arguments[0])]),
    var other => this.Inexpressible(other.ToString())
  };

}
