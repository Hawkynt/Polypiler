using System.Collections.Generic;

namespace Polypiler.Tooling.Cipher;

public sealed partial class KatHarness {

  /// <summary>
  /// Writes a C# test project that references the translated Visual Basic .NET library, runs <c>dotnet test</c>
  /// on it and reads its results (#3238). The driver is the one of the C# target: it reaches a translation
  /// through the compiled assembly, by reflection. The library is compiled by the project the backend wrote,
  /// which makes warnings errors, so a translation the compiler warns about is one that does not build.
  /// </summary>
  private KatTargetResult RunVisualBasic(string folder, KatTarget target, IReadOnlyList<(KatAlgorithm Algorithm, KatVector Vector)> checkable)
    => this.RunDotnetTest(folder, target, WriteCSharpProject(folder, checkable, "Kat.Tests.VisualBasic.csproj.txt"));

}
