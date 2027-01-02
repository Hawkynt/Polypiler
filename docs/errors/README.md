<!-- generated from spec/diagnostics.yaml by "report errors"; do not edit -->
# Error catalogue

Every diagnostic Polypiler reports carries a code, `PLY` and four digits, that means one thing forever. Each area allocates its codes from a block of its own; the tables below list every registered code by block with its severity, the exit code it produces and the issue that owns it, and each code links to a page with its cause, an example and what to do about it. Only an error sets the exit code; a warning does so only where `--strict` turns it into an error. A *reserved* code is allocated to an issue that is not implemented yet; a *retired* code is no longer reported and is never given to anything else. The pages are generated from [`spec/diagnostics.yaml`](../../spec/diagnostics.yaml).

## PLY0001–PLY0099 · infrastructure

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY0001](PLY0001.md) | error | 70 (InternalError) | `internal compiler error: <exception>` | ADR-DIAGNOSTICS |
| [PLY0002](PLY0002.md) | error | 2 (UsageError) | `unknown command '<word>'; run 'polypiler --help'` | CLI-FOUNDATION |
| [PLY0003](PLY0003.md) | error | 2 (UsageError) | `<reason>` | INFRA-TOOLCHAINS |
| [PLY0004](PLY0004.md) | error | 1 (EnvironmentError) | `cannot read the toolchain lock: <reason>` | INFRA-TOOLCHAINS |
| [PLY0005](PLY0005.md) | error | 1 (EnvironmentError) | `output directory '<path>' is not empty; pass --force to write into it` | CLI-FOUNDATION |
| [PLY0006](PLY0006.md) (reserved) | error | 2 (UsageError) | `unknown <kind> '<identifier>'` | CLI-TRANSLATE |
| [PLY0007](PLY0007.md) (reserved) | error | 2 (UsageError) | `'<assumption>' is not an assumption: <reason>` | CLI-OPTIONS |
| [PLY0008](PLY0008.md) (reserved) | error | 2 (UsageError) | `'<id>' is not an optimization ID (expected O followed by four digits)` | CLI-OPTIONS |
| [PLY0009](PLY0009.md) (reserved) | warning | — (3 with --strict) | `assumption '<assumption>' is trusted, not proven` | CLI-OPTIONS |
| [PLY0010](PLY0010.md) (reserved) | error | 3 (UnsupportedConstruct) | `<code>: <message> (refused by --strict)` | CLI-OPTIONS |
| [PLY0011](PLY0011.md) | error | 2 (UsageError) | `options '<first>' and '<second>' cannot be combined` | CLI-FOUNDATION |
| [PLY0012](PLY0012.md) (reserved) | error | 2 (UsageError) | `'<level>' is not an optimization level; expected one of: <levels>` | CLI-OPTIONS |
| [PLY0013](PLY0013.md) (reserved) | error | 4 (InvalidSource) | `export '<name>' not found in '<file>'` | CLI-TRANSLATE |
| [PLY0014](PLY0014.md) (reserved) | error | 3 (UnsupportedConstruct) | `no <frontend\|backend> for '<language>'` | CLI-TRANSLATE |
| [PLY0015](PLY0015.md) (reserved) | error | 2 (UsageError) | `unknown facet '<facet>'` | CLI-INSPECT |
| [PLY0016](PLY0016.md) | error | 1 (EnvironmentError) | `no manifest in '<path>'` | CLI-VERIFY |
| [PLY0017](PLY0017.md) | error | 2 (UsageError) | `'<path>' holds no test vectors: <reason>` | CLI-VERIFY |
| [PLY0018](PLY0018.md) | error | 1 (EnvironmentError) | `catalogue index '<path>' not found` | CLI-SEARCH |
| [PLY0019](PLY0019.md) (reserved) | error | 2 (UsageError) | `unknown algorithm '<id>'` | CLI-GENERATE |
| [PLY0020](PLY0020.md) | error | 1 (EnvironmentError) | `<reason>` | INFRA-TOOLCHAINS |
| [PLY0021](PLY0021.md) | error | 1 (EnvironmentError) | `toolchain '<key>' is not installed (probe: <command>)[: <cause>]` | INFRA-TOOLCHAINS |
| [PLY0022](PLY0022.md) | error | 1 (EnvironmentError) | `toolchain '<key>' is <actual>, the lock pins <expected>[: <cause>]` | INFRA-TOOLCHAINS |
| [PLY0023](PLY0023.md) | error | 1 (EnvironmentError) | `corpus file '<repository>:<path>' has SHA-256 <actual>, the lock records <expected>[ (<n> bytes, the lock records <m> bytes)]` | INFRA-CORPUS |
| [PLY0024](PLY0024.md) | error | 8 (LicenseBlocker) | `'<path>': licence '<expression>' is denied in <mode> mode[ (<licence> awaits an owner decision, requested by <issue>)]` | INFRA-LICENSES |
| [PLY0025](PLY0025.md) | error | 1 (EnvironmentError) | `'<path>' does not exist in <repository> at <commit>[: <cause>]` | INFRA-CORPUS |
| [PLY0026](PLY0026.md) | error | 1 (EnvironmentError) | `corpus manifest invalid: <reason>` | INFRA-CORPUS |
| [PLY0027](PLY0027.md) | error | 1 (EnvironmentError) | `golden file '<path>' was modified: <reason>` | INFRA-INTEGRITY |
| [PLY0028](PLY0028.md) | error | 1 (EnvironmentError) | `vectors '<path>' lack independent provenance: <reason>` | INFRA-INTEGRITY |
| [PLY0029](PLY0029.md) | error | 8 (LicenseBlocker) | `'<path>': no licence could be determined[: <reason>]` | INFRA-LICENSES |
| [PLY0030](PLY0030.md) | error | 6 (TargetBuildFailure) | `target build failed: '<toolchain> <arguments>' exited with <code>` | INFRA-RUNNER |
| [PLY0031](PLY0031.md) | error | 10 (BudgetExceeded) | `<limit> limit of <milliseconds> ms exceeded` | INFRA-RUNNER |
| [PLY0032](PLY0032.md) | error | 10 (BudgetExceeded) | `memory limit of <bytes> bytes exceeded` | INFRA-RUNNER |
| [PLY0033](PLY0033.md) | error | 10 (BudgetExceeded) | `output limit of <bytes> bytes exceeded` | INFRA-RUNNER |
| [PLY0034](PLY0034.md) | error | 1 (EnvironmentError) | `isolation is unavailable on this host; untrusted input was not executed` | INFRA-RUNNER |
| [PLY0036](PLY0036.md) | error | 1 (EnvironmentError) | `rebuild not deterministic: '<path>' differs at byte <offset>` | INFRA-REBUILD |
| [PLY0037](PLY0037.md) | error | 8 (LicenseBlocker) | `SBOM component '<component>' lacks a licence` | INFRA-SBOM |
| [PLY0038](PLY0038.md) | error | 1 (EnvironmentError) | `<from> must not reference <to> (rule: <rule>)` | INFRA-MODULES |
| [PLY0040](PLY0040.md) | error | 1 (EnvironmentError) | `<json pointer>: <schema keyword message>` | SPEC-META |
| [PLY0041](PLY0041.md) | error | 1 (EnvironmentError) | `<reason>` | SPEC-META |
| [PLY0042](PLY0042.md) | error | 1 (EnvironmentError) | `duplicate spec id '<id>', first defined in <path>` | SPEC-META |
| [PLY0043](PLY0043.md) | error | 1 (EnvironmentError) | `<reason>` | SPEC-META |
| [PLY0044](PLY0044.md) | error | 1 (EnvironmentError) | `<reason>` | SPEC-META |
| [PLY0045](PLY0045.md) | error | 1 (EnvironmentError) | `<reason>` | ADR-DIAGNOSTICS |
| [PLY0046](PLY0046.md) | error | 1 (EnvironmentError) | `<reason> (rule: <rule>)` | SPEC-META |
| [PLY0047](PLY0047.md) | error | 1 (EnvironmentError) | `<reason>` | SPEC-META |
| [PLY0050](PLY0050.md) | error | 7 (OracleFailure) | `reference oracle '<oracle>' failed for '<fixture>': <cause>` | VER-ORACLE |
| [PLY0051](PLY0051.md) | error | 5 (SemanticMismatch) | `'<fixture>' vector '<name>': expected <hex>, actual <hex>, first difference at byte <offset>` | VER-ORACLE |
| [PLY0052](PLY0052.md) | error | 5 (SemanticMismatch) | `'<fixture>' vector '<name>' element <index>: expected <hex>, actual <hex>, <distance> exceeds <mode> <bound>` | VER-ORACLE |
| [PLY0053](PLY0053.md) | error | 1 (EnvironmentError) | `manifest '<path>' is invalid: <JSON pointer>: <reason>` | VER-MANIFEST |
| [PLY0054](PLY0054.md) | error | 1 (EnvironmentError) | `manifest '<path>' claims '<state>' but the evidence supports only '<derived>': <missing>` | VER-MANIFEST |
| [PLY0055](PLY0055.md) | warning | — | `proof of <rule> inconclusive (<reason>); rewrite not applied` | VER-SMT |
| [PLY0056](PLY0056.md) | error | 5 (SemanticMismatch) | `proof of <rule> refuted[ at width <w>]: <name>=<hex>[, ...]: before <hex>, after <hex>` | VER-SMT |
| [PLY0057](PLY0057.md) | error | 10 (BudgetExceeded) | `exhaustive proof of <rule> needs <n> input bits, budget is <m>` | VER-EXHAUSTIVE |
| [PLY0058](PLY0058.md) | error | 1 (EnvironmentError) | `gate record '<file>': fixture '<fixture>' claims '<state>': <reason>` | VER-GATES |
| [PLY0059](PLY0059.md) (reserved) | error | 5 (SemanticMismatch) | `round trip '<id>' leg <leg> (<opt>): <function>(<arguments>) expected <expected>, got <actual>` | VER-ROUNDTRIP |
| [PLY0060](PLY0060.md) | error | 1 (EnvironmentError) | `evidence bundle '<directory>' <reason>` | VER-EVIDENCE |
| [PLY0061](PLY0061.md) | error | 1 (EnvironmentError) | `<reason>` | SPEC-CAPABILITIES |
| [PLY0062](PLY0062.md) | error | 3 (UnsupportedConstruct) | `proof of <rule>: operation '<operation>' is not modelled by prover '<prover>'` | VER-SMT |
| [PLY0063](PLY0063.md) | error | 7 (OracleFailure) | `no independent oracle is registered for '<fixture>'` | VER-ORACLE |
| [PLY0064](PLY0064.md) | error | 2 (UsageError) | `<reason>` | VER-IMAGES |
| [PLY0070](PLY0070.md) | error | 1 (EnvironmentError) | `fuzz target '<target>': <kind> '<signature>' at iteration <i> (seed <seed>); minimized to <n> bytes: artifacts/fuzz/<target>/<id>.bin` | INFRA-FUZZ |
| [PLY0071](PLY0071.md) | error | 1 (EnvironmentError) | `property '<test>' falsified after <n> inputs (seed <seed>): <shrunk> (original <original>, <k> shrink steps); replay with POLYPILER_PROPERTY_SEED=<seed>` | INFRA-PROPERTY |
| [PLY0072](PLY0072.md) | error | 1 (EnvironmentError) | `benchmark '<id>/<variant>': <reason>` | INFRA-BENCH |
| [PLY0073](PLY0073.md) | error | 1 (EnvironmentError) | `benchmark '<id>/<variant>': <metric> regressed by <p> % (baseline <b>, current <c>), budget <m> % from <budget file>` | INFRA-BENCH |
| [PLY0074](PLY0074.md) | error | 1 (EnvironmentError) | `<file>(<line>): step '<step>' has no binding` | INFRA-BDD |
| [PLY0075](PLY0075.md) | error | 1 (EnvironmentError) | `<reason>` | INFRA-CI-CORE |
| [PLY0076](PLY0076.md) | error | 1 (EnvironmentError) | `<reason>` | INFRA-CI-CORE |
| [PLY0077](PLY0077.md) | error | 1 (EnvironmentError) | `<reason>` | INFRA-FUZZ |
| [PLY0078](PLY0078.md) | error | 1 (EnvironmentError) | `<file>(<line>,<column>): <reason naming the field>` | INFRA-BENCH |
| [PLY0079](PLY0079.md) | error | 1 (EnvironmentError) | `benchmark '<id>/<variant>': the program exited with <code>; nothing is recorded` | INFRA-BENCH |
| [PLY0080](PLY0080.md) (reserved) | error | 2 (UsageError) | `<reason>` | CLI-PACKAGE |
| [PLY0081](PLY0081.md) | error | 9 (MissingDependency) | `native dependency '<name>' required by '<component>' is missing` | CLI-EXITCODES |
| [PLY0082](PLY0082.md) (reserved) | error | 8 (LicenseBlocker) | `<reason>` | CLI-PACKAGE |
| [PLY0083](PLY0083.md) (reserved) | error | 2 (UsageError) | `<reason>` | CLI-RECOVER |
| [PLY0084](PLY0084.md) (reserved) | error | 9 (MissingDependency) | `<reason>` | CLI-RECOVER |
| [PLY0085](PLY0085.md) (reserved) | error | 2 (UsageError) | `<reason>` | CLI-PACKAGE |
| [PLY0090](PLY0090.md) | error | 1 (EnvironmentError) | `dashboard evidence missing or stale: <reason>` | INFRA-DASHBOARD |
| [PLY0091](PLY0091.md) | error | 1 (EnvironmentError) | `<reason>` | INFRA-DEVDOCS |

## PLY0100–PLY0199 · ir

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY0100](PLY0100.md) | error | 70 (InternalError) | `ill-typed IR in '<member>': <reason>` | PROTOTYPE |
| [PLY0101](PLY0101.md) | error | 70 (InternalError) | `<reason>` | PROTOTYPE |
| [PLY0102](PLY0102.md) | error | 3 (UnsupportedConstruct) | `'<function>': <language> has no form yet for <construct>` | #1994 |
| [PLY0103](PLY0103.md) | error | 3 (UnsupportedConstruct) | `'<type>', an optional of several missing values, cannot be written by the <backend> backend` | #2029 |
| [PLY0104](PLY0104.md) | error | 3 (UnsupportedConstruct) | `standard streams of <encoding> cannot be written by the <backend> backend` | #3977 |
| [PLY0115](PLY0115.md) | error | 70 (InternalError) | `instruction <number> (<kind>) in '@<function>' has no origin and is not marked synthetic` | IR-SOURCEMAP |
| [PLY0116](PLY0116.md) | error | 4 (InvalidSource) | `malformed location '<text>'` | IR-SOURCEMAP |
| [PLY0117](PLY0117.md) | error | 4 (InvalidSource) | `location refers to source <index>, but the module declares <count> sources` | IR-SOURCEMAP |
| [PLY0120](PLY0120.md) | error | 70 (InternalError) | `<what>` | IR-INTERP |
| [PLY0121](PLY0121.md) | error | 70 (InternalError) | `<what>` | IR-INTERP |
| [PLY0122](PLY0122.md) | error | 70 (InternalError) | `<what>` | IR-INTERP |
| [PLY0123](PLY0123.md) | error | 70 (InternalError) | `<what>` | IR-INTERP |
| [PLY0124](PLY0124.md) | error | 70 (InternalError) | `module does not verify: <count> diagnostics` | IR-INTERP |
| [PLY0138](PLY0138.md) | error | 70 (InternalError) | `'<operation>' mixes float formats <format> and <other>` | TYPE-HALFQUAD |
| [PLY0141](PLY0141.md) | error | 70 (InternalError) | `<reason>` | TYPE-HALFQUAD |
| [PLY0142](PLY0142.md) | error | 70 (InternalError) | `'<operation>' accesses <access>, outside its region` | IR-INTERP |
| [PLY0159](PLY0159.md) | error | 4 (InvalidSource) | `'<operation>' from <type> (<bits> bits) to <type> (<bits> bits): widths differ` | #375 |
| [PLY0160](PLY0160.md) | error | 4 (InvalidSource) | `overlay of <type> at offset <offset> exceeds the <size> bytes of '<union>'` | #375 |
| [PLY0161](PLY0161.md) | error | 4 (InvalidSource) | `'<operation>' to <type> needs [validate …]: not every bit pattern is a <type> \| overlay read of <type> through <type> is not allowed under aliasing(strict-c)` | #375 |
| [PLY0162](PLY0162.md) | error | 4 (InvalidSource) | `bit field '<field>' (<bits> bits at offset <offset>) does not fit its <bits>-bit unit \| bit fields '<field>' and '<field>' overlap` | #377 |
| [PLY0163](PLY0163.md) | error | 4 (InvalidSource) | `bit field width <width> is outside 1..<bits>` | #377 |
| [PLY0170](PLY0170.md) | error | 4 (InvalidSource) | `'<operation>' needs capability '<letter>', stream type is <type> \| '<operation>' needs capability '<letter>', the view <type> is read-only` | #378 |
| [PLY0171](PLY0171.md) | error | 4 (InvalidSource) | `'<operation>' transfers <type> elements through a stream of <type>` | #378 |
| [PLY0172](PLY0172.md) | error | 70 (InternalError) | `'<operation>' mixes strings of <encoding> and <encoding>; transcode first` | IR-STRING |
| [PLY0173](PLY0173.md) | error | 70 (InternalError) | `string constant is not well-formed <encoding> at code unit <index>` | IR-STRING |
| [PLY0174](PLY0174.md) | error | 3 (UnsupportedConstruct) | `the replaced array global <name> cannot be written by the <backend> backend yet` | #3938 |

## PLY0200–PLY0299 · types

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY0200](PLY0200.md) | error | 4 (InvalidSource) | `unknown type '<spelling>'` | TYPE-REGISTRY |
| [PLY0201](PLY0201.md) | error | 70 (InternalError) | `type '<spelling>' is already registered` | TYPE-REGISTRY |
| [PLY0202](PLY0202.md) | error | 70 (InternalError) | `invalid descriptor for '<spelling>': <reason>` | TYPE-REGISTRY |
| [PLY0203](PLY0203.md) | error | 3 (UnsupportedConstruct) | `no conversion from <from> to <to> is defined` | TYPE-REGISTRY |
| [PLY0204](PLY0204.md) | error | 4 (InvalidSource) | `alias '<name>' is ambiguous without a namespace: <namespace>:<name>, ...` | TYPE-REGISTRY |
| [PLY0206](PLY0206.md) | error | 4 (InvalidSource) | `f80 constant <bits> is an unsupported x87 encoding (<kind>)` | TYPE-EXTENDED80 |
| [PLY0208](PLY0208.md) | error | 4 (InvalidSource) | `vaxf constant <bits> is a reserved operand` | TYPE-LEGACYFLOAT |
| [PLY0211](PLY0211.md) | error | 4 (InvalidSource) | `netdec constant has scale <scale>, allowed 0..28 \| reserved flag bits are set in netdec constant <bits>` | TYPE-NETDECIMAL |
| [PLY0214](PLY0214.md) | error | 4 (InvalidSource) | `invalid posit parameters n=<n>, es=<es>` | TYPE-POSIT |
| [PLY0215](PLY0215.md) | error | 4 (InvalidSource) | `<reason>` | TYPE-AIFLOAT |
| [PLY0250](PLY0250.md) | error | 70 (InternalError) | `unknown intrinsic '<name>'` | INT-REGISTRY |
| [PLY0251](PLY0251.md) | error | 70 (InternalError) | `intrinsic contract '<file>': <finding>` | INT-REGISTRY |
| [PLY0252](PLY0252.md) | error | 70 (InternalError) | `intrinsic '<name>' does not admit <type> as <position>` | INT-REGISTRY |
| [PLY0253](PLY0253.md) | error | 70 (InternalError) | `intrinsic '<name>' is registered twice` | INT-REGISTRY |
| [PLY0254](PLY0254.md) | error | 70 (InternalError) | `intrinsic '<name>' has no fallback` | INT-REGISTRY |
| [PLY0255](PLY0255.md) | error | 70 (InternalError) | `intrinsic '<name>': attribute '<attribute>' = <value> is outside [<low>, <high>]` | INT-REGISTRY |
| [PLY0256](PLY0256.md) | error | 70 (InternalError) | `intrinsic '<name>' lowers to itself through <path>` | INT-REGISTRY |
| [PLY0262](PLY0262.md) | error | 3 (UnsupportedConstruct) | `<op>.<format>: accuracy contract '<contract>' is not available (<reason>)` | INT-FLOATREF |

## PLY0300–PLY0399 · optimization

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY0300](PLY0300.md) | error | 70 (InternalError) | `no analysis provides facts of domain '<domain>'` | ANA-FACADE |
| [PLY0301](PLY0301.md) | info | — | `analysis '<domain>' stopped at its budget in '<function>'; affected facts are Unknown` | ANA-FACADE |
| [PLY0302](PLY0302.md) | error | 70 (InternalError) | `unsound fact: <domain> claims <fact> for <value> at <point>, observed <observed>` | ANA-FACADE |
| [PLY0303](PLY0303.md) | error | 70 (InternalError) | `analysis '<analysis>' depends on itself through <path>` | ANA-MANAGER |
| [PLY0304](PLY0304.md) | error | 70 (InternalError) | `stale fact: '<analysis>' result for '<function>' was read after the IR changed without invalidation` | ANA-MANAGER |
| [PLY0309](PLY0309.md) | error | 70 (InternalError) | `rewrite by '<rule>' in '<function>' is not equivalent: <counterexample>` | #2240 |
| [PLY0352](PLY0352.md) | warning | — | `stage '<stage>' stopped after <n> iterations without reaching a fixed point \| function '<function>' exceeded its optimization budget in stage '<stage>'; it is left as it is \| function '<function>' exceeded its optimization budget in stage 'saturation'; its regions keep the cheapest form found so far` | #157 |
| [PLY0353](PLY0353.md) | error | 70 (InternalError) | `pass '<id>' produced invalid IR in '<function>': <verifier messages>` | #157 |
| [PLY0354](PLY0354.md) | error | 70 (InternalError) | `pass '<id>' declared analysis '<analysis>' preserved but changed its result in '<function>'` | #157 |
| [PLY0355](PLY0355.md) | error | 3 (UnsupportedConstruct) | `target profile '<language>/<profile>' has no cost profile` | OPT-COST |
| [PLY0356](PLY0356.md) | error | 4 (InvalidSource) | `cost profile '<path>': <key>: <problem>` | OPT-COST |

## PLY0400–PLY0499 · recognition

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY0400](PLY0400.md) | error | 10 (BudgetExceeded) | `the proof of <rule> ran out of its time limit of <milliseconds> ms before its work limit; the rewrite chosen would depend on the speed of the machine` | #1700 |
| [PLY0401](PLY0401.md) | warning | — | `internal error in rule <rule> at <site>: <exception type>: <message>; the rewrite was not applied` | #1998 |

## PLY0700–PLY0799 · objects

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY0700](PLY0700.md) | error | 2 (UsageError) | `feature registry '<file>': <reason>` | OBJ-REGISTRY |
| [PLY0701](PLY0701.md) | error | 70 (InternalError) | `unknown object-model feature '<name>'; did you mean '<feature>'?` | OBJ-REGISTRY |
| [PLY0703](PLY0703.md) | error | 3 (UnsupportedConstruct) | `<construct> needs the object-model contract '<feature>'` | OBJ-REGISTRY |

## PLY0800–PLY0899 · permutation

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY0800](PLY0800.md) | error | 3 (UnsupportedConstruct) | `mapping width <width> is outside 1..4096` | PERM-MODEL |
| [PLY0801](PLY0801.md) | error | 3 (UnsupportedConstruct) | `output bit <output> reads input bit <input>, input width is <width>` | PERM-MODEL |
| [PLY0802](PLY0802.md) | error | 3 (UnsupportedConstruct) | `mapping <text\|document> '<input>': <reason>` | PERM-MODEL |
| [PLY0803](PLY0803.md) | error | 3 (UnsupportedConstruct) | `mapping is not a bijection (<reason>); it has no inverse` | PERM-ALGEBRA |
| [PLY0804](PLY0804.md) | error | 3 (UnsupportedConstruct) | `cannot compose: the inner mapping has <inner> output bits, the outer mapping reads <outer> input bits` | PERM-ALGEBRA |
| [PLY0805](PLY0805.md) | error | 3 (UnsupportedConstruct) | `<reason>` | PERM-HIERARCHY |
| [PLY0806](PLY0806.md) | error | 3 (UnsupportedConstruct) | `input <hex> is outside the declared input domain` | PERM-HIERARCHY |
| [PLY0807](PLY0807.md) | error | 3 (UnsupportedConstruct) | `truth table of <inputs> inputs exceeds the limit of 16` | PERM-HIERARCHY |
| [PLY0810](PLY0810.md) | error | 3 (UnsupportedConstruct) | `network step <n> (<op>): <problem>` | PERM-NETWORK |
| [PLY0811](PLY0811.md) | error | 4 (InvalidSource) | `primitive '<primitive>' is not available in cost table '<table>'` | PERM-NETWORK |
| [PLY0812](PLY0812.md) | error | 4 (InvalidSource) | `primitive '<primitive>' does not support width <width>` | PERM-NETWORK |
| [PLY0813](PLY0813.md) | error | 5 (SemanticMismatch) | `multiply routing refuted: x=<input> gives <actual>, the mapping requires <expected> on mask <mask>` | PERM-MULFIX |

## PLY0900–PLY0999 · catalog

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY0900](PLY0900.md) | error | 1 (EnvironmentError) | `<subject> violates rule '<rule>': <detail>` | CAT-MODEL |
| [PLY0901](PLY0901.md) | error | 1 (EnvironmentError) | `selector '<selector>' <is not valid: <reason>\|matches no catalogue entry>` | CAT-NAMING |
| [PLY0902](PLY0902.md) | error | 1 (EnvironmentError) | `catalogue index '<path>' is stale or inconsistent: <reason>` | CAT-STORE |
| [PLY0903](PLY0903.md) | error | 1 (EnvironmentError) | `import of '<id>' failed: <reason>` | CAT-IMPORT-TOOL |
| [PLY0904](PLY0904.md) | error | 8 (LicenseBlocker) | `'<id>': '<path>' is <reference-only\|denied\|undetermined> under licence '<licence>'; taking '<identity\|source\|merge: source>' is not permitted` | CAT-IMPORT-TOOL |
| [PLY0905](PLY0905.md) | error | 1 (EnvironmentError) | `'<id>' is already defined by family '<family>' (<descriptor>) \| '<id>': vector for input <hex> is <hex> here and <hex> in family '<family>'` | CAT-IMPORT-TOOL |
| [PLY0908](PLY0908.md) | error | 1 (EnvironmentError) | `'<id>' and '<id>' both map to '<name>' for <language>` | CAT-NAMING |
| [PLY0909](PLY0909.md) | error | 1 (EnvironmentError) | `'<id>' is normative but has no vector of origin 'published' or 'independent'` | CAT-IMPORT-TOOL |
| [PLY0950](PLY0950.md) | error | 8 (LicenseBlocker) | `'<path>' has no licence audit record` | ADP-NCNN-LICENCE |

## PLY1000–PLY1099 · csharp

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY1000](PLY1000.md) | error | 4 (InvalidSource) | `<CS####>: <the compiler's message>` | PROTOTYPE |
| [PLY1002](PLY1002.md) | error | 3 (UnsupportedConstruct) | `'<construct>' is not supported yet` | PROTOTYPE |
| [PLY1003](PLY1003.md) | error | 4 (InvalidSource) | `<CS0220\|CS0221>: <the compiler's message>` | PROTOTYPE |
| [PLY1004](PLY1004.md) | error | 4 (InvalidSource) | `no C# file is given \| the C# file '<path>' is given <n> times` | #4568 |
| [PLY1005](PLY1005.md) | error | 3 (UnsupportedConstruct) | `not understood in a C# project: <what> \| the project file is no XML: <reason>` | #4570 |
| [PLY1006](PLY1006.md) | error | 4 (InvalidSource) | `the <referenced project\|source file\|imported file> '<path>' is not there \| the project has no C# file` | #4570 |
| [PLY1007](PLY1007.md) | error | 3 (UnsupportedConstruct) | `'<name>' is of the package '<package>', and packages are not read \| '<name>' is in no C# file of the project, and its packages are not read: <packages>` | #4570 |
| [PLY1052](PLY1052.md) | error | 3 (UnsupportedConstruct) | `<reason>` | PROTOTYPE |
| [PLY1053](PLY1053.md) | error | 3 (UnsupportedConstruct) | `'<operation>' cannot be expressed in C# profile '<profile>'` | PROTOTYPE |
| [PLY1091](PLY1091.md) | error | 6 (TargetBuildFailure) | `the C# compiler rejected the input: <every CS error with its file, line, column and text>` | #220 |
| [PLY1092](PLY1092.md) | error | 7 (OracleFailure) | `the C# driver crashed with exit code <code>: <standard error>` | #220 |
| [PLY1094](PLY1094.md) | error | 5 (SemanticMismatch) | `call <index>: expected <values>, actual <values>` | #220 |
| [PLY1095](PLY1095.md) | error | 7 (OracleFailure) | `<reason>` | #220 |

## PLY1100–PLY1199 · javascript

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY1100](PLY1100.md) | error | 4 (InvalidSource) | `<the parser's message>` | PROTOTYPE |
| [PLY1101](PLY1101.md) | error | 3 (UnsupportedConstruct) | `<reason>` | PROTOTYPE |
| [PLY1102](PLY1102.md) | error | 3 (UnsupportedConstruct) | `'<construct>' is not supported yet` | PROTOTYPE |
| [PLY1103](PLY1103.md) | error | 3 (UnsupportedConstruct) | `<reason>` | PROTOTYPE |
| [PLY1104](PLY1104.md) | error | 3 (UnsupportedConstruct) | `the file has no function '<name>' to export` | PROTOTYPE |
| [PLY1105](PLY1105.md) | error | 3 (UnsupportedConstruct) | `<reason>` | PROTOTYPE |
| [PLY1106](PLY1106.md) | error | 3 (UnsupportedConstruct) | `<reason>` | PROTOTYPE |
| [PLY1107](PLY1107.md) | error | 3 (UnsupportedConstruct) | `a thrown value that is not an Error reaches <place>, which observes it` | #1323 |
| [PLY1108](PLY1108.md) | warning | — (3 with --strict) | `export '<key>' is not part of the translation` | #3783 |
| [PLY1109](PLY1109.md) | warning | — (3 with --strict) | `<write> of '<array>', into which outside code may pass a frozen Array: the frozen case is not enforced on this target` | #3753 |
| [PLY1152](PLY1152.md) | error | 3 (UnsupportedConstruct) | `'<operation>' cannot be expressed in JavaScript profile '<profile>'` | PROTOTYPE |
| [PLY1191](PLY1191.md) | error | 6 (TargetBuildFailure) | `node rejected the input: <file>:<line>: SyntaxError: <text>` | #234 |
| [PLY1192](PLY1192.md) | error | 7 (OracleFailure) | `the JavaScript driver exited with code <code>: <standard error>` | #234 |
| [PLY1194](PLY1194.md) | error | 5 (SemanticMismatch) | `call <index>: expected <values>, actual <values>` | #234 |
| [PLY1195](PLY1195.md) | error | 7 (OracleFailure) | `<reason>` | #234 |

## PLY1200–PLY1299 · powerbasic

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY1200](PLY1200.md) | error | 4 (InvalidSource) | `PowerBASIC syntax error: <detail>` | #2348 |
| [PLY1201](PLY1201.md) | error | 3 (UnsupportedConstruct) | `PowerBASIC construct '<construct>' is not supported` | #2348 |
| [PLY1202](PLY1202.md) | error | 4 (InvalidSource) | `unresolved PowerBASIC symbol: <detail>` | #2348 |
| [PLY1203](PLY1203.md) | error | 4 (InvalidSource) | `the $INCLUDE file '<file>' is not found` | #2348 |
| [PLY1250](PLY1250.md) | error | 3 (UnsupportedConstruct) | `<reason>` | #2349 |
| [PLY1251](PLY1251.md) | error | 3 (UnsupportedConstruct) | `<reason>` | #2349 |
| [PLY1255](PLY1255.md) | error | 3 (UnsupportedConstruct) | `<reason>` | #2349 |
| [PLY1265](PLY1265.md) | error | 3 (UnsupportedConstruct) | `<reason>` | #2349 |
| ~~[PLY1267](PLY1267.md)~~ (retired) | error | 3 (UnsupportedConstruct) | `<reason>` | #2349 |
| [PLY1291](PLY1291.md) | error | 6 (TargetBuildFailure) | `PB-Compiler rejected the input: <file>(<line>,<column>): <message>` | #248 |
| [PLY1292](PLY1292.md) | error | 7 (OracleFailure) | `the PowerBASIC program ended outside its error handler: <how>` | #248 |
| [PLY1294](PLY1294.md) | error | 5 (SemanticMismatch) | `call <index>: expected <values>, actual <values>` | #248 |
| [PLY1295](PLY1295.md) | error | 7 (OracleFailure) | `<reason>` | #248 |

## PLY1300–PLY1399 · c

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY1300](PLY1300.md) | error | 4 (InvalidSource) | `C syntax error: <clang's reason>, at clang's line and column` | #1681 |
| [PLY1301](PLY1301.md) | error | 3 (UnsupportedConstruct) | `C construct not supported: <the construct named>` | #1681 |

## PLY1400–PLY1499 · cpp

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY1400](PLY1400.md) | error | 4 (InvalidSource) | `C++ syntax error: <detail>` | #400 |
| [PLY1401](PLY1401.md) | error | 3 (UnsupportedConstruct) | `C++ construct '<construct>' is not supported by the C++ frontend` | #400 |
| [PLY1402](PLY1402.md) | error | 3 (UnsupportedConstruct) | `C++ type '<type>' is not supported by the C++ frontend` | #400 |
| [PLY1403](PLY1403.md) | error | 3 (UnsupportedConstruct) | `C++ call '<call>' is not supported by the C++ frontend` | #400 |
| [PLY1404](PLY1404.md) | error | 4 (InvalidSource) | `unresolved C++ symbol '<symbol>'` | #400 |
| [PLY1450](PLY1450.md) | error | 3 (UnsupportedConstruct) | `construct '<construct>' cannot be emitted as C++` | #399 |
| [PLY1451](PLY1451.md) | error | 3 (UnsupportedConstruct) | `type '<type>' has no C++ representation in profile '<profile>'` | #399 |
| [PLY1452](PLY1452.md) | error | 3 (UnsupportedConstruct) | `intrinsic '<intrinsic>' cannot be emitted as C++` | #399 |
| [PLY1491](PLY1491.md) | error | 6 (TargetBuildFailure) | `<compiler> (<configuration>) rejected the input: <first error line>` | #412 |
| [PLY1492](PLY1492.md) | error | 7 (OracleFailure) | `the C++ driver died outside a call with <exit code or signal>: <standard error>` | #412 |
| [PLY1494](PLY1494.md) | error | 7 (OracleFailure) | `tuple <index>: expected <expected>, actual <actual>` | #412 |
| [PLY1495](PLY1495.md) | error | 7 (OracleFailure) | `<reason>` | #412 |
| [PLY1496](PLY1496.md) | error | 7 (OracleFailure) | `tuple <index>: <build> gives <outcome>, <build> gives <outcome>` | #412 |
| [PLY1497](PLY1497.md) | error | 7 (OracleFailure) | `tuple <index> has undefined behaviour: <first report line>` | #412 |
| [PLY1498](PLY1498.md) | error | 7 (OracleFailure) | `<reason>` | #412 |
| [PLY1499](PLY1499.md) | info | — | `the sanitize build of <compiler> was skipped: the platform has no sanitizers for it` | #412 |

## PLY1500–PLY1599 · rust

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY1500](PLY1500.md) | error | 4 (InvalidSource) | `<E####: the error, or the denied lint and its name>` | #466 |
| [PLY1501](PLY1501.md) | error | 3 (UnsupportedConstruct) | `type '<type>' is not supported by the Rust frontend` | #466 |
| [PLY1502](PLY1502.md) | error | 3 (UnsupportedConstruct) | `'<construct>' is not supported by the Rust frontend` | #466 |
| [PLY1503](PLY1503.md) | error | 2 (UsageError) | `the overflow mode cannot be read from Cargo: <the profile and the reason>` | #466 |
| [PLY1504](PLY1504.md) | error | 4 (InvalidSource) | `the type of '<name>' could not be resolved` | #466 |
| [PLY1510](PLY1510.md) | error | 3 (UnsupportedConstruct) | `'<construct>' is not supported by the Rust frontend` | #463 |
| [PLY1511](PLY1511.md) | error | 3 (UnsupportedConstruct) | `pattern '<pattern>' is not supported` | #463 |
| [PLY1512](PLY1512.md) | error | 3 (UnsupportedConstruct) | `iterating over '<iterable>' is not supported; only integer ranges with rev() and step_by() are` | #463 |
| [PLY1513](PLY1513.md) | error | 3 (UnsupportedConstruct) | `'<construct>' requires coroutine lowering, which the Rust frontend does not provide` | #463 |
| [PLY1520](PLY1520.md) | error | 3 (UnsupportedConstruct) | `'<construct>' is not supported by the Rust frontend` | #465 |
| [PLY1521](PLY1521.md) | error | 3 (UnsupportedConstruct) | `text type '<type>' is not supported` | #465 |
| [PLY1522](PLY1522.md) | error | 3 (UnsupportedConstruct) | `unsafe construct '<construct>' is not supported` | #465 |
| [PLY1523](PLY1523.md) | error | 3 (UnsupportedConstruct) | `smart pointer or interior-mutability type '<type>' is not supported` | #465 |
| [PLY1524](PLY1524.md) | error | 3 (UnsupportedConstruct) | `method '<name>' is not supported on slices, arrays or Vec` | #465 |
| [PLY1525](PLY1525.md) | error | 3 (UnsupportedConstruct) | `collection type '<type>' is not supported` | #465 |
| [PLY1530](PLY1530.md) | error | 3 (UnsupportedConstruct) | `function form '<form>' is not supported` | #464 |
| [PLY1531](PLY1531.md) | error | 3 (UnsupportedConstruct) | `macro '<name>!' is not supported` | #464 |
| [PLY1532](PLY1532.md) | error | 3 (UnsupportedConstruct) | `closure escapes its defining function: <how>` | #464 |
| [PLY1533](PLY1533.md) | error | 3 (UnsupportedConstruct) | `attribute '<name>' is not supported` | #464 |
| [PLY1534](PLY1534.md) | error | 3 (UnsupportedConstruct) | `'<path>' refers to an item outside the supported standard-library subset or to another crate` | #464 |
| [PLY1535](PLY1535.md) | error | 3 (UnsupportedConstruct) | `iterator method '<name>' is not supported` | #464 |
| [PLY1536](PLY1536.md) | error | 2 (UsageError) | `the source profile does not set 'debugAssertions': <macro>` | #464 |
| [PLY1540](PLY1540.md) | error | 3 (UnsupportedConstruct) | `traits are not supported by the Rust frontend: '<construct>' (the object-model contract of #473 and #474)` | #467 |
| [PLY1541](PLY1541.md) | error | 3 (UnsupportedConstruct) | `generic parameters are not supported: '<construct>'` | #467 |
| [PLY1542](PLY1542.md) | error | 3 (UnsupportedConstruct) | `lifetime parameters and reference fields are not supported: '<construct>'` | #467 |
| [PLY1543](PLY1543.md) | error | 3 (UnsupportedConstruct) | `enum '<name>' has variants with data` | #467 |
| [PLY1544](PLY1544.md) | error | 3 (UnsupportedConstruct) | `attribute or derive '<name>' is not supported` | #467 |
| [PLY1545](PLY1545.md) | error | 3 (UnsupportedConstruct) | `'<method or type>' is not supported on Option or Result` | #467 |
| [PLY1546](PLY1546.md) | error | 3 (UnsupportedConstruct) | `destructors are not supported: 'impl Drop for <type>'` | #467 |
| [PLY1550](PLY1550.md) | error | 3 (UnsupportedConstruct) | `'<construct>' cannot be expressed in Rust profile '<profile>' (in <place>)` | #461 |
| [PLY1552](PLY1552.md) | error | 3 (UnsupportedConstruct) | `trap policy 'result' is not available for '<construct>' (in <place>)` | #1392 |
| [PLY1558](PLY1558.md) | error | 3 (UnsupportedConstruct) | `'<construct>' cannot be written as a Rust iterator (in <place>)` | #1391 |
| [PLY1560](PLY1560.md) | error | 3 (UnsupportedConstruct) | `exception region in <function> cannot be emitted under the trap policy '<panic\|result>': '<construct>' is not supported by the Rust backend` | #458 |
| [PLY1566](PLY1566.md) | error | 3 (UnsupportedConstruct) | `views '<first>' and '<second>' may alias and '<second>' is written in <place>; safe Rust cannot express this - provide a no-alias fact or select a copying target profile` | #460 |
| [PLY1567](PLY1567.md) | error | 3 (UnsupportedConstruct) | `mutable overlay view in '<function>' requires unsafe Rust; the target profile sets allowUnsafe to false \| volatile access in '<function>' requires unsafe Rust; the target profile sets allowUnsafe to false` | #460 |
| [PLY1574](PLY1574.md) | error | 3 (UnsupportedConstruct) | `exported names '<first>' and '<second>' both map to '<rust name>'` | #459 |
| [PLY1584](PLY1584.md) | error | 3 (UnsupportedConstruct) | `layout of '<struct>' (<explicit field offsets\|overlapping fields, an untagged union\|packed to <n> bytes\|a size of <n> bytes>) has no safe Rust representation` | #462 |
| [PLY1591](PLY1591.md) | error | 6 (TargetBuildFailure) | `the Rust compiler rejected the input: <every error with its code, text and location>` | #468 |
| [PLY1592](PLY1592.md) | error | 7 (OracleFailure) | `the Rust driver died with exit code <code>: <standard error>` | #468 |
| [PLY1595](PLY1595.md) | error | 7 (OracleFailure) | `<reason>` | #468 |

## PLY1600–PLY1699 · kotlin

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY1600](PLY1600.md) | error | 4 (InvalidSource) | `Kotlin syntax error: <detail>` | #424 |
| [PLY1601](PLY1601.md) | error | 3 (UnsupportedConstruct) | `<the operator, conversion or literal and why>` | #424 |
| [PLY1610](PLY1610.md) | error | 3 (UnsupportedConstruct) | `<the construct and why>` | #421 |
| [PLY1620](PLY1620.md) | error | 3 (UnsupportedConstruct) | `<the construct and why>` | #423 |
| [PLY1630](PLY1630.md) | error | 3 (UnsupportedConstruct) | `<the function or name and why>` | #422 |
| [PLY1640](PLY1640.md) | error | 3 (UnsupportedConstruct) | `<the class, interface, object or nullable type>` | #425 |
| [PLY1641](PLY1641.md) | warning | — (3 with --strict) | `the lock of '@Synchronized' is dropped: the translated code does not synchronize` | #2361 |
| [PLY1642](PLY1642.md) | info | — | `the resource 'top/a.txt' is read from the program's directory: ship it beside the program` | #4285 |
| [PLY1650](PLY1650.md) | error | 3 (UnsupportedConstruct) | `type '<type>' has no Kotlin representation in profile '<profile>'` | #419 |
| [PLY1651](PLY1651.md) | error | 3 (UnsupportedConstruct) | `'<operation>' cannot be expressed in Kotlin profile '<profile>'` | #419 |
| [PLY1658](PLY1658.md) | error | 3 (UnsupportedConstruct) | `<the statement or jump and why>` | #416 |
| [PLY1666](PLY1666.md) | error | 3 (UnsupportedConstruct) | `<the layout, view or pointer and why>` | #418 |
| [PLY1674](PLY1674.md) | error | 3 (UnsupportedConstruct) | `exports '<a>' and '<b>' both map to the Kotlin name '<name>'` | #417 |
| [PLY1682](PLY1682.md) | error | 3 (UnsupportedConstruct) | `<the class, interface or struct and why>` | #420 |
| [PLY1691](PLY1691.md) | error | 6 (TargetBuildFailure) | `the Kotlin toolchain rejected the input: <the compiler's errors with file and line>` | #426 |
| [PLY1692](PLY1692.md) | error | 7 (OracleFailure) | `the Kotlin driver died with exit code <code>: <standard error>` | #426 |
| [PLY1694](PLY1694.md) | error | 7 (OracleFailure) | `call <call>: expected <expected>, actual <actual>` | #426 |
| [PLY1695](PLY1695.md) | error | 7 (OracleFailure) | `<reason>` | #426 |

## PLY1700–PLY1799 · perl

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY1700](PLY1700.md) | error | 4 (InvalidSource) | `Perl <detail>` | #1561 |
| [PLY1701](PLY1701.md) | error | 3 (UnsupportedConstruct) | `Perl construct outside the parser: <construct>` | #1561 |
| [PLY1702](PLY1702.md) | error | 3 (UnsupportedConstruct) | `'<construct>' is not supported by the Perl frontend` | #438 |
| [PLY1710](PLY1710.md) | error | 3 (UnsupportedConstruct) | `'<construct>' is not supported by the Perl frontend` | #435 |
| [PLY1711](PLY1711.md) | error | 3 (UnsupportedConstruct) | `'<construct>' does not target a loop that lexically encloses it in the same sub; dynamic loop control is not imported` | #435 |
| [PLY1720](PLY1720.md) | error | 3 (UnsupportedConstruct) | `array or list operation '<construct>' is not supported by the Perl frontend` | #437 |
| [PLY1721](PLY1721.md) | error | 3 (UnsupportedConstruct) | `reference construct '<construct>' is not supported by the Perl frontend` | #437 |
| [PLY1722](PLY1722.md) | error | 3 (UnsupportedConstruct) | `string operation '<construct>' is not supported; the Perl subset handles byte strings only` | #437 |
| [PLY1723](PLY1723.md) | error | 3 (UnsupportedConstruct) | `pack/unpack template '<template>' is not supported: <reason>` | #437 |
| [PLY1730](PLY1730.md) | error | 3 (UnsupportedConstruct) | `'<construct>' is not supported for subs and modules by the Perl frontend` | #436 |
| [PLY1732](PLY1732.md) | error | 3 (UnsupportedConstruct) | `the code reference '<name>' escapes; only anonymous subs called through the lexical they are assigned to are imported` | #436 |
| [PLY1733](PLY1733.md) | error | 3 (UnsupportedConstruct) | `'<name>' is neither part of this import nor in the Perl call map` | #436 |
| [PLY1740](PLY1740.md) | error | 3 (UnsupportedConstruct) | `'<construct>' uses Perl's object system, which is outside the first Perl subset` | #439 |
| [PLY1741](PLY1741.md) | error | 3 (UnsupportedConstruct) | `'<construct>' observes the order of a hash, which Perl leaves unspecified; sort the keys` | #439 |
| [PLY1742](PLY1742.md) | error | 3 (UnsupportedConstruct) | `error-handling construct '<construct>' is not supported by the Perl frontend` | #439 |
| [PLY1743](PLY1743.md) | error | 3 (UnsupportedConstruct) | `'<construct>' relies on tie, typeglob or special-variable behaviour that is not imported` | #439 |
| [PLY1750](PLY1750.md) | error | 3 (UnsupportedConstruct) | `type '<type>' has no Perl representation in profile '<profile>'` | #433 |
| [PLY1751](PLY1751.md) | error | 3 (UnsupportedConstruct) | `operation '<operation>' cannot be emitted as Perl` | #433 |
| [PLY1758](PLY1758.md) | error | 3 (UnsupportedConstruct) | `control construct '<construct>' has no Perl form` | #430 |
| [PLY1766](PLY1766.md) | error | 3 (UnsupportedConstruct) | `pointer '<construct>' cannot be represented in Perl` | #432 |
| [PLY1767](PLY1767.md) | error | 3 (UnsupportedConstruct) | `a live view of '<source>' as '<target>' is not supported by the Perl backend; use explicit loads and stores` | #432 |
| [PLY1774](PLY1774.md) | error | 3 (UnsupportedConstruct) | `<reason>` | #431 |
| [PLY1775](PLY1775.md) | error | 3 (UnsupportedConstruct) | `the signature of export '<export>' uses '<construct>', which the Perl backend cannot expose` | #431 |
| [PLY1782](PLY1782.md) | error | 3 (UnsupportedConstruct) | `'<construct>' is beyond the Perl backend's plain-Perl subset (hash records, constants, undef, die/eval)` | #434 |
| [PLY1783](PLY1783.md) | error | 3 (UnsupportedConstruct) | `trap kind '<kind>' has no Perl mapping` | #434 |
| [PLY1791](PLY1791.md) | error | 6 (TargetBuildFailure) | `the Perl toolchain rejected the input: <message> at <file> line <line>` | #440 |
| [PLY1792](PLY1792.md) | error | 7 (OracleFailure) | `the Perl driver exited with code <code>: <standard error>` | #440 |
| [PLY1794](PLY1794.md) | error | 5 (SemanticMismatch) | `call <index>: expected <values>, actual <values>` | #440 |
| [PLY1795](PLY1795.md) | error | 7 (OracleFailure) | `<reason>` | #440 |

## PLY1800–PLY1899 · python

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY1800](PLY1800.md) | error | 4 (InvalidSource) | `<CPython's exception class>: <CPython's message>` | #452 |
| [PLY1801](PLY1801.md) | error | 3 (UnsupportedConstruct) | `<reason>` | #452 |
| [PLY1802](PLY1802.md) | error | 3 (UnsupportedConstruct) | `'<construct>' is not supported by the Python frontend` | #452 |
| [PLY1803](PLY1803.md) | error | 3 (UnsupportedConstruct) | `<reason>` | #452 |
| [PLY1804](PLY1804.md) | error | 3 (UnsupportedConstruct) | `the integer '<literal>' needs more than 64 bits, which the import does not hold yet` | #452 |
| [PLY1810](PLY1810.md) | error | 3 (UnsupportedConstruct) | `statement '<statement>' is not supported by the Python frontend` | #449 |
| [PLY1811](PLY1811.md) | error | 3 (UnsupportedConstruct) | `'<name>' may be unbound here; python would raise UnboundLocalError` | #449 |
| [PLY1812](PLY1812.md) | error | 3 (UnsupportedConstruct) | `match pattern '<pattern>' is not supported; supported are literals, '\|', captures, '_' and guards` | #449 |
| [PLY1813](PLY1813.md) | error | 3 (UnsupportedConstruct) | `iteration over '<iterable>' is not supported` | #449 |
| [PLY1820](PLY1820.md) | error | 3 (UnsupportedConstruct) | `sequence operation '<operation>' is not supported by the Python frontend` | #451 |
| [PLY1821](PLY1821.md) | error | 3 (UnsupportedConstruct) | `slice form '<form>' is not supported; slices are imported as values only` | #451 |
| [PLY1822](PLY1822.md) | error | 3 (UnsupportedConstruct) | `string operation '<operation>' is not supported by the Python frontend` | #451 |
| [PLY1823](PLY1823.md) | error | 3 (UnsupportedConstruct) | `struct format or array typecode '<format>' is not supported: <reason>` | #451 |
| [PLY1824](PLY1824.md) | error | 3 (UnsupportedConstruct) | `the protocol operation '<operation>' (<method>) is not resolved: --disable-opt O0063 switches off its static resolution, and the Python frontend has no dynamic form of it` | #780 |
| [PLY1830](PLY1830.md) | error | 3 (UnsupportedConstruct) | `'<feature>' is not supported for functions by the Python frontend` | #450 |
| [PLY1832](PLY1832.md) | error | 3 (UnsupportedConstruct) | `the function value '<name>' escapes, or '<name>' is a generator or coroutine; only direct calls, nested functions called by name, lambdas passed to the listed built-ins and functions passed to a callback parameter are imported` | #450 |
| [PLY1833](PLY1833.md) | error | 3 (UnsupportedConstruct) | `'<name>' is neither part of this import nor in the Python call map` | #450 |
| [PLY1834](PLY1834.md) | error | 3 (UnsupportedConstruct) | `the default of parameter '<name>' is a mutable object shared across calls` | #450 |
| [PLY1840](PLY1840.md) | error | 3 (UnsupportedConstruct) | `'<feature>' is outside the first Python subset (dataclasses, simple final classes, enums); it is imported by <issue>` | #453 |
| [PLY1841](PLY1841.md) | error | 3 (UnsupportedConstruct) | `generic declaration '<declaration>' is not supported; generic classes and functions are imported by #472` | #453 |
| [PLY1842](PLY1842.md) | error | 3 (UnsupportedConstruct) | `dict or set operation '<operation>' is not supported by the Python frontend` | #453 |
| [PLY1843](PLY1843.md) | error | 3 (UnsupportedConstruct) | `exception construct '<construct>' is not supported by the Python frontend` | #453 |
| [PLY1844](PLY1844.md) | error | 3 (UnsupportedConstruct) | `attribute '<name>' of class '<class>' is created dynamically; only attributes assigned in __init__ or declared as dataclass fields are imported` | #453 |
| [PLY1850](PLY1850.md) | error | 3 (UnsupportedConstruct) | `type '<type>' has no Python representation in profile '<profile>' (function '<function>')` | BE-PY-SCALARS |
| [PLY1851](PLY1851.md) | error | 3 (UnsupportedConstruct) | `'<construct>' cannot be expressed in Python profile '<profile>' (function '<function>')` | BE-PY-SCALARS |
| [PLY1858](PLY1858.md) | error | 3 (UnsupportedConstruct) | `control construct '<construct>' has no Python form (function '<function>')` | BE-PY-CONTROL |
| [PLY1874](PLY1874.md) | error | 3 (UnsupportedConstruct) | `exports '<a>' and '<b>' both map to the Python name '<name>'; or: export '<a>' has no valid Python name` | BE-PY-FUNCTIONS |

## PLY1900–PLY1999 · typescript

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY1991](PLY1991.md) | error | 6 (TargetBuildFailure) | `the TypeScript compiler rejected the input: <file>(<line>,<column>): TS<id>: <text>` | #747 |
| [PLY1992](PLY1992.md) | error | 7 (OracleFailure) | `the TypeScript driver exited with code <code>: <standard error>` | #747 |
| [PLY1994](PLY1994.md) | error | 5 (SemanticMismatch) | `call <index>: expected <values>, actual <values>` | #747 |
| [PLY1995](PLY1995.md) | error | 7 (OracleFailure) | `<reason>` | #747 |
| [PLY1996](PLY1996.md) | error | 3 (UnsupportedConstruct) | `the package is not acceptable for the sandbox: <reason>` | #747 |

## PLY2000–PLY2099 · java

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY2000](PLY2000.md) | error | 4 (InvalidSource) | `Java syntax error: <javac's reason>, at javac's line and column` | #1683 |
| [PLY2001](PLY2001.md) | error | 3 (UnsupportedConstruct) | `Java construct not supported: <the construct named>` | #1683 |
| [PLY2091](PLY2091.md) | error | 6 (TargetBuildFailure) | `javac rejected the input: <every error as file:line:column: javac key: text>` | #713 |
| [PLY2092](PLY2092.md) | error | 7 (OracleFailure) | `the Java driver died with exit code <code>: <standard error>` | #713 |
| [PLY2094](PLY2094.md) | error | 7 (OracleFailure) | `call <call>: expected <expected>, actual <actual>` | #713 |
| [PLY2095](PLY2095.md) | error | 7 (OracleFailure) | `<reason>` | #713 |
| [PLY2096](PLY2096.md) | error | 7 (OracleFailure) | `<reason>` | #713 |

## PLY2100–PLY2199 · go

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY2100](PLY2100.md) | error | 4 (InvalidSource) | `Go <kind> error: <message>` | #697 |
| [PLY2101](PLY2101.md) | error | 3 (UnsupportedConstruct) | `type '<type>' is not supported by the Go frontend` | #697 |
| [PLY2102](PLY2102.md) | error | 3 (UnsupportedConstruct) | `'<construct>' is not supported by the Go frontend` | #697 |
| [PLY2150](PLY2150.md) | error | 3 (UnsupportedConstruct) | `type '<type>' has no Go representation in profile '<profile>' (function '<function>')` | #692 |
| [PLY2151](PLY2151.md) | error | 3 (UnsupportedConstruct) | `operation '<operation>' cannot be emitted as Go in profile '<profile>' (function '<function>')` | #692 |
| [PLY2160](PLY2160.md) | error | 3 (UnsupportedConstruct) | `control-flow construct '<construct>' cannot be emitted as Go (function '<function>')` | #689 |
| [PLY2170](PLY2170.md) | error | 3 (UnsupportedConstruct) | `function feature '<feature>' cannot be emitted as Go` | #690 |
| [PLY2172](PLY2172.md) | error | 3 (UnsupportedConstruct) | `functions '<first>' and '<second>' collide as '<name>'` | #690 |
| [PLY2173](PLY2173.md) | error | 3 (UnsupportedConstruct) | `profile setting '<setting>' is missing or invalid: <reason>` | #690 |

## PLY2400–PLY2499 · php

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY2491](PLY2491.md) | error | 6 (TargetBuildFailure) | `PHP syntax check failed: <message> in <file>:<line>` | #727 |
| [PLY2492](PLY2492.md) | error | 7 (OracleFailure) | `php exited with <code>: <stderr>` | #727 |
| [PLY2494](PLY2494.md) | error | 5 (SemanticMismatch) | `call <index>: expected <values>, actual <values>` | #727 |
| [PLY2495](PLY2495.md) | error | 7 (OracleFailure) | `'<export>': <reason>` | #727 |
| [PLY2496](PLY2496.md) | error | 1 (EnvironmentError) | `the php build has <n>-byte integers; 8 are required` | #727 |
| [PLY2497](PLY2497.md) | error | 6 (TargetBuildFailure) | `composer: <message>` | #727 |
| [PLY2498](PLY2498.md) | error | 5 (SemanticMismatch) | `phpunit: <failed> of <total> tests failed` | #727 |

## PLY2500–PLY2599 · ruby

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY2591](PLY2591.md) | error | 6 (TargetBuildFailure) | `ruby rejected '<file>': <message>` | #733 |
| [PLY2592](PLY2592.md) | error | 7 (OracleFailure) | `ruby driver exited with code <code>: <stderr>` | #733 |
| [PLY2594](PLY2594.md) | error | 5 (SemanticMismatch) | `call <index>: expected <values>, actual <values>` | #733 |
| [PLY2595](PLY2595.md) | error | 7 (OracleFailure) | `<reason>` | #733 |

## PLY2600–PLY2699 · visualbasic

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY2600](PLY2600.md) | error | 4 (InvalidSource) | `VBScript syntax error: <detail>` | #1133 |
| [PLY2601](PLY2601.md) | error | 3 (UnsupportedConstruct) | `VBScript construct '<construct>' is not supported` | #1133 |
| [PLY2602](PLY2602.md) | error | 3 (UnsupportedConstruct) | `VBScript call '<call>' is not supported` | #1133 |
| [PLY2603](PLY2603.md) | error | 4 (InvalidSource) | `unresolved VBScript symbol '<symbol>'` | #1133 |
| [PLY2604](PLY2604.md) | error | 4 (InvalidSource) | `invalid VBScript contract: <detail>` | #1133 |
| [PLY2610](PLY2610.md) | error | 4 (InvalidSource) | `<BC id>: <the message of the Visual Basic compiler>` | #1083 |
| [PLY2611](PLY2611.md) | error | 3 (UnsupportedConstruct) | `'<construct>' is not supported by the Visual Basic .NET frontend` | #1083 |
| [PLY2645](PLY2645.md) | error | 4 (InvalidSource) | `the classic Visual Basic parser reports: line <n>: <detail>` | #1090 |
| [PLY2646](PLY2646.md) | error | 3 (UnsupportedConstruct) | `'<construct>' is not supported by the classic Visual Basic profile` | #1090 |
| [PLY2648](PLY2648.md) | error | 4 (InvalidSource) | `<what is not declared, or the operation and the type that do not fit>` | #1090 |
| [PLY2650](PLY2650.md) | error | 3 (UnsupportedConstruct) | `construct '<construct>' cannot be emitted as VBScript` | #1133 |
| [PLY2651](PLY2651.md) | error | 3 (UnsupportedConstruct) | `type '<type>' has no VBScript representation in profile '<profile>'` | #1133 |
| [PLY2652](PLY2652.md) | error | 3 (UnsupportedConstruct) | `intrinsic '<intrinsic>' cannot be emitted as VBScript` | #1133 |
| [PLY2655](PLY2655.md) | error | 3 (UnsupportedConstruct) | `'<construct>' has no form in Visual Basic profile '<profile>'` | #1085 |
| [PLY2656](PLY2656.md) | error | 3 (UnsupportedConstruct) | `type '<type>' has no Visual Basic representation in profile '<profile>'` | #1088 |
| [PLY2657](PLY2657.md) | error | 3 (UnsupportedConstruct) | `'<operation>' cannot be expressed in Visual Basic profile '<profile>'` | #1088 |
| [PLY2658](PLY2658.md) | error | 3 (UnsupportedConstruct) | `exports '<first>' and '<second>' both map to the Visual Basic name '<name>'` | #1086 |
| [PLY2690](PLY2690.md) | error | 6 (TargetBuildFailure) | `the Visual Basic compiler of dotnet-sdk rejected the project: <what the build printed>` | #1096 |
| [PLY2691](PLY2691.md) | error | 6 (TargetBuildFailure) | `LibreOffice Basic did not answer (<outcome>): a module it cannot compile or an uncaught run-time error stops it at a dialog` | #1096 |
| [PLY2692](PLY2692.md) | error | 7 (OracleFailure) | `the LibreOffice Basic driver exited with code <code>: <standard error>` | #1096 |
| [PLY2693](PLY2693.md) | error | 7 (OracleFailure) | `the Visual Basic .NET driver exited with code <code> without its answer: <standard error>` | #1096 |
| [PLY2695](PLY2695.md) | error | 7 (OracleFailure) | `<the driver answered another number of calls, or a line that is no answer>` | #1096 |
| [PLY2696](PLY2696.md) | error | 7 (OracleFailure) | `the recorded dialect table differs from spec/languages/visualbasic/vbnet-errors.yaml at '<entry>'` | #1096 |

## PLY2800–PLY2899 · batch

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY2800](PLY2800.md) | error | 4 (InvalidSource) | `invalid Batch script: <detail>` | #1455 |
| [PLY2802](PLY2802.md) | error | 3 (UnsupportedConstruct) | `'<construct>' is not supported by the Batch frontend` | #1455 |
| [PLY2850](PLY2850.md) | error | 3 (UnsupportedConstruct) | `'<construct>' cannot be emitted for the cmd Batch profile` | #1456 |
| [PLY2851](PLY2851.md) | error | 3 (UnsupportedConstruct) | `'<construct>' cannot be emitted for the dos622 Batch profile` | #1467 |

## PLY3000–PLY3099 · msil

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY3000](PLY3000.md) | error | 4 (InvalidSource) | `<detail>` | #833 |
| [PLY3001](PLY3001.md) | error | 4 (InvalidSource) | `<detail>` | #833 |
| [PLY3002](PLY3002.md) | error | 4 (InvalidSource) | `<detail>` | #833 |
| [PLY3003](PLY3003.md) | error | 3 (UnsupportedConstruct) | `<detail>` | #833 |
| [PLY3004](PLY3004.md) | error | 3 (UnsupportedConstruct) | `<detail>` | #833 |
| [PLY3005](PLY3005.md) | error | 3 (UnsupportedConstruct) | `<detail>` | #833 |
| [PLY3006](PLY3006.md) | error | 3 (UnsupportedConstruct) | `<detail>` | #833 |
| [PLY3007](PLY3007.md) | error | 4 (InvalidSource) | `<detail>` | #833 |
| [PLY3008](PLY3008.md) | error | 3 (UnsupportedConstruct) | `<detail>` | #833 |
| [PLY3050](PLY3050.md) | error | 3 (UnsupportedConstruct) | `construct '<construct>' is not supported by the MSIL backend` | #833 |
| [PLY3051](PLY3051.md) | error | 3 (UnsupportedConstruct) | `type '<type>' is not supported by the MSIL backend` | #833 |
| [PLY3052](PLY3052.md) | error | 3 (UnsupportedConstruct) | `intrinsic '<intrinsic>' is not supported by the MSIL backend` | #833 |
| [PLY3090](PLY3090.md) | error | 7 (OracleFailure) | `CLR oracle failed for '<export>': <cause>` | #867 |
| [PLY3091](PLY3091.md) | error | 6 (TargetBuildFailure) | `ilverify rejects '<assembly>': <method> at IL_<offset>: <message>` | #867 |
| [PLY3092](PLY3092.md) | error | 7 (OracleFailure) | `the CLR harness cannot invoke '<export>': parameter <index> has type <type>` | #867 |

## PLY3100–PLY3199 · jvm

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY3100](PLY3100.md) | error | 4 (InvalidSource) | `<detail>` | #831 |
| [PLY3101](PLY3101.md) | error | 4 (InvalidSource) | `<detail>` | #831 |
| [PLY3102](PLY3102.md) | error | 3 (UnsupportedConstruct) | `<detail>` | #831 |
| [PLY3103](PLY3103.md) | error | 3 (UnsupportedConstruct) | `<detail>` | #831 |
| [PLY3104](PLY3104.md) | error | 3 (UnsupportedConstruct) | `<detail>` | #831 |
| [PLY3105](PLY3105.md) | error | 3 (UnsupportedConstruct) | `<detail>` | #831 |
| [PLY3106](PLY3106.md) | error | 4 (InvalidSource) | `<detail>` | #831 |
| [PLY3107](PLY3107.md) | error | 3 (UnsupportedConstruct) | `<detail>` | #831 |
| [PLY3108](PLY3108.md) | error | 3 (UnsupportedConstruct) | `<detail>` | #831 |
| [PLY3150](PLY3150.md) | error | 3 (UnsupportedConstruct) | `<detail>` | #831 |
| [PLY3151](PLY3151.md) | error | 3 (UnsupportedConstruct) | `<detail>` | #831 |
| [PLY3152](PLY3152.md) | error | 3 (UnsupportedConstruct) | `<detail>` | #831 |
| [PLY3190](PLY3190.md) | error | 7 (OracleFailure) | `JVM oracle failed for '<export>': <cause>` | #843 |
| [PLY3191](PLY3191.md) | error | 7 (OracleFailure) | `the JVM harness cannot invoke '<export>': parameter <index> has type <descriptor>` | #843 |
| [PLY3192](PLY3192.md) | error | 6 (TargetBuildFailure) | `the JVM rejects class '<name>': <error class>: <message>` | #843 |

## PLY3400–PLY3499 · mos65xx

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY3400](PLY3400.md) | error | 4 (InvalidSource) | `machine profile '<id>': <problem>` | ISA-6502-PROFILE |
| [PLY3401](PLY3401.md) | error | 4 (InvalidSource) | `PRG load address $<header> differs from profile load address $<profile>` | ISA-6502-PROFILE |
| [PLY3402](PLY3402.md) | error | 4 (InvalidSource) | `<problem>` | ISA-6502-PROFILE |
| [PLY3403](PLY3403.md) | error | 4 (InvalidSource) | `listing line <line>: <problem>` | ISA-6502-PROFILE |
| [PLY3404](PLY3404.md) | error | 3 (UnsupportedConstruct) | `container format '<format>' is not supported for mos6502` | ISA-6502-PROFILE |
| [PLY3410](PLY3410.md) | error | 3 (UnsupportedConstruct) | `$<address>: opcode $<opcode> is not a documented NMOS 6502 instruction` | ISA-6502-DECODE |
| [PLY3411](PLY3411.md) | error | 4 (InvalidSource) | `$<address>: <mnemonic> needs <needed> operand byte(s), <available> available` | ISA-6502-DECODE |
| [PLY3412](PLY3412.md) | error | 4 (InvalidSource) | `$<address>: no byte to decode` | ISA-6502-DECODE |
| [PLY3415](PLY3415.md) | error | 3 (UnsupportedConstruct) | `$<address>: <mnemonic> has no semantics in this profile` | ISA-6502-SEM-CORE |
| [PLY3430](PLY3430.md) | error | 70 (InternalError) | `<mnemonic> has no <mode> addressing mode` | ISA-6502-ENCODE |
| [PLY3431](PLY3431.md) | error | 70 (InternalError) | `operand <operand> does not fit <mode>` | ISA-6502-ENCODE |
| [PLY3432](PLY3432.md) | error | 70 (InternalError) | `label '<label>' is not defined` | ISA-6502-ENCODE |
| [PLY3433](PLY3433.md) | error | 70 (InternalError) | `label '<label>' is defined twice` | ISA-6502-ENCODE |
| [PLY3450](PLY3450.md) | error | 7 (OracleFailure) | `fixture '<fixture>' cannot be run by the <oracle> oracle: <reason>` | ISA-6502-ORACLE |
| [PLY3460](PLY3460.md) | warning | — | `$<address>: opcode $<opcode> is a reserved <length>-byte NOP on <cpu>` | ISA-65C02-DECODE |

## PLY3500–PLY3599 · z80-8080-68000

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY3501](PLY3501.md) | error | 3 (UnsupportedConstruct) | `$<address>: <bytes> is an undocumented Z80 encoding` | #1052 |
| [PLY3502](PLY3502.md) | error | 4 (InvalidSource) | `$<address>: instruction is truncated after <count> byte(s)` | #1052 |
| [PLY3503](PLY3503.md) | error | 3 (UnsupportedConstruct) | `$<address>: prefix $<prefix> has no documented effect on $<byte>` | #1052 |

## PLY3600–PLY3699 · x86-16

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY3602](PLY3602.md) | error | 3 (UnsupportedConstruct) | `<segment>:<offset>: opcode 0x<opcode> is outside the supported 8086 decoder subset` | #1576 |
| [PLY3603](PLY3603.md) | error | 4 (InvalidSource) | `<segment>:<offset>: instruction is truncated after <count> byte(s)` | #1576 |
| [PLY3640](PLY3640.md) | error | 4 (InvalidSource) | `MZ header: <reason>` | #1657 |
| [PLY3641](PLY3641.md) | error | 4 (InvalidSource) | `relocation <index> at <segment>:<offset> lies outside the load module` | #1657 |
| [PLY3644](PLY3644.md) | error | 3 (UnsupportedConstruct) | `'<file>' is a <format> executable with a DOS stub; only the MZ format is supported` | #1657 |
| [PLY3645](PLY3645.md) | warning | — | `<count> byte(s) follow the load module and are kept as an overlay` | #1657 |
| [PLY3646](PLY3646.md) | error | 4 (InvalidSource) | `invalid DOS COM file: <reason>` | FMT-DOS-COM-READER |
| [PLY3647](PLY3647.md) | error | 3 (UnsupportedConstruct) | `<segment>:<offset>: <construct> is outside the DOS COM exit-status recovery profile` | #1651 |
| [PLY3648](PLY3648.md) | error | 3 (UnsupportedConstruct) | `entry '<name>': <reason>; the DOS COM exit profile emits only a parameterless entry that returns one i32 literal from 0 to 255` | #1652 |

## PLY3700–PLY3799 · x86

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY3700](PLY3700.md) | error | 3 (UnsupportedConstruct) | `bytes <bytes> at <address> are not a defined x86 instruction in mode <mode>` | ISA-X86-DECODE-CORE |
| [PLY3701](PLY3701.md) | error | 3 (UnsupportedConstruct) | `instruction at <address> is truncated after <count> byte(s)` | ISA-X86-DECODE-CORE |
| [PLY3702](PLY3702.md) | error | 3 (UnsupportedConstruct) | `instruction at <address> exceeds 15 bytes` | ISA-X86-DECODE-CORE |
| [PLY3703](PLY3703.md) | warning | — | `'<mnemonic>' at <address> belongs to group '<group>', which is decoded but not lifted; it is kept as an opaque instruction` | ISA-X86-DECODE-CORE |
| [PLY3704](PLY3704.md) | error | 3 (UnsupportedConstruct) | `mode '<mode>' is not a mode of ISA 'x86'` | ISA-X86-DECODE-CORE |
| [PLY3705](PLY3705.md) | error | 3 (UnsupportedConstruct) | `'<mnemonic>' at <address> requires CPU feature '<feature>', which the profile does not enable` | ISA-X86-DECODE-EXT |
| [PLY3730](PLY3730.md) | error | 7 (OracleFailure) | `fixture '<fixture>' observes <what>, which the x86 user-mode oracle cannot report` | #941 |
| [PLY3731](PLY3731.md) | error | 7 (OracleFailure) | `fixture '<fixture>' places memory at <first>..<last>, which is not available to the harness (<reason>)` | #941 |
| [PLY3732](PLY3732.md) | error | 7 (OracleFailure) | `native and emulated runs of '<fixture>' vector '<vector>' differ: <difference>` | #941 |
| [PLY3780](PLY3780.md) | error | 4 (InvalidSource) | `assembler syntax: <reason>` | #1684 |
| [PLY3781](PLY3781.md) | error | 3 (UnsupportedConstruct) | `assembler construct '<name>' is outside the accepted subset` | #1684 |
| [PLY3782](PLY3782.md) | error | 4 (InvalidSource) | `'<mnemonic>' is not a known x86 mnemonic` | #1684 |
| [PLY3783](PLY3783.md) | error | 4 (InvalidSource) | `symbol '<name>' is not defined \| symbol '<name>' is defined twice (first at line <line>)` | #1684 |
| [PLY3784](PLY3784.md) | error | 3 (UnsupportedConstruct) | `'<file>' parsed as x86 assembler text (<n> line(s)); assembling it to machine code is not supported yet (#912)` | #1684 |

## PLY3800–PLY3899 · arm

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY3800](PLY3800.md) | error | 3 (UnsupportedConstruct) | `word <word> at <address> is not a defined <set> instruction` | ISA-ARM32-DECODE-A32 |
| [PLY3801](PLY3801.md) | error | 3 (UnsupportedConstruct) | `instruction at <address> is truncated (<count> of <length> byte(s))` | ISA-ARM32-DECODE-A32 |
| [PLY3802](PLY3802.md) | warning | — | `'<instruction>' at <address> belongs to group '<group>', which is decoded but not lifted; it is kept as an opaque instruction` | ISA-ARM32-DECODE-A32 |
| [PLY3803](PLY3803.md) | error | 3 (UnsupportedConstruct) | `word <word> at <address> is UNPREDICTABLE (<reason>)` | ISA-ARM32-DECODE-A32 |
| [PLY3804](PLY3804.md) | error | 3 (UnsupportedConstruct) | `mode '<mode>' or byte order '<order>' is not supported for ISA 'arm32'` | ISA-ARM32-DECODE-A32 |
| [PLY3805](PLY3805.md) | error | 3 (UnsupportedConstruct) | `'<mnemonic>' at <address> requires CPU feature '<feature>'` | ISA-ARM32-DECODE-A32 |
| [PLY3850](PLY3850.md) | error | 3 (UnsupportedConstruct) | `word <word> at <address> is not an allocated A64 instruction` | ISA-A64-DECODE |
| [PLY3851](PLY3851.md) | error | 3 (UnsupportedConstruct) | `instruction at <address> is truncated (<count> of 4 byte(s))` | ISA-A64-DECODE |
| [PLY3852](PLY3852.md) | warning | — | `'<mnemonic>' at <address> belongs to group '<group>', which is decoded but not lifted; it is kept as an opaque instruction` | ISA-A64-DECODE |
| [PLY3853](PLY3853.md) | error | 3 (UnsupportedConstruct) | `'<mnemonic>' at <address> requires CPU feature '<feature>'` | ISA-A64-DECODE |
| [PLY3854](PLY3854.md) | error | 3 (UnsupportedConstruct) | `mode '<mode>' or byte order '<order>' is not supported for ISA 'aarch64'` | ISA-A64-DECODE |

## PLY3900–PLY3999 · tokenized-basic

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY3900](PLY3900.md) | error | 4 (InvalidSource) | `'<file>' is too short to be a Commodore BASIC program (<n> byte(s))` | #1005 |
| [PLY3901](PLY3901.md) | error | 4 (InvalidSource) | `load address $<address> is not the BASIC start of a known dialect; pass a dialect explicitly` | #1005 |
| [PLY3902](PLY3902.md) | warning | — | `line <n>: stored link $<link> differs from the next line's address $<address>` | #1005 |
| [PLY3903](PLY3903.md) | error | 4 (InvalidSource) | `line <n> at offset <offset> is not terminated` | #1005 |
| [PLY3904](PLY3904.md) | warning | — | `line number <n> follows <previous> \| line number <n> exceeds 63999` | #1005 |
| [PLY3905](PLY3905.md) | error | 4 (InvalidSource) | `program ends at offset <offset> without an end marker` | #1005 |
| [PLY3910](PLY3910.md) | error | 4 (InvalidSource) | `line <n>: byte $<byte> is not a token of dialect '<dialect>'` | #1008 |
| [PLY3911](PLY3911.md) | error | 4 (InvalidSource) | `line <n>: character U+<code> has no PETSCII code` | #1008 |
| [PLY3912](PLY3912.md) | error | 4 (InvalidSource) | `line <n>: malformed escape '<escape>': <reason>` | #1008 |
| [PLY3913](PLY3913.md) | error | 4 (InvalidSource) | `listing line <n>: expected a line number from 0 to 63999` | #1008 |
| [PLY3935](PLY3935.md) | error | 7 (OracleFailure) | `VICE run of '<program>' failed: <cause>` | FMT-CBMBASIC-ORACLE |
| [PLY3936](PLY3936.md) | error | 7 (OracleFailure) | `petcat <operation> failed for dialect '<dialect>': <cause>` | FMT-CBMBASIC-ORACLE |
| [PLY3960](PLY3960.md) | error | 7 (OracleFailure) | `PC-BASIC <operation> failed: <cause>` | FMT-GWBASIC-ORACLE |

## PLY4000–PLY4099 · machine

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY4000](PLY4000.md) | error | 4 (InvalidSource) | `'<name>' is not a register or flag of machine profile '<profile>'` | MACH-IR |
| [PLY4001](PLY4001.md) | error | 4 (InvalidSource) | `'<instruction>' has type <type> but register '<register>' is <bits> bits wide` | MACH-IR |
| [PLY4002](PLY4002.md) | error | 4 (InvalidSource) | `flag '<flag>' is read at <where> but is undefined after <undefined at>` | MACH-IR |
| [PLY4003](PLY4003.md) | error | 4 (InvalidSource) | `'@<function>' uses machine operations but module '<module>' declares no machine profile; or: machine profile '<profile>': <reason>` | MACH-IR |
| [PLY4004](PLY4004.md) | error | 4 (InvalidSource) | `'<instruction>' is not allowed in '@<function>' after normalization to root registers` | MACH-IR |
| [PLY4005](PLY4005.md) | error | 4 (InvalidSource) | `'@<function>' is not well-formed MachineIR: <problem>` | MACH-IR |
| [PLY4006](PLY4006.md) | error | 4 (InvalidSource) | `MachineIR text is not valid: <problem>` | MACH-IR |
| [PLY4009](PLY4009.md) | error | 4 (InvalidSource) | `address ranges '<a>' and '<b>' overlap at <address>` | MACH-REGIONS |
| [PLY4010](PLY4010.md) | warning | — | `'<instruction>' at <where> accesses constant address <address>, which no declared region covers; treated as unknown memory` | MACH-REGIONS |
| [PLY4011](PLY4011.md) | error | 4 (InvalidSource) | `address range '<name>' ends before it starts; or: address range '<name>' exceeds the <bits>-bit address space of '<isa>'` | MACH-REGIONS |
| [PLY4023](PLY4023.md) | error | 4 (InvalidSource) | `volatile access of <type> cannot be resized to <type>` | #146 |
| [PLY4024](PLY4024.md) | error | 4 (InvalidSource) | `'<operation>' in '<function>' cannot be applied to the volatile view <type>; expand it to single volatile accesses \| '<operation>' in '<function>' drops the volatile qualifier of <type>` | #146 |
| [PLY4025](PLY4025.md) | error | 4 (InvalidSource) | `interrupt vector <vector> is outside 0..<last> for machine profile '<profile>'; or: trap kind '<kind>' requires a vector` | MACH-TRAP |
| [PLY4026](PLY4026.md) | warning | — | `software interrupt <vector> at <where> has no service contract; all registers and unknown memory are assumed read and written` | MACH-TRAP |
| [PLY4030](PLY4030.md) | error | 1 (EnvironmentError) | `machine vector file '<file>' is not valid: <reason>` | MACH-TRACE |
| [PLY4031](PLY4031.md) | error | 5 (SemanticMismatch) | `'<fixture>' vector '<vector>': <what> expected <expected>, actual <actual>` | MACH-TRACE |
| [PLY4032](PLY4032.md) | error | 1 (EnvironmentError) | `'<file>' observes '<name>', which machine profile '<profile>' does not define` | MACH-TRACE |
| [PLY4033](PLY4033.md) | error | 1 (EnvironmentError) | `'<fixture>' vector '<vector>': the reference produced <count> event(s) of kind '<kind>' but the projection does not observe that kind` | MACH-TRACE |
| [PLY4034](PLY4034.md) | error | 3 (UnsupportedConstruct) | `opaque instruction <id> at <where> cannot be interpreted; or: <kind> trap <id> at <where> resumes but no trap model handles it` | MACH-INTERP |
| [PLY4035](PLY4035.md) | error | 5 (SemanticMismatch) | `undefined flag '<flag>' is read at <where>; or: uninitialized register '<register>' is read at <where>; or: unwritten memory at <address> is read at <where>` | MACH-INTERP |
| [PLY4036](PLY4036.md) (reserved) | error | 5 (SemanticMismatch) | `device model has no value for a <bits>-bit read of <space>:<address>` | MACH-INTERP |
| [PLY4037](PLY4037.md) (reserved) | error | 3 (UnsupportedConstruct) | `code write at <address> overlaps the lifted instruction at <instruction>` | MACH-INTERP |
| [PLY4038](PLY4038.md) | error | 5 (SemanticMismatch) | `indirect jump at <where> went to <address>, which is not among its listed targets; or: indirect jump at <where> has unresolved targets` | MACH-INTERP |
| [PLY4039](PLY4039.md) | error | 10 (BudgetExceeded) | `the interpretation of '@<function>' exceeded its budget of <steps> steps` | MACH-INTERP |
| [PLY4055](PLY4055.md) | error | 1 (EnvironmentError) | `binary manifest '<file>' is not valid: <reason>` | MACH-BIN-MANIFEST |
| [PLY4056](PLY4056.md) | error | 1 (EnvironmentError) | `'<image>' has SHA-256 <actual>, the manifest expects <expected>` | MACH-BIN-MANIFEST |
| [PLY4057](PLY4057.md) | error | 1 (EnvironmentError) | `manifest states <field> '<value>' but <other> states '<other value>'` | MACH-BIN-MANIFEST |
| [PLY4058](PLY4058.md) | error | 1 (EnvironmentError) | `entry '<name>' at <address> is not inside executable code; or: range <start>..<end> lies outside the image` | MACH-BIN-MANIFEST |
| [PLY4059](PLY4059.md) | error | 1 (EnvironmentError) | `'<file>' is not a recognized container; give the manifest field 'container' or use a raw profile` | MACH-BIN-MANIFEST |
| [PLY4060](PLY4060.md) | error | 1 (EnvironmentError) | `'<file>' is not a complete ELF file: <detail>` | MACH-BIN-ELF |
| [PLY4061](PLY4061.md) | error | 3 (UnsupportedConstruct) | `ELF <field> '<value>' is not supported` | MACH-BIN-ELF |
| [PLY4062](PLY4062.md) | error | 1 (EnvironmentError) | `ELF structure is corrupt: <detail>` | MACH-BIN-ELF |
| [PLY4063](PLY4063.md) | warning | — | `relocation type <type> at <address> is not supported; code that depends on it cannot be translated standalone` | MACH-BIN-ELF |
| [PLY4064](PLY4064.md) | error | 1 (EnvironmentError) | `'<file>' is not a complete PE/COFF file: <detail>` | MACH-BIN-PE |
| [PLY4065](PLY4065.md) | error | 3 (UnsupportedConstruct) | `PE/COFF <field> '<value>' is not supported` | MACH-BIN-PE |
| [PLY4066](PLY4066.md) | error | 1 (EnvironmentError) | `PE structure is corrupt: <detail>` | MACH-BIN-PE |
| [PLY4067](PLY4067.md) | warning | — | `relocation type <type> at <address> is not supported; code that depends on it cannot be translated standalone` | MACH-BIN-PE |
| [PLY4070](PLY4070.md) | warning | — | `indirect <jump> at <address> could not be resolved; code reachable only through it stays undecoded` | #942 |
| [PLY4071](PLY4071.md) | warning | — | `bytes at <address> reached from <address> do not decode as <isa> <mode>; '<function>' is incomplete` | #942 |
| [PLY4072](PLY4072.md) | warning | — | `byte <address> belongs to instructions starting at <address> and at <address>` | #942 |
| [PLY4073](PLY4073.md) | warning | — | `control flow from <address> leaves the code at <address>` | #942 |
| [PLY4074](PLY4074.md) | error | 10 (BudgetExceeded) | `discovery stopped after <n> instructions` | #942 |
| [PLY4080](PLY4080.md) | error | 3 (UnsupportedConstruct) | `'<construct>' cannot be emitted as a linked Linux ELF kernel` | MACH-BIN-ELF |
| [PLY4090](PLY4090.md) | error | 4 (InvalidSource) | `invalid x86-64 instruction in '<file>' at <address>` | #1575 |
| [PLY4091](PLY4091.md) | error | 3 (UnsupportedConstruct) | `ELF scalar recovery of '<file>' cannot continue: <detail>` | #1575 |

## PLY4100–PLY4199 · dataflow

| Code | Severity | Exit code | Message | Owner |
| --- | --- | --- | --- | --- |
| [PLY4100](PLY4100.md) | error | 70 (InternalError) | `DIR '<function>' block <b> instruction <i>: operand <n> of '<operation>' has type <actual>, expected <expected>` | #130 |
| [PLY4101](PLY4101.md) | error | 70 (InternalError) | `DIR '<function>': use of <value> in block <b> is not dominated by its definition` | #130 |
| [PLY4102](PLY4102.md) | error | 70 (InternalError) | `DIR '<function>': edge <e> of block <b> to block <t> passes <k> arguments, the target has <m> parameters` | #130 |
| [PLY4103](PLY4103.md) | info | — | `'<function>': structured through a dispatch loop (<reason>)` | #2209 |
| [PLY4104](PLY4104.md) | error | 70 (InternalError) | `DIR '<function>' block <b>: <reason>` | #130 |
| [PLY4105](PLY4105.md) | error | 70 (InternalError) | `DIR interpreter step budget of <n> exhausted in '<function>'` | #2207 |
| [PLY4106](PLY4106.md) | error | 4 (InvalidSource) | `DIR text line <n>: <reason>` | #2206 |
| [PLY4107](PLY4107.md) | warning | — | `'<function>' stays a tree: <construct> has no DIR form yet` | #2208 |
| [PLY4108](PLY4108.md) | error | 70 (InternalError) | `DIR '<function>': call of '<callee>' with <k> arguments, it takes <m>` | #130 |
