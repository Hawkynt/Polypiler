using System.Collections.Generic;
using Polypiler.Core.Frontends.Python.Ast;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>What the lowering of the module found that the import has to announce as a known difference.</summary>
internal sealed class LoweringNotes {

  /// <summary>A narrower number is stored where a wider one is held, and converted.</summary>
  public bool Widens { get; set; }

  /// <summary>An <c>int</c> is raised to an <c>int</c> power whose sign is not known.</summary>
  public bool PowersBySignUnknown { get; set; }

  /// <summary>A <c>float</c> is raised to a power, which CPython can answer with a complex.</summary>
  public bool PowersFloats { get; set; }

  /// <summary>Floats are sorted, whose order with a NaN among them is that of the sort algorithm.</summary>
  public bool SortsFloats { get; set; }

  /// <summary>A float is searched for in a sequence, where CPython also finds the very same NaN object.</summary>
  public bool SearchesFloats { get; set; }

  /// <summary>A character is made with <c>chr</c>, which can make a lone surrogate.</summary>
  public bool Characters { get; set; }

  /// <summary>The contracts the annotations of locals state, as <c>f.x: T</c>.</summary>
  public List<string> Contracts { get; } = [];

}

/// <summary>What every function lowering of an import shares: the names taken, the helpers, the notes and the options.</summary>
internal sealed class LoweringContext(IReadOnlyDictionary<PyNode, Variable> bound, PythonHelpers helpers, LoweringNotes notes, PythonImportOptions options) {

  /// <summary>Every class of the import, with the name of the module that declares it (#1927).</summary>
  public IReadOnlyDictionary<ClassModel, string> ClassModules { get; init; } = new Dictionary<ClassModel, string>();

  /// <summary>The variables of comprehensions and lambdas, by the name nodes that read them.</summary>
  public IReadOnlyDictionary<PyNode, Variable> Bound { get; } = bound;

  /// <summary>The operations of Python's values that no single IR operation computes.</summary>
  public PythonHelpers Helpers { get; } = helpers;

  /// <summary>The known differences found so far.</summary>
  public LoweringNotes Notes { get; } = notes;

  /// <summary>How the source is imported.</summary>
  public PythonImportOptions Options { get; } = options;

  /// <summary>Whether a module of the import decodes text that may be invalid (<see cref="Model.ModuleModel.Decodes"/>).</summary>
  public bool Decodes { get; init; }

  /// <summary>The functions lowered outside the functions of the source: synthesised constructors and equality.</summary>
  public List<IrFunction> Made { get; } = [];

  /// <summary>The names of the functions made for the special methods of classes (#1946), each made once.</summary>
  public HashSet<string> Specials { get; } = [];

  /// <summary>The globals the lowering made: module-level lists of numbers and the member lists of enums, which nothing writes, <c>sys.argv</c> and the offset of <c>mktime</c>.</summary>
  public List<IrGlobal> Tables { get; } = [];

  /// <summary>The types the module declares, in the order they were declared: classes, enums and the exceptions declared beside the library's.</summary>
  public List<IrTypeDeclaration> Types { get; } = [];

  /// <summary>The exception classes declared for the built-ins the library has not, by their names.</summary>
  public Dictionary<string, DeclaredException> Exceptions { get; } = [];

  /// <summary>The classes of file objects the module declares (#1761).</summary>
  public HashSet<PyFileClass> Files { get; } = [];

  /// <summary>Whether the import can raise <c>SystemExit</c>, which <c>except Exception</c> then passes on (#1740).</summary>
  public bool ExitsBySystemExit { get; init; }

  /// <summary><c>sys.argv</c>, the global made on its first read (#1740).</summary>
  public IrGlobal? Argv { get; set; }

  /// <summary>The offset <c>time.mktime</c> found last, which glibc keeps for its next call (#2069); made on the first <c>mktime</c>.</summary>
  public IrGlobal? MktimeOffset { get; set; }

}
