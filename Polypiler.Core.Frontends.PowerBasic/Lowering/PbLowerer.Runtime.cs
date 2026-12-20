using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.PowerBasic.Parsing;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// The run-time library's random numbers, clock, process and screen. <c>RND</c> is PowerBASIC's own
/// generator, so a seeded program draws the numbers it draws under DOS. The screen is the text the
/// program writes, as PowerBASIC writes it to a file or a pipe: <c>COLOR</c>, <c>WIDTH</c>,
/// <c>PALETTE</c>, <c>BEEP</c> and <c>SOUND</c> do nothing, while <c>CLS</c> and <c>LOCATE</c> move the
/// cursor that <c>POS</c> and <c>CSRLIN</c> read and that <c>TAB</c> and the print zones go by.
/// </summary>
internal sealed partial class PbLowerer {

  /// <summary>The most arguments each statement of the run-time library takes.</summary>
  private static readonly Dictionary<string, int> _runtimeArity = new(StringComparer.Ordinal) {
    ["CLS"] = 1, ["LOCATE"] = 5, ["COLOR"] = 3, ["WIDTH"] = 2, ["PALETTE"] = 2, ["RANDOMIZE"] = 1, ["SLEEP"] = 1, ["DELAY"] = 1,
    ["BEEP"] = 1, ["SOUND"] = 2, ["REG"] = 2, ["INTERRUPT"] = 1
  };

  /// <summary>The interrupts <c>CALL INTERRUPT</c> answers as DOS and the BIOS do: 10h, 16h, 1Ah and 21h.</summary>
  private static readonly HashSet<long> _interrupts = [0x10, 0x16, 0x1A, 0x21];

  /// <summary>Whether the program asks where the cursor is or moves it, so that <c>PRINT</c> keeps its column and row.</summary>
  private static bool UsesCursor(IReadOnlyList<PbStatement> statements)
    => statements.SelectMany(statement => statement is PbProcedure procedure ? Walk(procedure.Body) : Walk([statement]))
      .Any(statement => statement is PbRuntimeStatement { Keyword: "CLS" or "LOCATE" or "INTERRUPT" } || Expressions(statement).SelectMany(Descendants).Any(ReadsCursor));

  /// <summary>Whether an expression is <c>POS</c> or <c>CSRLIN</c>, which read the cursor.</summary>
  private static bool ReadsCursor(PbExpr expression)
    => expression is PbName { Suffix: "" } name && (name.Name.Equals("POS", StringComparison.OrdinalIgnoreCase) || name.Name.Equals("CSRLIN", StringComparison.OrdinalIgnoreCase));

  private void RuntimeStatement(PbRuntimeStatement statement, List<IrStmt> into) {
    var (keyword, arguments, at) = (statement.Keyword, statement.Arguments, statement.At);
    if (arguments.Count > _runtimeArity[keyword])
      throw this.Unresolved(at, $"{keyword} takes at most {_runtimeArity[keyword]} argument(s), not {arguments.Count}");
    if (keyword is "RANDOMIZE" or "SLEEP" or "DELAY" or "SOUND" && arguments.Any(argument => argument is null))
      throw this.Unresolved(at, $"an argument of {keyword} is left out");
    if (keyword == "DELAY" && arguments.Count == 0 || keyword == "SOUND" && arguments.Count != 2)
      throw this.Unresolved(at, $"{keyword} takes {(keyword == "DELAY" ? 1 : 2)} argument(s), not {arguments.Count}");

    var values = arguments.Select(argument => argument is null ? (PbValue?)null : this.RuntimeNumber(argument, keyword)).ToList();
    PbValue Given(int index) => index < values.Count && values[index] is { } value ? value : new(Int32(0), PbType.Long);
    switch (keyword) {
      case "RANDOMIZE":
        if (values.Count == 0)
          this.Helper(into, "PlyRandomizeClock");
        else
          this.Helper(into, "PlyRandomize", Given(0));
        return;
      case "REG":
        this.Helper(into, "PlyRegSet", Given(0), Given(1));
        return;
      case "INTERRUPT":
        // a service of another interrupt reaches the machine, which a translated program has none of
        if (Given(0).Expr is IrConst { Value: var vector } && !_interrupts.Contains(vector & 0xFF))
          throw this.Unsupported(at, "CALL INTERRUPT");
        this.Helper(into, "PlyInterrupt", Given(0));
        return;
      case "SLEEP" when values.Count == 0:
        // SLEEP without a count waits for a key and uses it up.
        this.Helper(into, "PlyKeys", new PbValue(Int32(1), PbType.Long));
        return;
      case "SLEEP" or "DELAY":
        this.Helper(into, keyword == "SLEEP" ? "PlySleep" : "PlyDelay", Given(0));
        return;
      case "CLS" when this._tracksColumn:
        this.Dropped(values, into);
        this.Helper(into, "PlyCls");
        return;
      case "LOCATE" when this._tracksColumn:
        this.Dropped(values.Skip(2), into);
        this.Helper(into, "PlyLocate", Given(0), Given(1));
        return;
      default:
        this.Dropped(values, into);
        return;
    }
  }

  /// <summary>An argument of a statement of the run-time library: a number.</summary>
  private PbValue RuntimeNumber(PbExpr argument, string keyword) {
    var value = this.Expression(argument);
    return value.Type.IsNumeric ? value : throw this.Unresolved(argument.At, $"type mismatch: {keyword} takes a number, not a {value.Type}");
  }

  /// <summary>The arguments of a statement that does nothing with them: those that call a procedure still call it.</summary>
  private void Dropped(IEnumerable<PbValue?> values, List<IrStmt> into) {
    into.AddRange(this.TakePending());
    foreach (var value in values)
      if (value is { Expr: IrCall call })
        into.Add(new IrExprStmt(call));
  }

  /// <summary>A function of the run-time library's random numbers, clock, process or cursor, or <see langword="null"/>.</summary>
  private PbValue? RuntimeFunction(string full, IReadOnlyList<PbExpr> arguments, PbAt at) {
    void Arity(params int[] counts) {
      if (!counts.Contains(arguments.Count))
        throw this.Unresolved(at, $"{full} takes {string.Join(" or ", counts)} argument(s), not {arguments.Count}");
    }

    PbValue Number(int index) => this.RuntimeNumber(arguments[index], full);
    switch (full) {
      case "RND":
        Arity(0, 1, 2);
        if (arguments.Count == 2)
          return this.CallHelper("PlyRndRange", Number(0), Number(1));
        // RND(n) draws the next number whatever n is, as PowerBASIC's runtime does.
        if (arguments.Count == 1 && Number(0) is { Expr: IrCall dropped })
          this._pending.Add(new IrExprStmt(dropped));
        return new(this.CallHelper("PlyRnd").Expr, PbType.WideSingle);
      case "TIMER":
        Arity(0);
        return new(this.Converted(this.CallHelper("PlyTimer"), PbType.Single, at), PbType.Single);
      case "DATE$" or "TIME$" or "COMMAND$":
        Arity(0);
        return this.CallHelper(full switch { "DATE$" => "PlyDate", "TIME$" => "PlyTime", _ => "PlyCommand" });
      case "CSRLIN" or "INSTAT":
        Arity(0);
        return this.CallHelper(full == "CSRLIN" ? "PlyCsrlin" : "PlyInstat");
      case "FRE":
        // FRE(-11) is the expanded memory VIRTUAL arrays leave; every other spelling an advisory 32767, as
        // PB-Compiler answers it (Hawkynt/PB-Compiler@0d73acbea185a2597357d53f7ce9acb44758ba76,
        // Ir/IrLowering.PagedArrays.cs, LowerFre; LGPL-3.0-or-later), the argument still evaluated
        Arity(1);
        if (arguments[0] is PbInteger { Value: -11 } or PbUnary { Operator: "-", Operand: PbInteger { Value: 11 } })
          return this.CallHelper("PlyEmsFree");
        if (this.Expression(arguments[0]) is { Expr: IrCall advised })
          this._pending.Add(new IrExprStmt(advised));
        return new(Int32(32767), PbType.Long);
      case "REG":
        Arity(1);
        return this.CallHelper("PlyReg", Number(0));
      case "POS":
        Arity(1);
        if (Number(0) is { Expr: IrCall ignored })
          this._pending.Add(new IrExprStmt(ignored));
        return this.CallHelper("PlyPos");
      default:
        return null;
    }
  }

}
