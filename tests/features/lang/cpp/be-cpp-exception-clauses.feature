@EndToEnd @Layer.native
Feature: C++ selects the clause of the source for every exception
  The classes of std are fewer than those of .NET and derive from each other in another way. A library class a handler
  asks for is a class of its own, and clauses behind a filter are tried in one handler.

  Scenario Outline: The clauses of the library select as in .NET
    Given the C# class body "<body>"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "<text>"
    And the program prints "<zero>" for 0
    And the program prints "<two>" for 2

    Examples:
      | body | text | zero | two |
      | public static int F(int i) { try { return 10 / i; } catch (System.ArithmeticException) { return -1; } } | dynamic_cast<const std::domain_error*>(&ply_caught1) != nullptr | -1 | 5 |
      | public static int F(int i) { try { if (i == 0) throw new System.ArgumentException(); return 1; } catch (System.InvalidOperationException) { return -1; } catch (System.ArgumentException) { return -2; } } | catch (const InvalidOperationException&) | -2 | 1 |
      | public static int F(int i) { try { if (i == 0) throw new System.ArgumentException(); return 1; } catch (System.ArgumentException) when (i > 0) { return -1; } catch (System.Exception) { return -2; } } | && (i > 0)) { | -2 | 1 |

  Scenario: A module that asks for no class of the library keeps those of std
    Given the C# class body "public static int F(int i) { try { if (i == 0) throw new System.ArgumentException(); return 1; } catch (System.Exception) { return -2; } }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "throw std::invalid_argument("
    And the C++ does not contain "ArgumentException"
    And the program prints "-2" for 0
