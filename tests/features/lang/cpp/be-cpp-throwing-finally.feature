@EndToEnd @Layer.native
Feature: C++ throws the exception of a finally block
  An exception that leaves a finally block takes the place of the one that was on its way, as in .NET. A destructor that
  throws then would end the program.

  Scenario Outline: The exception of the block reaches its handler
    Given the C# class body "<body>"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "<text>"
    And the program prints "<zero>" for 0
    And the program prints "<two>" for 2

    Examples:
      | body | text | zero | two |
      | static int D(int i) { try { if (i > 0) throw new System.ArgumentException(); return 1; } finally { if (i > 1) throw new System.InvalidOperationException(); } } public static int F(int i) { try { return D(i); } catch (System.InvalidOperationException) { return 2; } catch (System.Exception) { return 3; } } | ply_guard1.run(); | 1 | 2 |
      | public class R : System.IDisposable { public void Dispose() { throw new System.FormatException(); } } public static int F(int i) { try { using (var r = new R()) { if (i > 0) throw new System.ArgumentException(); } return 1; } catch (System.FormatException) { return 4; } catch (System.Exception) { return 3; } } | ply_dispose1.run(); | 4 | 4 |

  Scenario: A block that cannot throw keeps the guard alone
    Given the C# class body "static int s; static void D(int i) { try { if (i > 0) throw new System.ArgumentException(); } finally { s = i + 5; } } public static int F(int i) { try { D(i); } catch (System.Exception) { return s + 10; } return s; }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "ply_finally("
    And the C++ does not contain "catch (...)"
    And the program prints "5" for 0
    And the program prints "17" for 2
