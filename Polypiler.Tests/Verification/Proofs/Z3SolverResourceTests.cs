using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Polypiler.Core.Verification.Proofs;

namespace Polypiler.Tests.Verification.Proofs;

/// <summary>Native contexts must be released without waiting for managed allocation to trigger collection.</summary>
[TestFixture, NonParallelizable]
public sealed class Z3SolverResourceTests {

  private const string Child = "POLYPILER_SMT_LIFETIME_CHILD";
  private const string Completed = "SMT_NATIVE_LIFETIME_OK";

  [Test]
  public void ModelSelection_PreservesRequestedOrderAndDefaultsMissingConstants() {
    var result = new Z3Solver().Check("(declare-const x (_ BitVec 32))\n(declare-const extra (_ BitVec 32))\n(assert (= x (_ bv17 32)))\n(assert (= extra (_ bv6 32)))\n(check-sat)",
      ["missing", "x", "x"], ProofBudget.DefaultSolverWork, TimeSpan.FromSeconds(1));
    Assert.That(result.Status, Is.EqualTo(SmtStatus.Sat));
    Assert.That(result.Model.Keys, Is.EqualTo(new[] { "missing", "x" }));
    Assert.That(result.Model["missing"], Is.Zero);
    Assert.That(result.Model["x"], Is.EqualTo(17UL));
  }

  [Test, Category("Slow"), Category("OsIntegration")]
  public async Task Queries_ReleaseNativeContextsBeforeManagedCollection() {
    if (Environment.GetEnvironmentVariable(Child) == "1") {
      var peak = CheckLifetime();
      TestContext.Progress.WriteLine($"{Completed} peak private growth: {peak / (1024 * 1024)} MiB");
      return;
    }

    var assembly = typeof(Z3SolverResourceTests).Assembly.Location;
    var info = new ProcessStartInfo("dotnet") {
      WorkingDirectory = Path.GetDirectoryName(assembly)!,
      UseShellExecute = false,
      RedirectStandardOutput = true,
      RedirectStandardError = true
    };
    info.ArgumentList.Add("vstest");
    info.ArgumentList.Add(assembly);
    info.ArgumentList.Add("--TestCaseFilter:FullyQualifiedName=" + typeof(Z3SolverResourceTests).FullName + "." + nameof(this.Queries_ReleaseNativeContextsBeforeManagedCollection));
    info.ArgumentList.Add("--Logger:console;verbosity=normal");
    info.Environment[Child] = "1";
    // Under the coverage collector the child's test host loads the instrumented modules of this folder
    // and is the first to write their hits files, as it exits. vstest kills a test host that has not
    // exited 100 ms after the session (ProxyOperationManager.Close); a kill inside that write leaves
    // a truncated hits file, on which the collector of the outer run fails (#1635). The child's vstest
    // waits for its host instead, which returns as soon as the host has exited.
    info.Environment["VSTEST_TESTHOST_SHUTDOWN_TIMEOUT"] = "60000";
    using var process = Process.Start(info)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
    try {
      await process.WaitForExitAsync(timeout.Token);
    } catch (OperationCanceledException) {
      process.Kill(entireProcessTree: true);
      await process.WaitForExitAsync();
      Assert.Fail("The isolated native-resource check exceeded three minutes.");
    }

    var output = await stdout + await stderr;
    if (output.Contains("no pass ran without a collection", StringComparison.Ordinal))
      Assert.Inconclusive("the child could not measure without a collection: " + output[output.IndexOf("no pass ran without a collection", StringComparison.Ordinal)..].Split('\n')[0]);
    Assert.That(process.ExitCode, Is.Zero, output);
    Assert.That(output, Does.Contain(Completed), "the child must actually execute the check");
    TestContext.Out.WriteLine(output[output.IndexOf(Completed, StringComparison.Ordinal)..].Split('\n')[0]);
  }

  private static long CheckLifetime() {
    var solver = new Z3Solver();
    var queries = new[] {
      "(declare-const x (_ BitVec 32))\n(assert (distinct x x))\n(check-sat)",
      "(declare-const x (_ BitVec 32))\n(assert (= x (_ bv17 32)))\n(check-sat)",
      "(declare-const flag Bool)\n(assert flag)\n(check-sat)"
    };
    for (var index = 0; index < queries.Length; ++index)
      solver.Check(queries[index], index == 2 ? ["flag"] : ["x"], ProofBudget.DefaultSolverWork, TimeSpan.FromSeconds(1));

    // Warm the API and clear pre-existing finalizers before isolating native ownership.
    for (var pass = 0; pass < 2; ++pass) {
      GC.Collect();
      GC.WaitForPendingFinalizers();
    }

    // What matters is that no collection runs while the queries do, so that no finalizer can free a
    // context: a region without collections is asked for to make that likely, but a runtime may refuse
    // the budget, or leave the region when the pass allocates more than it (the CI runners do now and
    // then, more so under the coverage collector). A pass counts only where gen-0 saw no collection;
    // up to five passes are made.
    long? peak = null;
    for (var pass = 0; pass < 5 && peak is null; ++pass) {
      GC.Collect();
      GC.WaitForPendingFinalizers();
      var region = GC.TryStartNoGCRegion(32 * 1024 * 1024);
      try {
        var collections = GC.CollectionCount(0);
        var measured = Measure(solver, queries);
        if (GC.CollectionCount(0) == collections)
          peak = measured;
      } finally {
        if (region && GCSettings.LatencyMode == GCLatencyMode.NoGCRegion)
          GC.EndNoGCRegion();
      }
    }

    if (peak is null)
      Assert.Inconclusive("no pass ran without a collection: finalizers could have freed the contexts");

    // Context finalizers must also remain safe after all native handles have been released.
    for (var pass = 0; pass < 2; ++pass) {
      GC.Collect();
      GC.WaitForPendingFinalizers();
    }

    return peak.Value;
  }

  /// <summary>
  /// Runs 128 trivial queries and gives the largest growth of the private memory. A context that is
  /// kept adds about 19 MiB with every query, so it shows in every stretch of <see cref="Stretch"/>
  /// queries; the process itself may take 128 MiB at once, which shows in one (#4431).
  /// </summary>
  private static long Measure(Z3Solver solver, string[] queries) {
    using var process = Process.GetCurrentProcess();
    process.Refresh();
    var memory = new long[8 * Stretch + 1];
    memory[0] = process.PrivateMemorySize64;
    for (var query = 0; query < memory.Length - 1; ++query) {
      var kind = query % queries.Length;
      var answer = solver.Check(queries[kind], kind == 2 ? ["flag"] : ["x"], ProofBudget.DefaultSolverWork, TimeSpan.FromSeconds(1));
      Assert.That(answer.Status, Is.EqualTo(kind == 0 ? SmtStatus.Unsat : SmtStatus.Sat));
      if (kind != 0)
        Assert.That(answer.Model[kind == 2 ? "flag" : "x"], Is.EqualTo(kind == 2 ? 1UL : 17UL));

      process.Refresh();
      memory[query + 1] = process.PrivateMemorySize64;
    }

    Assert.That(SteadyGrowth(memory), Is.LessThan(SteadyLimit),
      $"native memory grows by this much in every {Stretch} trivial queries without a managed collection");
    return memory.Max() - memory[0];
  }

  /// <summary>The queries of one stretch.</summary>
  private const int Stretch = 16;

  /// <summary>The growth every stretch must reach to count as a leak: 1 MiB a query.</summary>
  private const long SteadyLimit = Stretch * 1024L * 1024;

  /// <summary>The growth of the stretch that grew least: what the queries add, without what the process took once.</summary>
  private static long SteadyGrowth(long[] memory) {
    var least = long.MaxValue;
    for (var end = Stretch; end < memory.Length; end += Stretch)
      least = Math.Min(least, memory[end] - memory[end - Stretch]);

    return least;
  }

  [Test]
  public void SteadyGrowth_OfOneJump_IsBelowTheLimit([Values(1, 19, 42, 64, 128)] int at) {
    var memory = Enumerable.Range(0, 8 * Stretch + 1).Select(query => query < at ? 0L : 131L * 1024 * 1024).ToArray();
    Assert.That(SteadyGrowth(memory), Is.LessThan(SteadyLimit));
  }

  [Test]
  public void SteadyGrowth_OfAContextKeptPerQuery_ReachesTheLimit([Values(1, 19)] int perQuery) {
    var memory = Enumerable.Range(0, 8 * Stretch + 1).Select(query => query * perQuery * 1024L * 1024).ToArray();
    Assert.That(SteadyGrowth(memory), Is.GreaterThanOrEqualTo(SteadyLimit));
  }
}
