using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// <c>ARRAY SORT</c> and <c>ARRAY SCAN</c>, written out as the PowerBASIC loops PB-Compiler's runtime runs: a
/// stable insertion sort, so equal elements and their <c>TAGARRAY</c> partners keep their order, and a scan
/// that answers the 1-based position of the first element the relation holds for, counted from the start
/// element, or 0. A string is compared over the <c>FROM</c>/<c>TO</c> window of its characters.
/// </summary>
internal sealed partial class PbLowerer {

  private const string ArrayStart = "PLYARRAYSTART";
  private const string ArrayCount = "PLYARRAYCOUNT";
  private const string ArrayOuter = "PLYARRAYOUTER";
  private const string ArrayInner = "PLYARRAYINNER";
  private const string ArrayTag = "PLYARRAYTAG";
  private const string ArrayFrom = "PLYARRAYFROM";
  private const string ArrayWidth = "PLYARRAYWIDTH";
  private const string ArrayFound = "PLYARRAYFOUND";
  private const string ArrayMatch = "PLYARRAYMATCH";

  private static readonly string[] _relations = ["=", "<>", "<", "<=", ">", ">="];

  private void ArrayStatement(PbArrayStatement statement, List<IrStmt> into) {
    var at = statement.At;
    var keyword = statement.Scan ? "ARRAY SCAN" : "ARRAY SORT";
    var array = this.ArrayOf(statement.Array.Name, statement.Array.Suffix) ?? throw this.Unresolved(statement.Array.At, $"'{statement.Array.Name}' is no array");
    if (array.Rank != 1)
      throw this.Unresolved(statement.Array.At, $"{keyword} takes an array of one dimension");
    if (array.Fields is not null)
      throw this.Unresolved(statement.Array.At, $"{keyword} takes an array of numbers or strings, not of records");

    PbExpr? from = null, to = null, match = null, target = null;
    string? relation = null;
    PbName? tag = null;
    PbExpr? tagStart = null;
    var descend = false;
    foreach (var option in statement.Options) {
      switch (option.Kind) {
        case "COLLATE":
          throw this.Unsupported(at, $"{keyword} COLLATE");
        case "FROM":
          (from, to) = (option.Value, option.Other);
          break;
        case "ASCEND" or "DESCEND":
          descend = option.Kind == "DESCEND";
          break;
        case "TAGARRAY" when !statement.Scan:
          (tag, tagStart) = ((PbName)option.Value!, option.Other);
          break;
        case "TO" when statement.Scan:
          target = option.Value;
          break;
        case var kind when statement.Scan && _relations.Contains(kind):
          (relation, match) = (kind, option.Value);
          break;
        default:
          throw this.Unresolved(at, $"{keyword} takes no {option.Kind}");
      }
    }

    if (statement.Scan && (relation is null || target is null))
      throw this.Unresolved(at, "ARRAY SCAN needs a relation, its match and TO a variable");
    if (from is not null && !array.Element.IsString)
      throw this.Unresolved(at, $"{keyword} FROM ... TO takes a range of characters, which a number has none of");

    PbExpr Long(string name) => new PbName(name, "&", at);
    PbExpr Number(long value) => new PbInteger(value, "", false, 1, at);
    PbExpr Plus(PbExpr left, PbExpr right) => new PbBinary(left, "+", right, at);
    PbExpr Minus(PbExpr left, PbExpr right) => new PbBinary(left, "-", right, at);
    PbStatement Set(PbExpr place, PbExpr value) => new PbAssign(place, value, at);
    PbExpr Bound(PbName name, string which) => new PbCall(new PbName(which, "", at), [name], at);
    PbExpr Element(PbName name, PbExpr index) => new PbCall(name, [index], at);
    PbStatement When(PbExpr condition, IReadOnlyList<PbStatement> then, IReadOnlyList<PbStatement>? otherwise = null)
      => new PbIf([new PbIfBranch(condition, then)], otherwise, at);

    var code = new List<PbStatement> {
      Set(Long(ArrayStart), statement.Start ?? Bound(statement.Array, "LBOUND")),
      Set(Long(ArrayCount), statement.Count ?? Minus(Plus(Bound(statement.Array, "UBOUND"), Number(1)), Long(ArrayStart)))
    };
    if (from is not null) {
      code.Add(Set(Long(ArrayFrom), from));
      code.Add(Set(Long(ArrayWidth), Plus(Minus(to!, Long(ArrayFrom)), Number(1))));
      code.Add(When(new PbBinary(Long(ArrayWidth), "<", Number(0), at), [Set(Long(ArrayWidth), Number(0))]));
      code.Add(When(new PbBinary(Long(ArrayFrom), "<", Number(1), at), [Set(Long(ArrayFrom), Number(1))]));
    }

    // The key of the element at an index: the element, or its window of characters.
    PbExpr Key(PbExpr index) {
      var element = Element(statement.Array, index);
      return from is null ? element : new PbCall(new PbName("MID", "$", at), [element, Long(ArrayFrom), Long(ArrayWidth)], at);
    }

    if (statement.Scan) {
      // The match is compared as an element is, so it takes the element's type first.
      var kept = new PbName(ArrayMatch, array.Element.IsString ? "$" : array.Element.Suffix, at);
      code.Add(Set(kept, match!));
      code.Add(Set(Long(ArrayFound), Number(0)));
      var index = Plus(Long(ArrayStart), Long(ArrayOuter));
      code.Add(new PbFor(Long(ArrayOuter), Number(0), Minus(Long(ArrayCount), Number(1)), null, [
        When(new PbBinary(Key(index), relation!, kept, at), [Set(Long(ArrayFound), Plus(Long(ArrayOuter), Number(1))), new PbExit("FOR", at)])
      ], at));
      code.Add(Set(target!, Long(ArrayFound)));
    } else {
      if (tag is not null)
        code.Add(Set(Long(ArrayTag), tagStart ?? Bound(tag, "LBOUND")));
      var previous = Minus(Plus(Long(ArrayStart), Long(ArrayInner)), Number(1));
      var current = Plus(Long(ArrayStart), Long(ArrayInner));
      var swaps = new List<PbStatement> { new PbSwap(Element(statement.Array, previous), Element(statement.Array, current), at) };
      if (tag is not null) {
        var tagPrevious = Minus(Plus(Long(ArrayTag), Long(ArrayInner)), Number(1));
        swaps.Add(new PbSwap(Element(tag, tagPrevious), Element(tag, Plus(Long(ArrayTag), Long(ArrayInner))), at));
      }

      swaps.Add(Set(Long(ArrayInner), Minus(Long(ArrayInner), Number(1))));
      var outOfOrder = new PbBinary(Key(previous), descend ? "<" : ">", Key(current), at);
      code.Add(new PbFor(Long(ArrayOuter), Number(1), Minus(Long(ArrayCount), Number(1)), null, [
        Set(Long(ArrayInner), Long(ArrayOuter)),
        new PbDo(true, false, new PbBinary(Long(ArrayInner), ">", Number(0), at), [When(outOfOrder, swaps, [new PbExit("DO", at)])], at)
      ], at));
    }

    foreach (var step in code)
      this.Lower(step, into);
  }
}
