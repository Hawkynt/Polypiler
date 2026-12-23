using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.VisualBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.VisualBasic.Lowering;

/// <summary>
/// <c>ADODB.Stream</c> as a text stream (#1924): the class of the frontend's own that a script creating
/// one carries (<see cref="AdoStream"/>), whose object <c>CreateObject("ADODB.Stream")</c> makes. Its
/// members are VBScript; <c>PlyIrFileLoad(path, encoding)</c> reads a whole file and
/// <c>PlyIrFileSave path, text, encoding</c> writes one, the encoding a literal: 0 for UTF-8 with its
/// byte order mark, 1 for ISO 8859-1. Nothing is translated: a line keeps the separator it has. What a
/// binary stream or a byte position needs is refused by name, as is a literal charset the class does not
/// read and write.
/// </summary>
internal sealed partial class VbaLowerer {

  /// <summary>The name of the class of the stream a script creates, which the frontend added to the module; <see langword="null"/> where it creates none.</summary>
  public string? AdoStream { get; init; }

  /// <summary>The class of the stream, once the classes are named.</summary>
  private ClassInfo? _adoStream;

  /// <summary>The members of ADO's stream that the class does not take: each is refused by name.</summary>
  private static readonly HashSet<string> _notStreamed = new([
    "Read", "Write", "Position", "Size", "LineSeparator", "SkipLine", "CopyTo", "Flush", "SetEOS", "Mode", "Cancel"
  ], StringComparer.OrdinalIgnoreCase);

  /// <summary>The encoding of a file of the stream, by its literal.</summary>
  private static IrTextEncoding StreamEncoding(VbaExpr literal) => ((VbaInteger)literal).Value == 0 ? IrTextEncoding.Utf8Sig : IrTextEncoding.Latin1;

  /// <summary><c>PlyIrFileLoad(path, encoding)</c>: the text of the whole file, read in the encoding, nothing translated.</summary>
  private VbaValue LoadedFile(IReadOnlyList<VbaExpr> arguments, int line) {
    var path = this.Coerce(this.Expression(arguments[0]), VbaType.String, line);
    var file = this.Temporary(IrHostFiles.TextFileType, IrHost.Open(path, IrFileOpen.Text(IrHostMode.Read, StreamEncoding(arguments[1]), IrNewline.Untranslated)));
    var text = this.Temporary(IrType.String, IrHost.Of(IrHostOp.Read, new IrLocalRef(file)));
    this._pending.Add(new IrExprStmt(IrHost.Of(IrHostOp.Close, new IrLocalRef(file))));
    return new(new IrLocalRef(text), VbaType.String);
  }

  /// <summary><c>PlyIrFileSave path, text, encoding</c>: the file created or emptied, and the text written in the encoding.</summary>
  private List<IrStmt> SavedFile(VbaCallStatement call) {
    var path = this.Coerce(this.Expression(call.Arguments[0]), VbaType.String, call.Line);
    var text = this.Coerce(this.Expression(call.Arguments[1]), VbaType.String, call.Line);
    var file = this.Temporary(IrHostFiles.TextFileType, IrHost.Open(path, IrFileOpen.Text(IrHostMode.Write, StreamEncoding(call.Arguments[2]), IrNewline.Untranslated)));
    return [new IrExprStmt(IrHost.Of(IrHostOp.WriteFile, new IrLocalRef(file), text)), new IrExprStmt(IrHost.Of(IrHostOp.Close, new IrLocalRef(file)))];
  }

  /// <summary>
  /// Refuses by name, in a script that creates a stream, what its class does not take: a member of ADO's
  /// stream it lacks, where no class of the script has a member of that name, a literal <c>Type</c>
  /// other than text, a literal <c>Charset</c> it does not read and write, and <c>ReadText</c> of a line.
  /// </summary>
  private void RefuseAdoStream(VbaModule parsed) {
    if (this._adoStream is null)
      return;
    var script = parsed.Declarations.Where(declaration => declaration is not VbaClassDeclaration type || !ReferenceEquals(this._classes[type.Name], this._adoStream)).ToList();
    var own = new HashSet<string>(script.OfType<VbaClassDeclaration>().SelectMany(type => type.Members.Select(member => member.Name)
      .Concat(type.Fields.SelectMany(field => field.Variables).Select(variable => variable.Name))), StringComparer.OrdinalIgnoreCase);
    try {
      foreach (var node in Nodes(script))
        this.RefuseAdoStream(node, own);
    } catch (VbaRefusal refusal) {
      this.Report(refusal);
    }
  }

  private void RefuseAdoStream(VbaNode node, HashSet<string> own) {
    switch (node) {
      case VbaMember { Name: var member } when _notStreamed.Contains(member) && !own.Contains(member):
        throw this.Unsupported(node.Line, $"the member '{member}' of an ADODB.Stream");
      case VbaAssign { Target: VbaMember { Name: var type }, Value: VbaInteger { Value: not 2 } } when type.Equals("Type", StringComparison.OrdinalIgnoreCase) && !own.Contains(type):
        throw this.Unsupported(node.Line, "an ADODB.Stream of the type adTypeBinary");
      case VbaAssign { Target: VbaMember { Name: var charset }, Value: VbaString { Value: var name } }
          when charset.Equals("Charset", StringComparison.OrdinalIgnoreCase) && !own.Contains(charset) && !IsStreamCharset(name):
        throw this.Unsupported(node.Line, $"the Charset '{name}' of an ADODB.Stream, which only utf-8, iso-8859-1 and Unicode in memory take");
      case VbaCall { Target: VbaMember { Name: var read }, Arguments: [VbaUnary { Operator: "-", Operand: VbaInteger { Value: 2 } }] } when read.Equals("ReadText", StringComparison.OrdinalIgnoreCase) && !own.Contains(read):
        throw this.Unsupported(node.Line, "ReadText of a line (adReadLine) of an ADODB.Stream");
    }
  }

  /// <summary>Whether the class reads and writes a charset, or keeps it in memory: <c>utf-8</c>, <c>iso-8859-1</c> and <c>Unicode</c>.</summary>
  private static bool IsStreamCharset(string name)
    => name.Equals("utf-8", StringComparison.OrdinalIgnoreCase) || name.Equals("iso-8859-1", StringComparison.OrdinalIgnoreCase) || name.Equals("Unicode", StringComparison.OrdinalIgnoreCase);

}
