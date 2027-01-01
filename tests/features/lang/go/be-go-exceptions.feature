@EndToEnd @Layer.go
Feature: Go backend: handlers of exceptions
  The body of a try is a function literal whose panic a helper gives back as an error, a finally block a
  deferred one. The values are .NET's, of the C# compiler's build of the same source, and node's.

  Scenario Outline: Handlers give what .NET gives
    Given the C# handlers of every way out of a try
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: Handlers give what node gives
    Given the JavaScript handlers
    When they are translated to Go for "<profile>"
    Then every call gives what node gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: Clauses for classes of the library give what .NET gives
    Given the C# handlers of classes of the library
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: An index outside a list is of its own class
    Given the C# handlers of an index outside a list
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: An index outside a list is told from one outside an array
    Given the C# handlers of an index outside a list beside one outside an array
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives
    And the package contains "*plyAt("

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A module that asks for a class neither index is of tests no list
    Given the C# source "public static class S { public static int F(System.Collections.Generic.List<int> l, int[] a, int k) { try { return l[k] + a[k]; } catch (System.FormatException) { return 1; } } }"
    When it is translated to Go for "go1.27"
    Then the package contains "(*l)[k] + a[k]"
    And the package does not contain "plyAt"

  Scenario Outline: Filters that test the class of the exception give what .NET gives
    Given the C# filters that test the class of the exception
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario Outline: An index checked to be an int panics where .NET throws
    Given the C# indexes checked to be an int
    When they are translated to Go for "<profile>"
    Then every call gives what .NET gives
    And the package contains "a[at]"
    And the package contains "a[len(a)-1]"

    Examples:
      | profile |
      | go1.18  |
      | go1.27  |

  Scenario: A module that tells an overflow from an index outside keeps the check
    Given the C# source "public static class S { public static int F(int[] a, long k) { try { return a[checked((int)k)]; } catch (System.OverflowException) { return -1; } } }"
    When it is translated to Go for "go1.27"
    Then the package contains "a[plyConvInt64ToInt32(k)]"

  Scenario: A filter that tests another exception is refused
    Given the C# source "public static class S { public static int F(System.Exception o, int k) { try { return 1 / k; } catch (System.Exception) when (o is System.FormatException) { return 2; } } }"
    When it is checked for Go
    Then it is refused with "PLY2160"

  Scenario: A filter that reads a field a method writes is refused
    Given the C# source "public class Coded : System.Exception { public int Code; public Coded(int c) { this.Code = c; } } public static class S { public static void Set(Coded e) { e.Code = 1; } public static int F(int k) { try { if (k > 3) throw new Coded(k); return k; } catch (Coded e) when (e.Code > 5) { return 2; } } }"
    When it is checked for Go
    Then it is refused with "PLY2160"

  Scenario: A finally block at the end of a function is deferred by it
    Given the C# source "public static class S { static int _n; public static int F(int k) { try { return 10 / k; } finally { _n = 0; } } }"
    When it is translated to Go for "go1.27"
    Then the package contains "defer func() {"
    And the package does not contain "plyTry"

  Scenario Outline: A list whose index has to be told is indexed through a helper
    Given the C# source "<source>"
    When it is translated to Go for "go1.27"
    Then the package contains "<form>"

    Examples:
      | source                                                                                                                                                                                                      | form                     |
      | public static class S { public static int F(System.Collections.Generic.List<int> l, int[] a, int k) { try { return l[k] + a[k]; } catch (System.IndexOutOfRangeException) { return 0; } } }                 | *plyAt(l, int(k)) + a[k] |
      | public static class S { public static bool F(System.Collections.Generic.List<int> l, int[] a, int k) { try { return l[k] > a[k]; } catch (System.Exception e) { return e is System.ArgumentException; } } } | *plyAt(l, int(k))        |
