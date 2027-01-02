using System.Collections.Generic;
using System.IO;
using System.Linq;
using Polypiler.Core.IR;

namespace Polypiler.Prototype.Testing;

/// <summary>
/// The calls of <c>tests/fixtures/powerbasic/spans/SpanParameters.cs</c> (#4574): the values, the boundaries of every
/// length and index, one call per element type and every trap. Reflection passes no span, so a method with a span
/// parameter is answered by the C# build of the method of its name with <c>Array</c> behind it, which takes the arrays.
/// </summary>
internal static class SpanParameterCalls {

  private const string Fixture = "SpanParameters";

  /// <summary>The fixture imported into IR.</summary>
  public static IrModule Imported()
    => PrototypeFixture.Import(Fixture + ".cs", File.ReadAllText(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "powerbasic", "spans", Fixture + ".cs")));

  private static byte[] Text(string text) => [.. text.Select(character => (byte)character)];

  /// <summary>The calls.</summary>
  public static IEnumerable<PrototypeCall> All() {
    static PrototypeCall Call(string method, params object[] arguments) => new(method, arguments) { Returns = Oracle(method).ReturnType };

    byte[] few = [1, 2, 3];
    byte[] none = [];
    yield return Call("Sum", few);
    yield return Call("Sum", none);
    foreach (var index in new[] { 0, 2, 3, -1 }) {
      yield return Call("At", few, index);
      yield return Call("InPart", few, index);
    }

    yield return Call("Shorts", new short[] { -5, 300, -32768 });
    yield return Call("Shorts", System.Array.Empty<short>());
    yield return Call("Words", new ushort[] { 1, 65535, 65535 }, 1);
    yield return Call("DWords", new uint[] { 0x80000001, 5, 0xFFFFFFFF });
    yield return Call("Negate", new[] { 1, -2, int.MinValue });
    yield return Call("Lower", new sbyte[] { 1, -128 }, 1);
    foreach (var text in new[] { "Wikipedia", "a", "" })
      yield return Call("Adler", Text(text));
    foreach (var from in new[] { 0, 4, 9, 10, -1 })
      yield return Call("Tail", Text("Wikipedia"), from);
    foreach (var (start, length, index) in new[] { (1, 2, 0), (1, 2, 1), (1, 2, 2), (1, 2, -1), (0, 4, 3), (4, 0, 0), (3, 2, 0), (-1, 2, 0), (1, -1, 0), (5, 0, 0), (1, int.MaxValue, 0) })
      yield return Call("Beside", new byte[] { 10, 20, 30, 40 }, start, length, index);

    yield return Call("Skip", new byte[] { 0, 0, 7, 0 });
    yield return Call("Skip", new byte[] { 0, 0 });
    foreach (var n in new[] { 2, 5, 1, 0, 6 })
      yield return Call("Last", new byte[] { 1, 2, 3, 4, 5 }, n);
    yield return Call("Match", new byte[] { 1, 2, 3 }, new byte[] { 1, 2, 4, 5 });
    yield return Call("Match", new byte[] { 1, 2 }, new byte[] { 1, 2, 4 });
    yield return Call("Halves", new byte[] { 1, 2, 3, 1, 2, 4 });
    yield return Call("Halves", none);

    foreach (var at in new[] { 0, 2, 3 })
      yield return Call("Put", few, at, (byte)254);
    foreach (var at in new[] { 0, 1, 2, -1 })
      yield return Call("PutPart", new byte[] { 1, 2, 3, 4 }, 1, 2, at);
    yield return Call("Made", 3);
    yield return Call("Made", 2);
    yield return Call("Ordered", new byte[] { 1, 2, 3, 4, 5, 6 });
    yield return Call("Ordered", new byte[] { 1, 2, 3 });

    yield return Call("Copy", few);
    yield return Call("Copy", none);
    yield return Call("Filled", new[] { 1, 2, 3, 4 });
    yield return Call("Filled", new[] { 1, 2 });

    yield return Call("Choose", few, new byte[] { 7, 8, 9, 10 }, true);
    yield return Call("Choose", few, new byte[] { 7, 8, 9, 10 }, false);
    yield return Call("Choose", none, few, true);
    yield return Call("Other", few, new byte[] { 9, 8 });
    yield return Call("Previous", new byte[] { 4, 5, 6 });
    yield return Call("Stack", 3);
    yield return Call("Stack", 1);
    yield return Call("Look", 3);
    yield return Call("Look", 4);
    yield return Call("Length", none);
    yield return Call("Length", few);
    yield return Call("Empty");
    yield return Call("Virtual", new byte[] { 5, 6, 7 });
    yield return Call("Virtual", none);
  }

  /// <summary>The C# build of a method, or of the one that calls it with arrays.</summary>
  private static System.Reflection.MethodInfo Oracle(string method)
    => typeof(SpanParameterCalls).Assembly.GetType("Polypiler.Fixtures.Prototype." + Fixture, true)!.GetMethod(method + "Array") is null
      ? SpanFixtures.Compiled(Fixture, method) : SpanFixtures.Compiled(Fixture, method + "Array");

  /// <summary>What the C# build does for a call.</summary>
  public static string DotNet(PrototypeCall call) => SpanFixtures.Outcome(Oracle(call.Method), call);

}
