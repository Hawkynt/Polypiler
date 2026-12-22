using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// A monitor (#2362): Kotlin's <c>@Synchronized</c>, C#'s <c>lock</c>, Java's <c>synchronized</c>. It evaluates
/// <paramref name="Target"/>, enters the monitor of that object, runs <paramref name="Body"/> and leaves the monitor on
/// every way out of the body: its end, <c>break</c>, <c>continue</c>, <c>return</c> and an exception (ECMA-334, "The lock
/// statement"; JLS §14.19). A monitor is re-entrant: a thread that holds it enters it again.
/// <para>
/// The IR runs on one thread, where no other thread waits for the monitor: the interpreter traps on a <c>null</c> target,
/// as C# and the JVM throw, and otherwise runs the body. A target with threads writes the monitor; one without writes the
/// body alone, and says so with a remark.
/// </para>
/// </summary>
/// <param name="Target">The object whose monitor is held, a reference to a class instance.</param>
/// <param name="Body">The statements the monitor is held for.</param>
public sealed record IrMonitor(IrExpr Target, IrBlock Body) : IrStmt {

  /// <summary>
  /// The monitor as one thread sees it: <c>{ Target; Body }</c>, the target evaluated for its effects and its null check.
  /// A backend without threads writes this and drops the lock.
  /// </summary>
  /// <returns>The block that evaluates the target and runs the body.</returns>
  public IrBlock Unlocked() => new([new IrExprStmt(this.Target), .. this.Body.Statements]);

}

/// <summary>The monitors and volatile marks of a module (#2362), and the module as a target without threads writes it.</summary>
public static class IrThreads {

  /// <summary>How many monitors the functions of a module hold.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The number of monitors, nested ones each counted.</returns>
  public static int Monitors(IrModule module) => module.Functions.Sum(function => Count(function.Body));

  /// <summary>How many fields and globals of a module are volatile.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The number of volatile fields and globals.</returns>
  public static int VolatileMarks(IrModule module)
    => module.Globals.Count(global => global.IsVolatile) + module.Types.OfType<IrTypeDeclaration>().SelectMany(type => type.Fields).Count(field => field.IsVolatile);

  /// <summary>
  /// The module with every monitor written as its body after the evaluation of its target (<see cref="IrMonitor.Unlocked"/>):
  /// what a target without threads computes. The volatile marks stay; such a target reads none.
  /// </summary>
  /// <param name="module">The module.</param>
  /// <returns>The module without monitors, or the module itself where it has none.</returns>
  public static IrModule Unlocked(IrModule module)
    => Monitors(module) == 0 ? module : module with { Functions = [.. module.Functions.Select(function => function with { Body = Unlock(function.Body) })] };

  private static int Count(IrStmt statement)
    => (statement is IrMonitor ? 1 : 0) + (statement is IrBlock block ? block.Statements.Sum(Count) : IrTree.Blocks(statement).Sum(Count));

  private static IrBlock Unlock(IrBlock block) => block with { Statements = [.. block.Statements.Select(Unlock)] };

  private static IrStmt Unlock(IrStmt statement) {
    if (statement is IrBlock block)
      return Unlock(block);

    var blocks = IrTree.Blocks(statement);
    var unlocked = blocks.Count == 0 ? statement : IrTree.With(statement, IrTree.Expressions(statement), [.. blocks.Select(Unlock)]);
    return unlocked is IrMonitor monitor ? monitor.Unlocked() : unlocked;
  }

}
