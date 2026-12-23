using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// The string functions that search a string for another or for the characters of a set - <c>TALLY</c>,
/// <c>EXTRACT$</c>, <c>REMOVE$</c>, <c>VERIFY</c> and <c>INSTR</c> with <c>ANY</c> - with <c>TRIM$</c>,
/// the statements <c>REPLACE</c>, <c>LSET</c>, <c>RSET</c> and <c>ASC =</c>, the environment and the
/// directories.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>The string, environment and directory functions of this part.</summary>
  private static readonly HashSet<string> _stringFunctions = new(StringComparer.OrdinalIgnoreCase) {
    "TALLY", "EXTRACT$", "REMOVE$", "VERIFY", "TRIM$", "ENVIRON$", "DIR$"
  };

  /// <summary>A string, environment or directory function, or <see langword="null"/>.</summary>
  private PbValue? StringFunction(string full, IReadOnlyList<PbExpr> arguments, PbAt at) {
    void Arity(params int[] counts) {
      if (!counts.Contains(arguments.Count))
        throw this.Unresolved(at, $"{full} takes {string.Join(" or ", counts)} argument(s), not {arguments.Count}");
    }

    PbValue Text(int index) {
      var value = this.Expression(arguments[index]);
      return value.Type.IsString ? value : throw this.Unresolved(arguments[index].At, $"type mismatch: {full} takes a string, not a {value.Type}");
    }

    // The second argument: a string, or with ANY the characters of a set.
    (PbValue Value, bool Any) Match() => arguments[1] is PbAny any ? (this.Text(any.Value), true) : (Text(1), false);
    switch (full) {
      case "TALLY" or "EXTRACT$" or "REMOVE$": {
        Arity(2);
        var main = Text(0);
        var (match, any) = Match();
        var helper = full switch { "TALLY" => "PlyTally", "EXTRACT$" => "PlyExtract", _ => any ? "PlyRemove" : "PlySubstitute" };
        return any ? this.CallHelper(helper + "Any", main, match)
          : full == "REMOVE$" ? this.CallHelper(helper, main, match, new(new IrStrConst(""), PbType.String)) : this.CallHelper(helper, main, match);
      }

      case "VERIFY":
        // VERIFY([start,] s, set): the first character that is not in the set.
        Arity(2, 3);
        return this.CallHelper("PlyScan", arguments.Count == 3 ? new(this.Index(arguments[0]), PbType.Long) : new(Int32(1), PbType.Long),
          Text(arguments.Count - 2), Text(arguments.Count - 1), new(Int32(0), PbType.Long));
      case "TRIM$":
        Arity(1);
        return this.CallHelper("PlyLtrim", this.CallHelper("PlyRtrim", Text(0)));
      case "ENVIRON$": {
        Arity(1);
        var name = this.Expression(arguments[0]);
        if (!name.Type.IsString)
          throw this.Unsupported(at, "ENVIRON$ of a number");
        return this.CallHelper("PlyEnviron", name);
      }

      case "DIR$":
        // DIR$(mask [, attribute]) starts a search, DIR$ alone goes on with it.
        Arity(0, 1, 2);
        if (arguments.Count == 2 && this.Index(arguments[1]) is not IrConst)
          throw this.Unsupported(arguments[1].At, "DIR$ with an attribute that is no constant");
        return arguments.Count == 0 ? this.CallHelper("PlyDir", new(new IrStrConst(""), PbType.String), new(Int32(0), PbType.Long))
          : this.CallHelper("PlyDir", Text(0), new(Int32(-1), PbType.Long));
      default:
        return null;
    }
  }

  /// <summary><c>REPLACE</c>, <c>LSET</c>, <c>RSET</c>, the <c>ASC</c> statement and the directories.</summary>
  private void StringStatement(PbStatement statement, List<IrStmt> into) {
    switch (statement) {
      case PbReplace { Any: true } replace:
        throw this.Unsupported(replace.At, "REPLACE ANY");
      case PbReplace replace: {
        var place = this.StringTarget(replace.Target, "REPLACE");
        this.Store(place, this.CallHelper("PlySubstitute", new(place.Load(), place.Type), this.Text(replace.Find), this.Text(replace.With)), replace.At, into);
        return;
      }

      case PbJustify justify: {
        var place = this.StringTarget(justify.Target, justify.Right ? "RSET" : "LSET");
        this.Store(place, this.CallHelper("PlyJustify", new(place.Load(), place.Type), this.Text(justify.Value), new(Int32(justify.Right ? -1 : 0), PbType.Long)), justify.At, into);
        return;
      }

      case PbAscAssign asc: {
        var place = this.StringTarget(asc.Target, "ASC");
        this.Store(place, this.CallHelper("PlyAscSet", new(place.Load(), place.Type), new(this.Index(asc.Position), PbType.Long), new(this.Index(asc.Value), PbType.Long)), asc.At, into);
        return;
      }

      default: {
        var directory = (PbDirectory)statement;
        this.Helper(into, directory.Keyword switch { "MKDIR" => "PlyMkdir", "RMDIR" => "PlyRmdir", _ => "PlyChdir" }, this.Text(directory.Path));
        return;
      }
    }
  }

  /// <summary>The string a statement changes.</summary>
  private PbPlace StringTarget(PbExpr target, string statement) {
    var place = this.Target(target);
    return place.Type.IsString ? place : throw this.Unresolved(target.At, $"type mismatch: {statement} changes a string, not a {place.Type}");
  }

}
