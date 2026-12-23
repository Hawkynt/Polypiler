using System;
using System.Collections.Generic;
using Polypiler.Core.Frontends.Python.Model;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Python.Lowering;

/// <summary>
/// The names of the standard library the import knows, by the module that defines them: what an
/// import may bind, and what a call of one or a read of a constant is. A name is bound by the import
/// statement that names it, never by its bare text, so a function of the user's that is called
/// <c>sqrt</c> is the user's (spec/languages/python/callmap.yaml lists the same rows).
/// </summary>
internal static class LibraryCallMap {

  private static readonly Dictionary<string, HashSet<string>> _modules = new() {
    ["math"] = ["sqrt", "isqrt", "floor", "ceil", "trunc", "fabs", "isnan", "isinf", "isfinite", "copysign", "gcd", "pi", "e", "inf", "nan", "tau"],
    ["struct"] = ["pack", "unpack", "unpack_from", "calcsize", "error"],
    ["dataclasses"] = ["dataclass", "field"],
    ["enum"] = ["Enum", "IntEnum"],
    ["typing"] = ["Optional", "NamedTuple", "Iterator", "Generator", "Iterable", "List", "Tuple", "Union", "Final", "ClassVar", "Generic", "TypeVar", "Protocol", "TYPE_CHECKING", "Callable"],
    ["collections"] = ["namedtuple"],
    ["collections.abc"] = ["Iterator", "Generator", "Iterable", "Callable"],
    // The files of the host (#1761): os.path is reached as an attribute of os, or imported from it.
    ["os"] = ["remove", "path", "name", "sep", "pathsep", "altsep", "linesep", "devnull", "curdir", "pardir", "environ", "getenv", "fspath"],
    ["os.path"] = ["exists"],
    // The environment of the host (#1931), reached as an attribute of os as os.path is.
    ["os.environ"] = ["get"],
    // The host process (#1740); the two streams are reached as attributes of sys, as os.path is.
    ["sys"] = ["argv", "platform", "maxsize", "version_info", "stdout", "stderr", "exit"],
    ["sys.stdout"] = ["write", "flush"],
    ["sys.stderr"] = ["write", "flush"],
    // The clock of the host (#2068) and the calendar on it (#2069).
    ["time"] = ["time", "time_ns", "monotonic", "monotonic_ns", "perf_counter", "perf_counter_ns", "sleep",
      "struct_time", "gmtime", "localtime", "mktime", "asctime", "ctime", "strftime", "tzname", "daylight", "timezone", "altzone"]
  };

  /// <summary>Whether a module is one of the standard library the import knows.</summary>
  public static bool IsKnownModule(string module) => _modules.ContainsKey(module);

  /// <summary>Whether a module of the standard library defines a name the import knows.</summary>
  public static bool Has(string module, string name) => _modules.TryGetValue(module, out var names) && names.Contains(name);

  /// <summary>The functions of <c>math</c> the import calls, with the type of their result; <see langword="null"/> for a constant.</summary>
  public static PyType? MathResult(string name) => name switch {
    "sqrt" or "fabs" or "copysign" => PyType.Float,
    "isqrt" or "floor" or "ceil" or "trunc" or "gcd" => PyType.Int,
    "isnan" or "isinf" or "isfinite" => PyType.Bool,
    _ => null
  };

  /// <summary>The type of the result of a function of the host: of <c>os</c> or <c>os.path</c> (#1761), of <c>sys</c> and its streams (#1740), of <c>time</c> (#2068, #2069); <see langword="null"/> for any other.</summary>
  public static PyType? HostResult(string module, string name) => (module, name) switch {
    ("os", "remove") => PyType.None,
    ("os.path", "exists") => PyType.Bool,
    ("os", "getenv") or ("os.environ", "get") => PyType.Optional(PyType.Str),
    ("os", "fspath") => PyType.Str,
    ("sys", "exit") => PyType.None,
    ("sys.stdout" or "sys.stderr", "write") => PyType.Int,
    ("sys.stdout" or "sys.stderr", "flush") => PyType.None,
    ("time", "sleep") => PyType.None,
    ("time", "time_ns" or "monotonic_ns" or "perf_counter_ns") => PyType.Int,
    ("time", "struct_time") => PyType.StructTime(TimeOrigin.Sequence),
    ("time", "gmtime") => PyType.StructTime(TimeOrigin.Utc),
    ("time", "localtime") => PyType.StructTime(TimeOrigin.Local),
    ("time", "asctime" or "ctime" or "strftime") => PyType.Str,
    ("time", _) => PyType.Float,
    _ => null
  };

  /// <summary>
  /// The type of a constant of <c>os</c> (#1931): <c>altsep</c> is <c>None</c> but on Windows, the rest
  /// are <c>str</c>; <see langword="null"/> for a function, the environment or a name it has not.
  /// </summary>
  public static PyType? OsValue(string name) => name switch {
    "altsep" => PyType.Optional(PyType.Str),
    "name" or "sep" or "pathsep" or "linesep" or "devnull" or "curdir" or "pardir" => PyType.Str,
    _ => null
  };

  /// <summary>
  /// The constants of <c>os</c> that belong to the platform the program runs on, by name: the value on
  /// Windows and the value everywhere else, <see langword="null"/> for <c>None</c>. They are read from the
  /// host's platform where they are read, never where the program was translated.
  /// </summary>
  public static IReadOnlyDictionary<string, (string Windows, string? Elsewhere)> PlatformConstants { get; } = new Dictionary<string, (string, string?)> {
    ["name"] = ("nt", "posix"),
    ["sep"] = ("\\", "/"),
    ["pathsep"] = (";", ":"),
    ["altsep"] = ("/", null),
    ["linesep"] = ("\r\n", "\n"),
    ["devnull"] = ("nul", "/dev/null")
  };

  /// <summary>The type of a value of <c>sys</c> (#1740); <see langword="null"/> for a function, a stream or a name it has not.</summary>
  public static PyType? SysValue(string name) => name switch {
    "argv" => PyType.List(PyType.Str),
    "platform" => PyType.Str,
    "maxsize" => PyType.Int,
    "version_info" => PyType.Tuple([PyType.Int, PyType.Int, PyType.Int]),
    _ => null
  };

  /// <summary>
  /// The type of a value of <c>time</c> that names the zone (#2077): <c>tzname</c>, a tuple of two
  /// <c>str</c>, and <c>daylight</c>, <c>timezone</c> and <c>altzone</c>; <see langword="null"/> for a function.
  /// </summary>
  public static PyType? TimeValue(string name) => name switch {
    "tzname" => PyType.Tuple([PyType.Str, PyType.Str]),
    "daylight" or "timezone" or "altzone" => PyType.Int,
    _ => null
  };

  /// <summary>The type of a value of the standard library a binding or its attribute names: a constant of <c>math</c>, a value of <c>sys</c>.</summary>
  public static PyType? ValueType(ImportBinding binding, string? attribute) {
    if (Constant(binding, attribute) is { } constant)
      return constant.Type;

    var (module, name) = binding.Name is null ? (binding.Module, attribute) : (binding.Module, binding.Name);
    return binding.User is not null || name is null ? null : module switch {
      "sys" => SysValue(name),
      "os" => OsValue(name),
      "time" => TimeValue(name),
      _ => null
    };
  }

  /// <summary>The value of a constant of the standard library: <c>math.pi</c> and its kin; <see langword="null"/> for any other name.</summary>
  public static (PyType Type, IrExpr Value)? Constant(ImportBinding binding, string? attribute) {
    var (module, name) = binding.Name is null ? (binding.Module, attribute) : (binding.Module, binding.Name);
    if (binding.User is not null || module != "math")
      return null;

    double? value = name switch {
      "pi" => Math.PI,
      "e" => Math.E,
      "tau" => Math.Tau,
      "inf" => double.PositiveInfinity,
      // CPython's nan is the quiet NaN with the sign bit clear; .NET's double.NaN has it set.
      "nan" => BitConverter.Int64BitsToDouble(0x7FF8000000000000),
      _ => null
    };
    return value is { } number ? (PyType.Float, Ir.Float(number)) : null;
  }

}
