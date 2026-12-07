@EndToEnd @Layer.core
Feature: SBOM and licence/provenance notices
  Every generated package carries a CycloneDX 1.6 bill of materials, a THIRD_PARTY_NOTICES.md with each
  upstream source and the full text of each licence, and a PROVENANCE.md - all three written from one
  inventory by the real polypiler-tooling, or not at all.

  Scenario: A package derived from a pinned PB-Compiler file gets a valid CycloneDX SBOM
    Given the inventory "arith" with subject "pb-arith-csharp" version "1.0.0"
    And a Source component "tests/ARITH.BAS" from "Hawkynt/PB-Compiler" at commit "0d73acbea185a2597357d53f7ce9acb44758ba76" with licence "LGPL-3.0-or-later"
    And its SHA-256 "d704c9abf317c777d1da383b8bf80a0075ffd905f0dfceb70b0a47c2242dc359"
    When I run "sbom generate --inventory arith.inventory.json --out out"
    Then the exit code is 0
    And "out/sbom.cdx.json" validates against the CycloneDX 1.6 JSON schema
    And its only component has purl "pkg:github/hawkynt/pb-compiler@0d73acbea185a2597357d53f7ce9acb44758ba76#tests/ARITH.BAS"
    And that component has the licence id "LGPL-3.0-or-later" and the SHA-256 hash above

  Scenario: Notices and provenance name the upstream source and reproduce its licence
    Given the inventory "arith"
    When I run "sbom generate --inventory arith.inventory.json --out out"
    Then "out/THIRD_PARTY_NOTICES.md" contains "Hawkynt/PB-Compiler" and "0d73acbea185a2597357d53f7ce9acb44758ba76"
    And it contains the line "GNU LESSER GENERAL PUBLIC LICENSE"
    And "out/PROVENANCE.md" has exactly 1 table row, for "tests/ARITH.BAS"

  Scenario: Generation is deterministic
    Given the inventory "dual" with three components listed in the order "zeta", "alpha", "mid"
    When the SBOM of "dual.inventory.json" is generated twice, into "out1" and "out2"
    Then all three files are byte-identical between "out1" and "out2"
    And the components in "sbom.cdx.json" appear in the order "alpha", "mid", "zeta"

  Scenario: A dual licence is written as an expression
    Given a redistributed Helper component with licence "MIT OR Apache-2.0"
    When the SBOM is generated
    Then that component's licenses entry is {"expression": "MIT OR Apache-2.0"}

  Scenario: A component without a licence blocks the SBOM
    Given the inventory "no-licence" whose Helper component "mystery-helper" has an empty licence
    When I run "sbom generate --inventory no-licence.inventory.json --out out"
    Then the exit code is 8
    And stderr contains "PLY0037: SBOM component 'mystery-helper' lacks a licence"
    And the directory "out" contains no file

  Scenario Outline: A GPL component makes the package GPL; a reference-only component blocks it
    Given the inventory "<inventory>" whose subject states "<stated>" and whose redistributed Source component has licence "<licence>"
    When I run "sbom generate --inventory <inventory>.inventory.json --out out"
    Then the exit code is <exit>
    And the outcome is "<outcome>"

    Examples:
      | inventory | stated            | licence       | exit | outcome                                                                                    |
      | gpl       | GPL-3.0-or-later  | GPL-3.0-only  | 0    | subject licence GPL-3.0-or-later; notices contain "GNU GENERAL PUBLIC LICENSE"             |
      | gpl-under | LGPL-3.0-or-later | GPL-3.0-only  | 8    | PLY0024 understates the effective licence 'GPL-3.0-or-later'; the directory "out" is empty |
      | denied    | LGPL-3.0-or-later | AGPL-3.0-only | 8    | PLY0024 licence 'AGPL-3.0-only' is denied; the directory "out" is empty                    |

  Scenario: A referenced model that is not redistributed is listed, not blocked
    Given the inventory "model" with a Model component "interp.param", licence "NOASSERTION", Redistributed false
    When I run "sbom generate --inventory model.inventory.json --out out"
    Then the exit code is 0
    And that component has type "machine-learning-model" and the property "polypiler:redistributed" = "false"
