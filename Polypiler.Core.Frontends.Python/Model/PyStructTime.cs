using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.Frontends.Python.Model;

/// <summary>
/// <c>time.struct_time</c> (#2069) as the import knows it: the nine <c>int</c> fields of the tuple, by
/// name and by position, then <c>tm_gmtoff</c> and <c>tm_zone</c>, which CPython keeps as attributes
/// only; the DST flag and the name of a local time are those of the host's zone type record (#2077).
/// </summary>
internal static class PyStructTime {

  /// <summary>The names of the nine fields, in the order of the tuple.</summary>
  public static IReadOnlyList<string> Fields { get; } = ["tm_year", "tm_mon", "tm_mday", "tm_hour", "tm_min", "tm_sec", "tm_wday", "tm_yday", "tm_isdst"];

  /// <summary>The position of the DST flag.</summary>
  public const int IsDst = 8;

  /// <summary>The position of <c>tm_gmtoff</c> among the fields the IR holds.</summary>
  public const int GmtOff = 9;

  /// <summary>The position of a field by its name; -1 for a name that is none.</summary>
  public static int Position(string name) => Fields.ToList().IndexOf(name);

  /// <summary>
  /// The type of an attribute of a <c>struct_time</c>; <see langword="null"/> for a name it has not.
  /// <c>tm_gmtoff</c> and <c>tm_zone</c> are <c>None</c> for one made from a sequence, as CPython's are.
  /// </summary>
  public static PyType? Attribute(PyType type, string name) => name switch {
    "tm_gmtoff" => type.Origin == TimeOrigin.Sequence ? PyType.None : PyType.Int,
    "tm_zone" => type.Origin == TimeOrigin.Sequence ? PyType.None : PyType.Str,
    _ => Position(name) >= 0 ? PyType.Int : null
  };

  /// <summary>Whether a type can stand where CPython takes a time tuple: a <c>struct_time</c>, or a tuple of nine <c>int</c>s or <c>bool</c>s.</summary>
  public static bool IsTuple(PyType type)
    => type.Kind == PyKind.StructTime || (type.Kind == PyKind.Tuple && type.Items.Count == Fields.Count && type.Items.All(item => item.Kind is PyKind.Int or PyKind.Bool));

}
