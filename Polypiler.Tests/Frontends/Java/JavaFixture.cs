using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Polypiler.Core.Frontends.Java;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Java;

/// <summary>A verdict of javac on a fixture at a release: accepted, or refused at a place with javac's key.</summary>
/// <param name="Release">The release.</param>
/// <param name="File">The fixture's file name.</param>
/// <param name="Accepted">Whether javac's parser accepts it.</param>
/// <param name="Line">The line of the first error.</param>
/// <param name="Column">The column of the first error.</param>
/// <param name="Key">javac's key of the first error.</param>
internal sealed record JavacVerdict(int Release, string File, bool Accepted, int Line, int Column, string Key) {

  /// <inheritdoc/>
  public override string ToString() => this.Accepted ? $"{this.Release} {this.File} accepted" : $"{this.Release} {this.File} refused {this.Line}:{this.Column}";

}

/// <summary>
/// The Java syntax fixtures of <c>tests/fixtures/java/syntax</c> and javac's recorded verdicts on
/// them (<c>tests/fixtures/java/javac-verdicts.txt</c>), which the grammar is held against.
/// </summary>
internal static class JavaFixture {

  /// <summary>The folder of the Java fixtures.</summary>
  public static string Directory { get; } = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "java");

  /// <summary>The folder of the syntax fixtures.</summary>
  public static string Syntax { get; } = Path.Combine(Directory, "syntax");

  /// <summary>The valid Java the grammar does not read, by file name: javac accepts it, the frontend refuses it with PLY2001 naming the construct.</summary>
  public static IReadOnlyDictionary<string, string> OutsideSubset { get; } = new Dictionary<string, string>(StringComparer.Ordinal) {
    ["module-info.java"] = "a module declaration",
    ["ParModuleOpen.java"] = "a module declaration"
  };

  /// <summary>The path of a fixture by its file name; the module declaration lives in a folder of its own.</summary>
  public static string PathOf(string file) => file == "module-info.java" ? Path.Combine(Syntax, "module", file) : Path.Combine(Syntax, file);

  /// <summary>The recorded verdicts.</summary>
  public static IReadOnlyList<JavacVerdict> Verdicts { get; } = File.ReadAllLines(Path.Combine(Directory, "javac-verdicts.txt"))
    .Where(line => line.Length > 0 && line[0] != '#')
    .Select(Verdict)
    .ToList();

  private static JavacVerdict Verdict(string line) {
    var parts = line.Split(' ');
    var release = int.Parse(parts[0], CultureInfo.InvariantCulture);
    if (parts[2] == "accepted")
      return new(release, parts[1], true, 0, 0, "");

    var place = parts[3].Split(':');
    return new(release, parts[1], false, int.Parse(place[0], CultureInfo.InvariantCulture), int.Parse(place[1], CultureInfo.InvariantCulture), parts[4]);
  }

  /// <summary>The frontend's verdict on a fixture in the form of the recording: accepted, or refused at the place of its diagnostic.</summary>
  public static JavacVerdict Decide(int release, string file) {
    var result = JavaFrontend.Parse(file, File.ReadAllText(PathOf(file)), release);
    if (result.Tree is not null)
      return new(release, file, true, 0, 0, "");

    var diagnostic = result.Diagnostics.Single();
    return new(release, file, false, diagnostic.Line, diagnostic.Column, diagnostic.Code);
  }

}
