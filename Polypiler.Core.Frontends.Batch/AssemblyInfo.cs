using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Polypiler.Tests")]
// The parser benchmark of polypiler-tooling (bench parsers) runs the parser itself.
[assembly: InternalsVisibleTo("polypiler-tooling")]
