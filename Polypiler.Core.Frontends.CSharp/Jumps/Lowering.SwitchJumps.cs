using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.CSharp;

/// <summary>
/// <c>goto case</c> and <c>goto default</c> at the end of a section (#3234). Sections that reach each other become one
/// section of the IR, in the order of the jumps, each part behind a test of the value: of <c>case 3</c>, which goes to
/// <c>case 2</c>, which goes to <c>case 1</c>, the parts run for <c>v == 3</c>, for <c>v >= 2</c> and always.
/// </summary>
internal sealed partial class Lowering {

  /// <summary>The <c>switch</c> of lowered sections, those that go to each other joined.</summary>
  private IrSwitch Chained(SwitchStatementSyntax choice, IrExpr value, List<IrSwitchSection> sections, List<IrStmt> before) {
    var next = this.NextSections(choice);
    if (next.All(section => section < 0))
      return new(value, sections);

    // The value is read by every test, also where a section has written the variable it came from.
    if (!this.IsKeptBy(choice, value))
      value = this.Once(value, before);

    var paths = Enumerable.Range(0, sections.Count).Select(section => PathFrom(section, next)).ToList();
    var joined = paths.Select((path, section) => (Path: path, Section: section)).GroupBy(entry => entry.Path[^1], entry => entry).Select(group => {
      // The section furthest from the last one runs first.
      var parts = group.OrderByDescending(entry => entry.Path.Count).Select(entry => entry.Section).ToList();
      if (parts is [var alone])
        return sections[alone];

      var body = new List<IrStmt>();
      foreach (var part in parts.Where(part => sections[part].Body.Statements.Count > 0)) {
        var test = TestOf(value, [.. parts.Select(section => (sections[section], paths[section].Contains(part)))]);
        if (test is null)
          body.AddRange(sections[part].Body.Statements);
        else
          body.Add(new IrIf(test, sections[part].Body, null));
      }

      return new IrSwitchSection([.. parts.SelectMany(part => sections[part].Labels)], parts.Exists(part => sections[part].IsDefault), new IrBlock(body));
    });
    return new(value, [.. joined]);
  }

  /// <summary>The section each section goes to at its end, or -1.</summary>
  private List<int> NextSections(SwitchStatementSyntax choice) {
    var next = choice.Sections.Select(_ => -1).ToList();
    var jumps = choice.DescendantNodes().OfType<GotoStatementSyntax>().Where(jump => !jump.IsKind(SyntaxKind.GotoStatement) && jump.Ancestors().OfType<SwitchStatementSyntax>().First() == choice).ToList();
    if (jumps.Count == 0)
      return next;

    var cases = ((ISwitchOperation)model.Inner.GetOperation(choice)!).Cases;
    foreach (var jump in jumps) {
      var from = choice.Sections.IndexOf(section => LastOf(section.Statements[^1]) == jump);
      if (from < 0)
        throw new UnsupportedException(jump, "a goto case that is not the end of its section");

      var target = ((IBranchOperation)model.Inner.GetOperation(jump)!).Target;
      next[from] = cases.Select((section, index) => (section, index)).First(entry => entry.section.Clauses.Any(clause => SymbolEqualityComparer.Default.Equals(clause.Label, target))).index;
    }

    // Each section has one way on, so that following it from any of a circle comes back.
    for (var start = 0; start < next.Count; ++start) {
      var section = next[start];
      for (var steps = 0; section >= 0; section = next[section])
        if (++steps > next.Count)
          throw new UnsupportedException(choice, "sections of a switch that go to each other in a circle");
    }

    return next;
  }

  /// <summary>The statement that ends a statement: the last of a block, what stands behind a label.</summary>
  private static StatementSyntax LastOf(StatementSyntax statement) => statement switch {
    BlockSyntax { Statements: [.., var last] } => LastOf(last),
    LabeledStatementSyntax labelled => LastOf(labelled.Statement),
    _ => statement
  };

  /// <summary>A section and those it goes on to, in the order they run.</summary>
  private static List<int> PathFrom(int section, List<int> next) {
    var path = new List<int>();
    for (; section >= 0; section = next[section])
      path.Add(section);

    return path;
  }

  /// <summary>Whether the value of a <c>switch</c> is a variable that no section writes.</summary>
  private bool IsKeptBy(SwitchStatementSyntax choice, IrExpr value) {
    // The selector of a switch on strings or patterns is a temporary.
    if (value is not IrLocalRef { Local: var local })
      return false;

    if (local.Name.StartsWith('$'))
      return true;

    if (local.IsReference || model.GetSymbolInfo(choice.Expression).Symbol is not { } variable)
      return false;

    var flow = model.Inner.AnalyzeDataFlow(choice)!;
    return !flow.WrittenInside.Concat(flow.Captured).Contains(variable, SymbolEqualityComparer.Default);
  }

  /// <summary>
  /// The test whether the value is one of the sections that run a part, among the values of all sections joined; <see langword="null"/>
  /// where every one of them does. Without a <c>default</c> among them no other value comes here, so that the ends of a run of
  /// neighbours need no test; with one, a run is of consecutive numbers.
  /// </summary>
  private static IrExpr? TestOf(IrExpr value, List<(IrSwitchSection Section, bool Runs)> parts) {
    if (parts.TrueForAll(part => part.Runs))
      return null;

    var others = parts.Find(part => part.Section.IsDefault);
    var isOpen = others.Section is not null;
    // With default the test names the values it lets through where default does not run the part, those it holds back where it does.
    var isNegated = isOpen && others.Runs;
    var type = value.Type;
    BigInteger Number(long label) => type.IsSigned ? label : (ulong)label;
    var values = parts.SelectMany(part => part.Section.Labels.Select(label => (Label: label, IsNamed: part.Runs != isNegated))).OrderBy(entry => Number(entry.Label)).ToList();
    var operand = Compared(value.Type.IsEnum ? Convert(value, value.Type.Integral) : value);
    IrExpr Compare(IrBinaryOp op, int at) => new IrBinary(op, operand, new IrConst(operand.Type, values[at].Label));

    IrExpr? test = null;
    for (var first = 0; first < values.Count; ++first) {
      if (!values[first].IsNamed)
        continue;

      var last = first;
      while (last + 1 < values.Count && values[last + 1].IsNamed && (!isOpen || Number(values[last + 1].Label) == Number(values[last].Label) + 1))
        ++last;

      var run = first == last ? Compare(IrBinaryOp.Equal, first)
        : !isOpen && first == 0 ? Compare(IrBinaryOp.LessOrEqual, last)
        : !isOpen && last == values.Count - 1 ? Compare(IrBinaryOp.GreaterOrEqual, first)
        : new IrBinary(IrBinaryOp.LogicalAnd, Compare(IrBinaryOp.GreaterOrEqual, first), Compare(IrBinaryOp.LessOrEqual, last));
      test = test is null ? run : new IrBinary(IrBinaryOp.LogicalOr, test, run);
      first = last;
    }

    // Only a default that has no part of its own beside it leaves no value to name.
    return isNegated ? test is IrBinary { Op: IrBinaryOp.Equal } equal ? equal with { Op = IrBinaryOp.NotEqual } : new IrUnary(IrUnaryOp.LogicalNot, test!) : test!;
  }

}
