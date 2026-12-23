using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Polypiler.Core.Analysis;
using Polypiler.Core.Analysis.Constant;
using Polypiler.Core.Analysis.Manager;
using Polypiler.Core.Analysis.Range;
using Polypiler.Core.IR;
using Reqnroll;

namespace Polypiler.Tests.Acceptance.Analysis;

/// <summary>
/// The steps of <c>tests/features/intrinsics/ana-manager.feature</c>: the analysis manager over IR written
/// as <c>%name = Op.u32 operand, operand</c> declarations; an operand no declaration defines is a
/// <c>u32</c> parameter, and <c>load %p</c> reads element 0 of the <c>u32</c> array parameter <c>p</c>.
/// </summary>
[Binding, Scope(Feature = "Analysis manager")]
public sealed class AnalysisManagerSteps {

  private static readonly Regex _declaration = new(@"^%(\w+) = (Add|Mul|And)\.u32 (%\w+|\d+), (%\w+|\d+)$", RegexOptions.CultureInvariant);

  private readonly Dictionary<string, AnalysisKey<int>> _keys = new(StringComparer.Ordinal);
  private readonly Dictionary<string, IrLocal> _locals = new(StringComparer.Ordinal);
  private AnalysisManager? _manager;
  private AnalysisKey<int>? _counted;
  private int _computations;
  private IrFunction? _function;
  private FixedPointScheduler? _scheduler;
  private Func<IReadOnlyList<KeyValuePair<IrBlock, ValueRange>>>? _analysis;
  private IReadOnlyList<KeyValuePair<IrBlock, ValueRange>>? _facts;
  private FactException? _failure;

  private ProgramPoint End => ProgramPoint.End(this._function!.Body);

  private IrLocal Local(string name, IrType? type = null) {
    if (!this._locals.TryGetValue(name, out var local))
      this._locals[name] = local = new IrLocal(name, type ?? IrType.U32);

    return local;
  }

  private IrExpr Operand(string text) => text.StartsWith('%') ? new IrLocalRef(this.Local(text[1..])) : new IrConst(IrType.U32, long.Parse(text, System.Globalization.CultureInfo.InvariantCulture));

  private IrExpr Value(string text) => text.StartsWith("load ", StringComparison.Ordinal)
    ? new IrArrayLoad(new IrLocalRef(this.Local(text[6..], IrType.Array(IrType.U32))), new IrConst(IrType.U32, 0))
    : new IrLocalRef(this.Local(text.TrimStart('%')));

  /// <summary>The function of the declarations, with the constant analysis as the manager's provider.</summary>
  private void Analyse(string ir, params string[] values) {
    var declared = new List<IrStmt>();
    foreach (var text in ir.Split(';', StringSplitOptions.TrimEntries)) {
      var match = _declaration.Match(text);
      Assert.That(match.Success, Is.True, $"not a declaration: {text}");
      var op = match.Groups[2].Value switch { "Add" => IrBinaryOp.Add, "Mul" => IrBinaryOp.Multiply, _ => IrBinaryOp.And };
      var (left, right) = (this.Operand(match.Groups[3].Value), this.Operand(match.Groups[4].Value));
      declared.Add(new IrDeclare(this.Local(match.Groups[1].Value), new IrBinary(op, left, right)));
    }

    foreach (var value in values)
      this.Value(value);

    var locals = declared.Cast<IrDeclare>().Select(declare => declare.Local).ToList();
    var parameters = this._locals.Values.Except(locals).OrderBy(local => local.Name, StringComparer.Ordinal).ToList();
    this._function = new IrFunction("f", true, IrType.Void, parameters, locals, new IrBlock(declared));
    this._manager = new AnalysisManager(this._function).Provide(new AnalysisKey<IFactProvider<ConstantFact>>("constant", static (function, _) => new ConstantAnalysis(function)));
    foreach (var value in values)
      this._manager.Facts.Get<ConstantFact>(this.Value(value), this.End);
  }

  private bool Cached(string value) => this._manager!.IsCached<ConstantFact>(this.Value(value), this.End);

  [Given("^an analysis \"(.*)\" with a compute counter$")]
  public void CountedAnalysis(string name) {
    this._counted = new AnalysisKey<int>(name, (function, _) => ++this._computations + function.Body.Statements.Count);
    this._manager = new AnalysisManager(new IrFunction("f", true, IrType.Void, [], [], new IrBlock([])));
  }

  [When("^Get is called twice$")]
  public void GetTwice() {
    this._manager!.Get(this._counted!);
    this._manager.Get(this._counted!);
  }

  [Then("^the compute counter is (\\d+)$")]
  public void CounterIs(int expected) => Assert.That(this._computations, Is.EqualTo(expected));

  [Given("^analyses A, B depending on A, and C independent, all cached$")]
  public void ThreeAnalyses() {
    var a = this._keys["A"] = new AnalysisKey<int>("A", static (_, _) => 1);
    this._keys["B"] = new AnalysisKey<int>("B", (_, analyses) => analyses.Get(a) + 1, a);
    this._keys["C"] = new AnalysisKey<int>("C", static (_, _) => 3);
    this._manager = new AnalysisManager(new IrFunction("f", true, IrType.Void, [], [], new IrBlock([])));
    foreach (var key in this._keys.Values)
      this._manager.Get(key);
  }

  [When("^Invalidate is called with a set preserving only (\\w+)$")]
  public void InvalidateKeeping(string name) => this._manager!.Invalidate(PreservedAnalyses.None.Preserve(this._keys[name]));

  [Then("^(\\w+) and (\\w+) are not cached$")]
  public void AnalysesNotCached(string first, string second)
    => Assert.That(this._manager!.IsCached(this._keys[first]) || this._manager.IsCached(this._keys[second]), Is.False);

  [Then("^(\\w+) is cached$")]
  public void AnalysisCached(string name) => Assert.That(this._manager!.IsCached(this._keys[name]), Is.True);

  [Given("^the IR \"(.*)\" with constant facts cached for (.*)$")]
  public void FactsCached(string ir, string values) => this.Analyse(ir, [.. values.Split(", ")]);

  [Given("^cached facts for \"(.*)\" and for the memory content \"(.*)\"$")]
  public void FactsAndMemoryCached(string ir, string memory) => this.Analyse(ir, ir.Split(' ')[0], memory);

  [When("^InvalidateValue is called for %(\\w+)$")]
  public void InvalidateValue(string name) => this._manager!.InvalidateValue(this.Local(name));

  [When("^InvalidateRegion is called for the unknown region$")]
  public void InvalidateUnknownRegion() => this._manager!.InvalidateRegion(MemoryRegion.Unknown);

  [Then("^the facts of (%\\w+) and (%\\w+) are not cached$")]
  public void FactsNotCached(string first, string second) => Assert.That(this.Cached(first) || this.Cached(second), Is.False);

  [Then("^the fact of (%\\w+) is still cached$")]
  public void FactStillCached(string value) => Assert.That(this.Cached(value), Is.True);

  [Then("^the fact of \"(.*)\" is not cached$")]
  public void FactNotCached(string value) => Assert.That(this.Cached(value), Is.False);

  [Given("^a loop whose range analysis needs (\\d+) sweeps and a budget of (\\d+) sweeps with widening disabled$")]
  public void LoopUnderBudget(int needed, int sweeps) {
    var i = new IrLocal("i", IrType.U32);
    var body = new IrBlock([new IrAssign(i, new IrBinary(IrBinaryOp.Add, new IrLocalRef(i), new IrConst(IrType.U32, 1)))]);
    var function = this._function = new IrFunction("f", true, IrType.Void, [], [i], new IrBlock([
      new IrDeclare(i, new IrConst(IrType.U32, 0)),
      new IrWhile(new IrBinary(IrBinaryOp.Less, new IrLocalRef(i), new IrConst(IrType.U32, needed)), body)
    ]));
    this._scheduler = new FixedPointScheduler(new AnalysisBudget(sweeps, WidenAfter: int.MaxValue));
    // The range of i per block: the body holds [0, 0]; the loop's block joins that with its own range
    // plus one, up to the bound - one sweep per value, so the facts stop changing in sweep `needed`.
    this._analysis = () => this._scheduler.Solve("range", function, RangeDomain.Instance, (block, factOf) => {
      if (ReferenceEquals(block, function.Body))
        return ValueRange.Of(0);

      var own = factOf(block);
      var grown = own.IsEmpty ? own : new ValueRange(own.Min, own.Max >= needed - 2 ? needed - 2 : own.Max + 1);
      return RangeDomain.Instance.Join(ValueRange.Of(0), grown);
    });
  }

  [When("^the analysis runs$")]
  public void AnalysisRuns() => this._facts = this._analysis!();

  [Then("^every fact of the loop's values is Unknown$")]
  public void AllUnknown() => Assert.That(this._facts!.Select(pair => pair.Value), Is.All.EqualTo(ValueRange.Unknown));

  [Then("^PLY0301 is recorded once for that analysis and function$")]
  public void BudgetRecordedOnce() {
    this._analysis!();
    Assert.That(this._scheduler!.Diagnostics.Select(diagnostic => diagnostic.ToString()),
      Is.EqualTo(new[] { "info PLY0301: analysis 'range' stopped at its budget in 'f'; affected facts are Unknown" }));
  }

  [Given("^analysis keys (\\w+) depending on (\\w+) and \\2 depending on \\1$")]
  public void Cycle(string first, string second) {
    this._keys[first] = new AnalysisKey<int>(first, static (_, _) => 1, () => [this._keys[second]]);
    this._keys[second] = new AnalysisKey<int>(second, static (_, _) => 2, () => [this._keys[first]]);
  }

  [When("^they are registered$")]
  public void Registered() {
    try {
      new AnalysisManager(new IrFunction("f", true, IrType.Void, [], [], new IrBlock([]))).Register([.. this._keys.Values]);
    } catch (FactException failure) {
      this._failure = failure;
    }
  }

  [Then("^registration fails with (PLY\\d+) naming the path \"(.*)\"$")]
  public void RegistrationFails(string code, string path) {
    Assert.That(this._failure, Is.Not.Null, "registration succeeded");
    Assert.Multiple(() => {
      Assert.That(this._failure!.Diagnostic.Code, Is.EqualTo(code));
      Assert.That(this._failure.Diagnostic.Message, Does.EndWith("through " + path));
    });
  }

}
