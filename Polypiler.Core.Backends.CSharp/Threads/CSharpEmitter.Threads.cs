using Polypiler.Core.Backends.CSharp.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Backends.CSharp;

public static partial class CSharpEmitter {

  private sealed partial class Writer {

    /// <summary>
    /// A monitor (#2362) as C#'s <c>lock</c>, in every profile: the C# compiler lowers it to <c>Monitor.Enter</c> and
    /// <c>Monitor.Exit</c> in a <c>finally</c> block, so the monitor is left on every way out of the body (ECMA-334, "The lock
    /// statement"). Never <c>[MethodImpl(MethodImplOptions.Synchronized)]</c>, which locks the same object out of sight.
    /// </summary>
    private CsLock Lock(IrMonitor monitor) => new(this.Text(monitor.Target), new CsBlock(this.Statements(monitor.Body)));

    /// <summary>
    /// Whether C# takes the <c>volatile</c> modifier on a field of the type (ECMA-334, "Volatile fields"): a reference, or a
    /// <c>bool</c>, a <c>char</c>, a <c>float</c> or an integer of 32 bits or fewer. A volatile <c>long</c>, <c>ulong</c> or
    /// <c>double</c> is read and written through <c>Volatile</c> instead.
    /// </summary>
    private static bool TakesVolatile(IrType type)
      => type.IsNullable || type.IsCollection || type == IrType.Bool || type.Kind == IrTypeKind.F32 || (type.IsInteger && !type.IsLong);

    /// <summary>The modifiers of a field with <c>volatile</c> added where the field is volatile and C# takes the modifier; a volatile field is never <c>readonly</c>.</summary>
    private static string[] WithVolatile(string[] modifiers, bool isVolatile, IrType type)
      => isVolatile && TakesVolatile(type) ? [.. modifiers, "volatile"] : modifiers;

    /// <summary>Whether a load or store of a field or global goes through <c>Volatile</c>: it is volatile and C# takes no modifier on its type.</summary>
    private static bool ThroughVolatile(bool isVolatile, IrType type) => isVolatile && !TakesVolatile(type);

    /// <summary>A load of a volatile 64-bit field or global: <c>Volatile.Read(ref place)</c>, or <c>Thread.VolatileRead</c> before .NET Framework 4.5.</summary>
    private CsExpression VolatileRead(CsExpression place, IrType type)
      => new CsInvocation(this.VolatileMember("Read"), [new CsOutArgument(place) { Keyword = "ref" }]) { Type = type };

    /// <summary>A store into a volatile 64-bit field or global: <c>Volatile.Write(ref place, value)</c>, or <c>Thread.VolatileWrite</c>.</summary>
    private CsExpression VolatileWrite(CsExpression place, IrExpr value) => this.VolatileWrite(place, this.Stored(value));

    /// <summary>A store of a value written already into a volatile 64-bit place.</summary>
    private CsExpression VolatileWrite(CsExpression place, CsExpression value)
      => new CsInvocation(this.VolatileMember("Write"), [new CsOutArgument(place) { Keyword = "ref" }, value]);

  }

}
