@EndToEnd @Layer.go
Feature: Go backend: matches of a regular expression and their groups
  Kotlin's Regex and VBScript's RegExp search with a pattern in the canonical form of RegexExec. Go's regexp has no look
  around, no backreference and other captures, so a helper of the package finds the match over UTF-16 code units (#4557).

  Scenario: A match has the spans of the canonical form
    Given the patterns of the canonical form with their subjects
    When they are translated to Go for "go1.27"
    Then every call gives what the interpreter gives with .NET's Regex

  Scenario: The oldest profile finds the same matches
    Given the patterns of the canonical form with their subjects
    When they are translated to Go for "go1.18"
    Then every call gives what the interpreter gives with .NET's Regex

  Scenario: Kotlin's regular expressions
    Given the Kotlin fixture "Regexes"
    When it is translated to Go for "go1.27"
    Then every call gives what kotlinc has recorded, but one that cuts a surrogate pair panics

  Scenario: The defect of .NET's lazy repetitions is not copied
    Given the patterns of the canonical form with their subjects
    When they are translated to Go for "go1.27"
    Then the spans of "[ab]\1(\1+?)[^cd]" in "bbc" are "0,2,1,0", as node finds them

  Scenario: A group nobody closes
    Given the patterns of the canonical form with their subjects
    When they are translated to Go for "go1.27"
    Then the pattern "(a" and the pattern "a)" are invalid operations

  Scenario: A long text needs no deep stack
    Given the patterns of the canonical form with their subjects
    When they are translated to Go for "go1.27"
    Then "^(?:(a)|b)*(?![\u0000-\uFFFF])" matches 200000 repetitions of "ab" as a whole

  Scenario: A module without a match has no such helper
    Given the C# source "public static class S { public static int F(int n) => n; }"
    When it is translated to Go for "go1.27"
    Then the package does not contain "plyRegex"
