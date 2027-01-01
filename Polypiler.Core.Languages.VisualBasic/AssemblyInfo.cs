using System.Runtime.CompilerServices;

// The classic Visual Basic language the two Visual Basic frontends share (#1633): the classic one lowers
// its modules with it, VBScript its programs of procedures (#1592).
[assembly: InternalsVisibleTo("Polypiler.Core.Frontends.VisualBasic")]
[assembly: InternalsVisibleTo("Polypiler.Core.Frontends.VBScript")]
[assembly: InternalsVisibleTo("Polypiler.Tests")]
// The parser benchmark of polypiler-tooling (bench parsers) runs the parser itself.
[assembly: InternalsVisibleTo("polypiler-tooling")]
