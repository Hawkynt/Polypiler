# Contributing

Thanks for helping improve **Polypiler**. This guide covers building, testing, and the conventions
every change is expected to follow. Coding agents must also read [`AGENTS.md`](AGENTS.md).

**Every change starts as an issue written to [`ISSUES.md`](ISSUES.md)** — how work is cut into issues,
the Definition of Ready (user stories, Gherkin acceptance criteria, test design, measured thresholds)
and the Definition of Done. The skeletons are in [`.github/ISSUE_TEMPLATE/`](.github/ISSUE_TEMPLATE/).

## Claiming an issue

Before you start on an issue, claim it, so that nobody else picks up the same work. Only issues
labelled `state:ready` can be claimed; drafts, blocked issues and epics cannot (see the lifecycle in
[`ISSUES.md`](ISSUES.md#lifecycle)).

Claiming means replacing the `state:ready` label with `in-flight`. GitHub only lets people with write
access change labels, so if you don't have it, use a comment instead:

| Comment | Effect |
| --- | --- |
| `/claim` | Replaces `state:ready` with `in-flight` and assigns the issue to you. |
| `/unclaim` | Hands the issue back: `in-flight` becomes `state:ready` again and you are unassigned. |

The command has to be the whole first line of the comment. The `claim` workflow confirms it with a 👍
reaction; if the issue can't be claimed, it replies with the reason and changes nothing.

**You have to be enabled first.** The commands only work for logins listed in the repository
variable `CLAIMERS`; comments from anyone else are ignored, without a reply. To be added, leave a
comment on the issue you would like to work on, mentioning @Hawkynt, and say that you want to be able
to claim issues. Once you're on the list, `/claim` works on every `state:ready` issue.

## Prerequisites

- A recent [.NET SDK](https://dotnet.microsoft.com/download) matching the `TargetFramework` in
  `Directory.Build.props`.
- `perl` and `node` are only needed to run the release/versioning scripts locally; CI provides them.
- Every external toolchain a test runs, and the version it expects, is pinned in
  [`tooling/toolchains.lock`](tooling/toolchains.lock). `polypiler-tooling toolchains probe` lists the
  core toolchains and how this machine compares (`--only node,dotnet-sdk` narrows it, `--format json`
  prints one object per line); `polypiler-tooling toolchains validate` checks the file itself. A test
  marked `[RequiresToolchain("<key>")]` is inconclusive when its toolchain is absent or at another
  version, and fails instead when `POLYPILER_REQUIRE_TOOLCHAINS=1`.
- Upstream files the tests read are pinned in [`tooling/corpus/corpus.yaml`](tooling/corpus/corpus.yaml)
  by repository and commit, never copied into this repository. `polypiler-tooling corpus import`
  (with `--source <checkout>` for each local clone that holds a pin, otherwise it fetches the commit
  with `git`) writes them to the git-ignored `corpus/upstream/` and checks them against
  [`tooling/corpus/corpus.lock.json`](tooling/corpus/corpus.lock.json); `corpus verify` re-hashes
  them offline. A test reads one with `CorpusFixture.Open("<fixture id>")`. A new fixture entry is
  added with `corpus import --update-lock`, and `corpus discover --repository <owner/repo> --glob
  <pattern>` prints stubs for it.
  A fetch in which nothing arrives for a minute, or that the network or the server ends, is tried up to
  three times; a commit or repository that does not exist is reported at once.
- Expected values the repository keeps itself are golden files: every `*.vectors.json` and every file
  in a `golden/` folder below `tests/fixtures` or `tests/vectors`, and every file a
  `golden.provenance.json` marker covers (the MPFR vectors of `tests/vectors/float`, the node
  recordings of `tests/fixtures/prototype/js/recorded`). Each names an independent source - a
  published document, a toolchain of the lock, or a pinned upstream file - and never Polypiler.
  Each has a lock file of its own, `tests/fixtures/golden.lock/<path of the golden file>.sha256`,
  holding `<sha256> <bytes>` and a line break, so two pull requests that change different golden
  files never touch the same lock line (#2085; a branch made before then moves over with
  `tooling/golden/migrate-lock.sh`); `polypiler-tooling integrity check` compares them, and in CI also refuses a commit that changes one
  together with code (`--base`). A deliberate change - regenerated with the reference tool, never
  edited to fit the output - is recorded with `integrity seal <path>...` and a line
  `- <path>: <reason> (source: <source>)` in a file of its own,
  `tests/fixtures/golden.changes/<issue>-<slug>.md`, in a commit of its own. Each pull request writes
  its own file, so two never conflict; the single log
  [`tests/fixtures/golden.changes.md`](tests/fixtures/golden.changes.md) holds the changes before
  #1793 and is frozen - a line added to it does not count.
- Licences are checked against [`tooling/licensing/policy.yaml`](tooling/licensing/policy.yaml).
  `polypiler-tooling licenses scan --mode corpus` checks every imported corpus file;
  `licenses scan --mode distribution --root <dir>` checks a tree that ships, where reference-only
  licences (`GPL-2.0-only`, AGPL) and model weights are refused. A file's licence is its
  `SPDX-License-Identifier` header, else a reviewed override of the policy, else its nearest
  `LICENSE`/`COPYING` file, recognized by the texts in `tooling/licensing/texts/`; a `licences.yaml`
  at the root of a scanned tree says which variant (`-only`, `-or-later`) a shared text means. In
  the corpus, a fixture's declared licence that an adapter audit (`spec/adapters/*/licence-audit.yaml`)
  records for the file, with a notice imported at the pin, takes the place of the licence file (source
  `notice`); such a file under a licence the policy does not list is reference-only in corpus mode
  while its audit keeps it unused (decision `blocked` or `reference-only`, no `usedBy`). The
  report goes to `artifacts/licenses/report.json`. `licenses inventory` checks that every
  `THIRD-PARTY-NOTICE.*` file and every NuGet package is listed in
  [`tooling/licensing/third-party.yaml`](tooling/licensing/third-party.yaml) with an allowed licence,
  so converting code or adding a package adds its row there. Only the repository owner moves a
  licence between the policy's lists, with a row in
  [`tooling/licensing/DECISIONS.md`](tooling/licensing/DECISIONS.md).
- Whatever is derived from a GPL file is GPL. A distribution scan of a generated package (a root
  holding `polypiler.manifest.json`) computes the package's effective licence from the licences of
  its inputs and helpers - any GPL member makes it `GPL-3.0-or-later`, else any LGPL member
  `LGPL-3.0-or-later`, else the permissive identifiers joined by `AND` - fails when the manifest's
  `licensing.outputLicence` states less, and writes `artifacts/licenses/effective.json`.
  `polypiler-tooling sbom generate (--manifest <file> | --inventory <file>) --out <dir>` writes what
  such a package carries about what it is made of: `sbom.cdx.json` (CycloneDX 1.6, validated in the
  tests against the official schema vendored in `spec/schemas/third-party/cyclonedx/`),
  `THIRD_PARTY_NOTICES.md` (each upstream repository and licence, the files taken, and the full text
  of every licence named) and `PROVENANCE.md` (one row per source file). All three come from one
  inventory (`tests/fixtures/infra/sbom/*.inventory.json` shows the form), are byte-identical for equal
  inventories and are written all or none: a shipped component without a licence is `PLY0037`, one the
  policy does not allow in a distribution `PLY0024`, and the package's licence is its effective
  licence, so a subject that states less is refused as above.
  `licenses scan --mode project` is the fence around the LGPL compiler: no file of a `Polypiler.*`
  folder may carry a GPL, reference-only or denied licence, by header, licence file or notice entry.
  Every entry of a `THIRD_PARTY_NOTICES.md` (one per `## ` section) or `THIRD-PARTY-NOTICE.<Name>.txt`
  (one per file) there carries the lines `Origin: <owner/repo@sha:path or URL>` and
  `Licence: <SPDX expression>`, one pair per work it records.
- Code a translation copies into its output is MIT ([`LICENSE-OUTPUT.md`](LICENSE-OUTPUT.md)): the
  helpers of `Polypiler.Core.Backends.CSharp/Helpers` and `Polypiler.Core.Backends.JavaScript/Helpers`
  and the portable implementations of `Polypiler.Core.IR/Float/Operations`. Unlike every other `.cs`
  file of the repository, each of these starts with `// SPDX-License-Identifier: MIT`, or with the
  expression of what it is converted from (`MIT AND BSD-2-Clause` for FreeBSD's `fmaf`), and
  `HelperLicenceTests` fails on one without it. A new helper goes into one of these folders; a
  backend reports what it emitted with its origin and licence (`GeneratedFile.Helpers`), and
  `translate` states the output's licence from the input's own header and the helpers' licences.
- An adapter compiles, links or loads an upstream file only when its licence audit
  (`spec/adapters/<adapter>/licence-audit.yaml`, format
  [`spec/schemas/adapter-audit.schema.json`](spec/schemas/adapter-audit.schema.json)) records it as
  `usable`: one record per file with its digest at the pin, licence, origin and the notice that says
  so, and one entry per provider or set of weights fetched from elsewhere.
  `polypiler-tooling catalog audit-adapter --audit <file> [--touch <path>]...` holds the audit against
  the imported corpus and refuses a touched path without a usable record (`PLY0950`); a model, a
  restricted asset of the policy, needs the audit's clearance granted as well.
- A catalogue directory (`catalog/index.json` and the vector files it names, [docs/catalog/model.md](docs/catalog/model.md))
  is checked by `polypiler-tooling catalog check [--catalog <path>]`: every broken model rule is `PLY0900`, and an
  entry is never accepted with a problem attached. The index is built from `spec/catalog/`, never edited by hand:
  after changing a document run `polypiler-tooling catalog build` and commit `catalog/index.json`; CI runs
  `catalog build --check` and refuses a stale index (`PLY0902`, [docs/catalog/store.md](docs/catalog/store.md)).
  Documents of a whole source family are not written by hand but imported from a reviewed descriptor with
  `polypiler-tooling catalog import --family tooling/catalog/families/<family>.yaml` ([docs/catalog/import.md](docs/catalog/import.md)).
- Generated and foreign code is built and run only through the cross-language runner
  (`Polypiler.Core.Verification/Running`), under the limits of
  [`tooling/ci/runner.yaml`](tooling/ci/runner.yaml): a step is held to its processor time, 60 s by default,
  and the wall-clock time, 240 s, only stops one that sleeps or blocks, so a loaded machine does not
  fail a build (`PLY0031` names which of the two it hit). On Linux with a working `bwrap` (bubblewrap) the
  runner isolates: no network, the caller's home, `/tmp` and a temporary folder elsewhere (`TMPDIR`)
  hidden, nothing writable but the run's own directory.
  Without it, and on Windows and macOS, the runner only limits, and refuses untrusted code with
  `PLY0034`.
- Whatever Polypiler generates must come out the same when it is generated again.
  `polypiler-tooling rebuild check --output <dir> [--runs <n>] [--input <path>]... -- <toolchain key>
  <args>` runs a command through the runner `n` times (at least 2), each in a fresh directory that
  starts with the `--input` files and directories, with `{output}` in the arguments standing for the
  output directory; it prints each run's tree hash (the SHA-256 of the `sha256sum` listing of the
  tree) and reports every file that differs, or that only one run wrote, as `PLY0036`.
  `rebuild compare <dir> <dir>` compares two trees built outside the runner, such as two ReadyToRun
  publishes. `polypiler.manifest.json` is compared as canonical JSON. Content that may differ between
  runs is exempted only in [`tooling/ci/rebuild-ignore.yaml`](tooling/ci/rebuild-ignore.yaml), each
  entry with its reason; the `deterministic rebuild` CI job checks the embedded floating-point
  implementations, a strict float translation and the ReadyToRun publish of `polypiler`.

## Build

```bash
dotnet restore Polypiler.slnx
dotnet build Polypiler.slnx -c Release --no-restore
```

## Test

```bash
dotnet test Polypiler.slnx -c Release                         # everything
dotnet test Polypiler.Tests -c Release                        # the unit tests, which carry the coverage
dotnet test Polypiler.Tests.Acceptance -c Release             # the executable, node and the C# compiler
dotnet test Polypiler.slnx -c Release --filter "TestCategory!=Slow&TestCategory!=EndToEnd&TestCategory!=OsIntegration&TestCategory!=ExternalInterop&TestCategory!=PolyglotInterop&TestCategory!=Performance"   # the fast tier
polypiler-tooling test focus --run                            # the tests of what your branch changed
```

Tests are [NUnit](https://nunit.org). New behaviour is test-first: add the failing test, then make it
pass. Keep test data deterministic (fixed seeds/strings) and generate it in setup rather than
committing large binary fixtures.

### The three tiers

Each tier answers its own question, and only the last one runs everything:

| Tier | Where | Runs | Answers |
|---|---|---|---|
| Focused | your machine, before you push | `polypiler-tooling test focus --run` | does my change work, in minutes |
| Push | `smoke.yml`, on every push to a working branch | the fast tier, the layers the branch selects, the focused core tests, `dotnet format`, the structural jobs | will my pull request pass the train |
| Train | `ci.yml` on `merge-train`, once per batch | the full battery | is `main` still reliable |

**Focused.** `test focus` compares the working tree with the merge base of `--base` (`origin/main` by
default) and `HEAD` - committed, uncommitted and untracked files alike, or the paths a `--changed` file
lists - and selects:

- for a source project `Polypiler.[Core.]<A>.<B>`, the test folder `<A>/<B>` of `Polypiler.Tests` and of
  `Polypiler.Tests.Acceptance`, or each folder named `<B>` where there is none
  (`Polypiler.Core.Frontends.Kotlin` selects `Polypiler.Tests.Frontends.Kotlin` and
  `Polypiler.Tests.Acceptance.Kotlin`);
- for a frontend or a backend, also every test folder with a file that imports its namespace (`using`
  it or a namespace below it): the JavaScript frontend's class tests live in `Objects`, its collection
  tests in `Collections`;
- for a frontend or the IR, also every backend folder of `Polypiler.Tests` (`Polypiler.Tests.Backends.`),
  since what they lower decides what every backend emits, and the features of every language
  (`tests/features/lang`), which run it;
- for a file of a test project, the namespace of its folder; for a feature file of `tests/features`,
  the class Reqnroll generates for it; for `tests/fixtures/<name>`, every test folder named `<name>`;
- the `Layer.<x>` category of every layer whose `paths` match, unless one of its toolchains is missing
  here: then its tests are left out and a notice says so, and the push tier runs them;
- always, the structural tests that `focus` lists in `tooling/ci/layers/core.yaml`: module rules,
  the documents and decision records, the diagnostics registry and the error catalogue, the golden
  files, the CI layers and their audit.

The slow categories of those areas are included; only `Sweep` and `UnderLoad`, which have jobs of
their own, are not. A changed project without a test folder (`Polypiler.Core`, for one) selects
nothing and gets a notice: the push tier and the train cover it.

```bash
polypiler-tooling test focus                     # the dotnet test command line, notices on stderr
polypiler-tooling test focus --print-filter      # the --filter expression alone
polypiler-tooling test focus --run               # run it (builds first)
polypiler-tooling test focus --base upstream/main --layer core --print-filter   # what core-focus runs
```

**Push.** `smoke.yml` runs the fast tier and, in the same run, calls `ci.yml` with `tier: push` and
the layers `ci matrix --tier push` selects for the paths changed since the merge base with `main`. A
layer file's `push` decides: `paths` (the default) runs the layer's job when a changed path matches its
`paths`, `always` on every push, `never` on none, `focus` runs the job `core-focus` instead - format,
spec validation, the CI audit and the focused selection of `test focus --layer core`, on Linux and
Windows, each in two parts side by side: the backend tests and every other one. On Linux the
selection leaves out the fast tier, which the job `smoke` of the same run has on the same commit. `always: true` is the train's setting and plays no part here: `core` is `focus`, and `corpus`
runs on push only when its `paths` match. The structural jobs `golden integrity`, `generated documents`
and `licence fence` run on every push. Every push-tier job belongs to the Smoke run, so a failure in
one fails Smoke, the check the train boards on. The job summary of `push tier selection` lists the
layers each changed path selects; `ci explain` prints the same table for a pull request's description.

**Train.** The train dispatches `ci.yml` without inputs, and so does `release.yml`: every job runs, as
it always did.

**One build per operating system.** The job `shared-build` of `ci.yml` builds the solution in Release
with warnings as errors, once on Linux and once on Windows, and the jobs that test it unpack that build
with the action `.github/actions/shared-build` instead of building it again. A new job on
`ubuntu-latest` or Windows does the same: `needs: shared-build`, the action right after the checkout,
then `dotnet test --no-build` or `dotnet run --no-build`. `layer-native` (an Arch Linux container and
macOS) and the coverage shards (a Debug build) build for themselves.

**When the train fails where the push tier did not look.** A batch that fails in a layer the push tier
did not run for the failing pull request shows a gap in that layer's `paths` (or `push`). The pull
request that fixes the failure also widens them, so that the next such change fails on its own push:
add the paths of the change to the layer file, check with `ci explain` that they select it, and say so
in the pull request.

### Every test runs in parallel

Both test projects declare `[assembly: Parallelizable(ParallelScope.All)]` with
`FixtureLifeCycle(LifeCycle.InstancePerTestCase)`: every case gets its own fixture instance and runs
beside the others, one NUnit worker per logical processor. `Polypiler.Tests` runs with the server
garbage collector, because most of its tests allocate hard, and both projects run without tiered PGO
(`TieredPGO`): most methods of a run are called too few times to pay back their instrumented code
(#4121). What that asks of a test:

- **Share nothing mutable.** A working directory comes from the `[SetUp]` of the case. A cache is a
  `ConcurrentDictionary` of `Lazy` values, filled during the run and never written to disk — the
  compiled fixtures, the builds of `GeneratedCSharp`, the translations of the acceptance tests.
  Never fill one under a `lock` over the whole cache: every other test that wants a value waits for the
  one being made.
- **Compile against shared references.** A test that calls Roslyn takes the assemblies of the running .NET
  from `RuntimeReferences.Of` and passes `concurrentBuild: false`: a `MetadataReference` of its own makes
  Roslyn read the core library again for every compilation, and a parallel compilation competes with the
  other tests for the same processors.
- **Process-wide state is the exception.** A test that swaps `Console.Out` is `[NonParallelizable]`,
  with a comment saying why; nothing else is.
- **One case per fixture and profile.** A test that loops over fixtures, profiles or millions of
  calls inside one method keeps the scheduler from spreading it and ends up as the last test of the
  run. It takes the fixture, the profile or a slice of the calls as an argument instead.

The acceptance tests start processes where a process is what they are about. Every scenario of a
feature file starts the real `polypiler` once (see "Acceptance scenarios" below), and every test of a
command-line behaviour does too. A test
that only needs the generated file translates with `Toolchain.Translate`, which calls
`Program.Run` — what the executable's `Main` calls — in process; `InProcessTranslationTests` holds it
to the executable's exit code, text and files for every kind of command line the tests use. Generated
JavaScript runs in a `NodeWorker`: one long-lived `node` per test thread that loads a module afresh
for each request. A crash, a hang past 60 seconds or an answer outside its protocol fails that one
test and replaces the worker. A script that declares a global object, and a test about `node`
itself, still gets a `node` of its own.

The unit tests of the JVM backend and frontend share JVMs in the same way (#3450). `JvmWorker`
(`tests/shared/Backends`) is a `java -Xverify:all` that compiles each harness with the `javac` of its
own JDK and runs it in a class loader of its own, one at a time; properties, locale, time zone and
standard streams are those of the start again after it. There are as many workers as tests that need
one at the same time. A harness that ends the JVM, writes past `System.out` or runs longer than five
minutes fails alone. A worker starts from its class, compiled once per test process by the `javac`
beside its `java`, not from its source, which would compile it on every start (#3692). A test about
exit codes or the start of a jar uses `JvmTestRunner.RunJar`, which starts a `java` of its own. The
unit tests take the JDK 21 a runner image names; the scenarios of `Polypiler.Tests.Acceptance/Formats/Jvm`
go through `JvmTools`, whose workers, for the harness and for `javap`, are of the pinned JDK on the path.

The Kotlin differential tests run each batch of calls through `KotlinDriver` in workers of the pinned
JDK started with the options a `java` of their own had, `-XX:-UsePerfData -Xss64m`, and without
compiling: the worker loads the driver from the shared jar in a class loader of its own (#3692). A
worker of other options is never taken for them, nor theirs for a harness.

`KotlinDriver` compiles with a warm `kotlinc` (#3799): `WarmKotlinc` keeps one worker per set of compiler
options, in which the compilations run one after the other, each with a new `K2JVMCompiler`, in a folder
that is emptied between them. `KotlinDifferentialTests`, `KotlinFrontendDifferentialTests`,
`KotlinOptionalReferenceTests`, `KotlinCorpusTests`, `KotlinSharedBuildTests` and `KotlinDriverTests` use it.
Where the worker does not start or ends while it compiles, the command-line compiler compiles and the
progress output of the test names the reason. `WarmKotlincTests` holds its jars, messages and exit codes to
those of the command line. The tests of the Kotlin runner and its toolchain (`KotlinRunnerTests`,
`infra-runner-kotlin.feature`) and the scenarios of `infra-ci-jvm.feature` start a `kotlinc` of their own, as the
process is what they test.

VBScript runs under `cscript.exe` on Windows and Wine's cscript elsewhere, always through
`CScriptHost`. Wine keeps the user locale in its prefix and takes it from the process that starts it,
so each run names its locale (en-US unless the test asks for another) and every locale has a prefix
of its own, `polypiler-wine/<locale>` under the temporary folder, made once by `wineboot` behind a
lock file. Wine's debugger is switched off (`WINEDLLOVERRIDES=winedbg.exe=d`), so a crash ends the
run at once; a run Wine crashed is run once more. A run that does not end within 30 seconds is stopped
and reported as a timeout.

Measured on a laptop with 16 logical processors that was busy with other work at the same time
(load average about 30), Release, `--no-build`:

| Project | Before | After |
|---|---|---|
| `Polypiler.Tests` | 8,265 tests, one at a time, 203 s | 8,706 cases, 67 to 75 s |
| `Polypiler.Tests.Acceptance` | 955 tests, 385 s | 2,319 cases, 134 to 137 s |

The same checks run as before; the cases are more because loops became cases.

Since the scenarios run from their feature files and start the executable once each, the
acceptance project runs 2,115 cases in 116 to 119 s, where the same machine took 152 s for the
2,319 cases before, under a load average of 23 to 37 both times. The cases are fewer because a
scenario that holds for every profile is one test again, which checks its profiles side by side.

### Acceptance scenarios

Every `.feature` file under `tests/features/` is compiled into `Polypiler.Tests.Acceptance` by
[Reqnroll](https://reqnroll.net) (`Reqnroll.NUnit`): one NUnit test per scenario and per example row
of a scenario outline, named after the scenario. Nothing else has to be wired. `reqnroll.json` makes
a step without a binding an error, so an unimplemented criterion can never count as passed, and a
file that is not Gherkin fails the build.

- **Where a feature file goes:** `tests/features/<area>/<issue id in lower case>.feature`, where
  `<area>` is a folder of the backlog's table "Areas, ID prefixes and anchor issues" and the ID
  starts with one of the area's prefixes — `tests/features/infra/infra-bdd.feature` for `INFRA-BDD`.
  The files of the prototype, written before the rule, keep their names (`BindingCheck.LegacyPaths`,
  a list that only shrinks). Inputs of a checker that must not run as scenarios go to
  `tests/fixtures/<area>/`.
- **Tags:** a feature or scenario tagged `@Slow`, `@EndToEnd`, `@OsIntegration`, `@ExternalInterop`,
  `@PolyglotInterop` or `@Performance` gets the NUnit category of the same name; everything in the
  project is also `Acceptance`. An untagged scenario is in the fast tier.
- **The shared steps** (`Polypiler.Tests.Acceptance/Steps/`): `When I run "<command line>"` — the
  first word `polypiler` is dropped and the rest goes to `polypiler`; a first word `polypiler-tooling`
  is dropped too, and that line, like one whose first word is a verb of `polypiler-tooling`
  (`toolchains`, `spec`, `corpus`, `licenses`, `integrity`, `rebuild`, `sbom`, `report`, `ci`), starts the
  `polypiler-tooling` executable in the workspace, with the workspace first on `PATH` — its verbs
  read the working directory and `PATH`; text in single quotes is one argument. Then
  `the exit code is <n>`, `stdout contains "<text>"`, `stderr contains "<text>"`,
  `stdout is "<text>"`, `stdout does not contain "<text>"`, `stderr is empty`, and
  `Given the file "<path>" with content "<text>"` (with `\n`, `\t`, `\\` and `\"`),
  `the file "<path>" exists`, `does not exist`, `contains "<text>"`. Steps of one issue go to
  `Polypiler.Tests.Acceptance/<Area>/`, scoped to their feature with `[Scope(Feature = "…")]`.
- **One executable per scenario:** the first `polypiler` command line of a scenario, or of the first
  example row of an outline, starts the real executable; every other runs in process through
  `Program.Run`, which `InProcessTranslationTests` holds to the executable byte for byte. A scenario
  that holds "for every profile" runs its first profile on its own thread and the others side by side
  (`Sweep`).
- **Every scenario has a workspace:** `polypiler-scenario-<random>` under the temporary folder,
  created before the scenario and deleted after it; relative paths of the steps resolve against it.
  A process the scenario started may hold a file or the folder for a moment after it answered, which
  stops Windows from deleting it: the deletion is tried again for up to 10 seconds. A workspace still
  held then is reported by its path and stays; it fails neither the scenario nor the run. A workspace
  nobody tried to delete still fails the run.
  The current directory is never changed, so the scenarios run in parallel like every other test.
  An `IScenarioObserver` registered in the Reqnroll container is told about every scenario —
  feature, scenario, passed or not, the command lines and their results — before the workspace goes.
- **A child process starts through `ChildProcess`** (`Polypiler.Tests.Acceptance/Support/`), never
  `Process.Start` and `ReadToEnd`: reading stdout to its end before stderr stalls when the child fills
  the stderr pipe first (#3548). `ChildProcess.Run` drains both streams at once, gives the child an
  empty standard input unless the test passes one, kills the whole tree at the limit (10 minutes
  unless the test names one) and fails the test with the time to the first output byte, each stream's
  state and its last characters. `ChildProcess.Start` returns the timed-out run instead of failing.
- **Every scenario leaves an evidence bundle** (PRD §6.6): `artifacts/evidence/<feature-slug>/<scenario-slug>/`
  with `evidence.json` ([`spec/schemas/evidence.schema.json`](spec/schemas/evidence.schema.json)) and
  byte-for-byte copies of what was attached, written after the last step whether the scenario passed
  or failed. A step class takes the scenario's `EvidenceCollector` in its constructor and adds what
  only it knows — sources, generated files, the manifest, tool versions, processes, the comparison
  and its policy, opt diagnostics; the hook adds the runtime's and Polypiler's versions, the values
  of an example row and every command line. A slug is the lower-case title with each run of
  characters outside `a-z0-9` as one `-`, at most 80 characters, `scenario` when nothing is left; an
  example row appends `-<n>`, a second scenario with the same slug `-2`. `EvidenceValidator` then
  checks the bundle and its `PLY0060` fails the scenario: every scenario needs tool versions and the
  CI link, one tagged `@translation` also a source, a generated file, the manifest, a process and the
  comparison (and must not pass with a failed vector), one tagged `@optimization` its opt diagnostics.
- **The static check** (`FeatureBindingTests` in `Polypiler.Tests`, `SupportTests` in the acceptance
  project) reads every feature file with the Gherkin parser and reports `PLY0074` for a step with no
  binding or more than one, a feature without a scenario and a path that breaks the rule. The
  scenario `Every scenario in tests/features is a generated NUnit test` holds the count of scenarios
  and example rows to the count of generated test cases.

### Generated C# is compiled for the framework it names

The C# backend writes for a target profile, from .NET Framework 2.0 with C# 2 to .NET 10 with C# 14.
The tests build every generated file twice: for the running runtime, to call it, and in the profile's
language version against the **reference assemblies of the profile's framework**, with warnings as
errors. Those come from NuGet packages that `Polypiler.Tests/Prototype/Support/ReferenceAssemblies.props`
downloads without referencing them (`Microsoft.NETFramework.ReferenceAssemblies.net20`/`net35`/`net46`/`net48`,
`NETStandard.Library`, `NETStandard.Library.Ref`, `Microsoft.NETCore.App.Ref`; all MIT, test-only), so
`dotnet restore` needs them once. A profile whose package is missing fails its tests with the name of
the package; it is never compiled against the running runtime instead. A new profile is a new line in
that file and in `CSharpProfile`.

### The two tiers

A test belongs to the **fast tier** unless it says otherwise. That direction is deliberate: marking
every fast test would mean tagging thousands of them and remembering to tag each new one, and the
one somebody forgets silently drops out of the fast tier without anybody noticing. Opting out is a
decision somebody makes once, in the open.

A test opts out by carrying one of these categories:

| Category | For |
|---|---|
| `Slow` | Quick in kind, expensive in practice — a large fixture, a long deadline, a wall-clock wait. The general escape hatch. |
| `EndToEnd` | Drives the built artifact, a mount, or a real external tool end to end. |
| `OsIntegration` | Needs something of the host: a driver, a service, elevated rights, a display. |
| `ExternalInterop` | Checks our output against a third-party tool (7-Zip, zstd, flac …). |
| `PolyglotInterop` | Round-trips through another language ecosystem. |
| `Performance` | Asserts on wall-clock or throughput. Advisory: a shared runner must never turn a timing assertion into a red pull request. |

**Opting out defers a test, it never skips one.** Everything runs on the pull request. The tiers
decide *when*, not *whether*.

`Sweep` is not a tier but a place: a `Slow` test that also carries it reads nothing that differs per
runner and costs minutes per OS, like the full target sweep of the backends (every fixture in every
profile, module format and float mode, compared with its golden output and parsed back). `ci.yml`
runs the category once, in the job `target-sweep` on Linux and without the coverage collector, and
leaves it out of the layer jobs and the coverage gate, which run a representative slice of it
instead (`GoldenOutputs.Slice`: every fixture in one variant, every variant at least once). A test
gets `Sweep` only when such a slice stands for it everywhere else.

`Exhaustive` is the same kind of place for the coverage gate alone: a `Slow` test that sends up to
millions of inputs through the same code paths, such as the equivalence check of the recognition
fixtures. The layer jobs run it on every OS; the coverage gate leaves it out, because the collector
makes it the larger part of the gate's time and the first inputs already reach every line it
reaches. Leaving a category out of the coverage gate must not lower the coverage by more than 0.2
points.

`Prototype` marks the fixtures of `Polypiler.Tests.Acceptance/Prototype`, the end-to-end suites of the
prototype. It changes no tier: `layer-core` runs them on each OS as a part of their own, beside the
unit tests and the other acceptance tests, because the three on one runner would compete for its
cores. A new fixture in that folder carries the category too; one that does not still runs, in the
other acceptance part.

**Write `TestCategory!=`, never `Category!=`.** They select the same tests and report the same
results, and only one of them actually skips anything: with `Category!=` the adapter filters the
REPORTING and still executes the excluded fixtures. Measured on a 5,489-test suite, same assembly,
same attributes:

```
--filter "Category!=Slow"        5155 selected, 5143 passed, 12 skipped   5m17s
--filter "TestCategory!=Slow"    5155 selected, 5143 passed, 12 skipped     52s
```

Six times the cost for an identical answer. A fast tier written with `Category!=` looks correct in
every way except the clock, which is the one thing it exists for.

**A `FullyQualifiedName` filter selects what it names here, but only because of the run settings.**
NUnit3TestAdapter runs a filter made of `FullyQualifiedName` or `Name` clauses alone as a list of test
ids, and when that list is longer than its `AssemblySelectLimit` (2000 by default) it empties the
filter: it **executes the whole assembly and discards the results of the tests the filter excluded**.
The adapter says so only in its own log (`Setting filter to empty due to number of testcases`). On this
repository `FullyQualifiedName~Polypiler.Tests.Tooling.` (4,473 tests) ran every tier of the whole
assembly, Slow, Sweep and the JVM workers included, and looked like a test host that never exits
(#3811). A filter with a `TestCategory` clause takes another path and is not affected at any size.

`tests/polypiler.runsettings` raises the limit to a million, and `Directory.Build.props` points every
test project at it (`RunSettingsFilePath`), so `dotnet test` on a project or on the solution selects
exactly. Running a built `Polypiler.Tests.dll` directly, or from another repository, needs
`--settings tests/polypiler.runsettings` or `-- NUnit.AssemblySelectLimit=1000000`; without it, give a
hand-written filter a `TestCategory` clause. The two scenarios of `infra-ci-core.feature` on the
`select-limit` fixture check both sides: 2,001 tests selected by namespace run alone with the settings,
and the test beside them runs too without.

Two rules that make the difference real:

- **A test in the fast tier finishes in well under a second.** If it does not, either make it so or
  tag it `Slow`. A fast tier that creeps up to twenty minutes stops being read, and then people
  open pull requests to find out whether their code compiles — which runs the expensive tier ten
  times per change instead of once.
- **Measure over a window long enough to mean something.** A test that divides CPU time by
  wall-clock, counts allocations per operation, or reads any other rate needs a sustained sample.
  Over 90 ms the reading is thread start-up and tiered JIT, not the thing being measured; that is
  how a four-core runner once reported 6.2 cores busy. Run such a test to a *duration*, not to a
  fixed iteration count, so the window holds on a fast machine and a slow one alike — and tag it
  `Slow`, because now it is.

### Property-based tests

A test that checks many generated inputs states a **property** with `Property.ForAll`
(`tests/shared/Properties/`, compiled into both test projects). The seed has no default, so a
property without one does not compile; the inputs come from the seed alone, through the
platform-independent generators of `Polypiler.Core.Verification.Generators` (SplitMix64, never
`System.Random`, the clock or the culture):

```csharp
Property.ForAll(7, 1000, seed => BitPatterns.Sequence(8, seed), Shrink.Integer, x => x < 100);
```

`BitPatterns.Sequence(width, seed)` starts with the edge values of a width (0, 1, the largest and
smallest signed value, all ones and one below) before the random patterns; `FloatPatterns` does the
same for binary32 and binary64 (both zeros, the subnormal limits, 1, the largest finite value, both
infinities, a quiet and a signalling NaN); `Buffers` draws byte buffers and strided shapes. An
FsCheck `Arbitrary<T>` works too: `Property.ForAll(7, 1000, ArbMap.Default.ArbFor<int>(), predicate)`
samples it from the same seed and shrinks with its own shrinker.

The first failing input — a predicate that throws counts as failing — is shrunk greedily to a
minimal one, at most 1000 steps, and the test fails with

```
PLY0071: property 'LessThan100' falsified after 3 inputs (seed 7): 0x64 (original 0x7F, 5 shrink steps); replay with POLYPILER_PROPERTY_SEED=7
```

The same facts go to `artifacts/properties/<test>.json` (`test`, `seed`, `index`, `original`,
`shrunk`, `shrinkSteps`, and `exception` when the predicate threw). To replay a failure, or to explore
other inputs, set `POLYPILER_PROPERTY_SEED` to a decimal or `0x` hexadecimal number: it replaces
every declared seed, and the message says so.

### Fuzz targets

Code that reads untrusted input — a parser, a decoder, a command line — registers a **fuzz target**:
a public class with a parameterless constructor that implements `IFuzzTarget`
(`Polypiler.Core.Verification.Fuzzing`). It returns for every input it accepts or cleanly refuses;
diagnostics are values, so an exception escaping `Execute` is a crash. A differential target throws
`FuzzMismatchException` when its two sides disagree. Never catch exceptions inside a target to keep
it quiet.

```csharp
public sealed class CliArgsFuzzTarget : IFuzzTarget {
  public string Id => "cli-args";
  public void Execute(ReadOnlySpan<byte> input) => Program.Run(Arguments(input), TextWriter.Null, TextWriter.Null);
}
```

Its seed corpus is `tests/fixtures/fuzz/<id>/corpus/*.bin`, with an empty `regressions/` beside it.
Run it with

```
dotnet run --project Polypiler.Tooling -- fuzz run --target cli-args --assembly <path of the assembly that declares it>
```

`--seed` (default 1) and `--iterations` (default 10 000) fix the run: the same seed, iterations and
corpus give the same inputs and the same findings on every platform. The target runs in a
supervised `fuzz worker` process; an input runs out of budget after 1 s or 64 MiB allocated and is
then a `Hang` or an `Allocation`, and a worker that dies is a `Crash` named after its exit code. Each
distinct finding is reported once as `PLY0070`, minimized to a 1-minimal input and recorded as
`artifacts/fuzz/<id>/<sha256-prefix>.bin` and `.json`. `fuzz minimize --target <id> --input <file>`
does the same for one input. The nightly engine, `--engine afl --duration <seconds>`, instruments
the target's assembly with SharpFuzz and runs AFL++ (`aflplusplus` in `tooling/toolchains.lock`);
without it the run stops with `PLY0021`.

Once the bug is fixed, **promote the finding**: copy its `.bin` into
`tests/fixtures/fuzz/<id>/regressions/`. `FuzzRegressionTests` (fast tier) and `fuzz replay` run
every regression input against its target and fail on any finding. A regression file is never
deleted to get a green run.

### Benchmarks

A benchmark is one file, `tests/benchmarks/<id>.bench.yaml`; `polypiler-tooling bench run --id <id>`
(or `--all`) measures it in the sandbox and writes `artifacts/bench/<id>/<variant>.json` and
`artifacts/bench/summary.md`, and `bench compare --baseline <dir> --current <dir>` sets two result sets
side by side. Results are recorded, not judged: a metric fails (`PLY0073`) only under a budget that an
ADR wrote into `tooling/bench/budgets.yaml`, and only against a baseline from the same environment
(`PLY0072` otherwise). Never commit a budget with numbers of your own, never drop the slowest sample,
and never assert on real elapsed time in a unit test: the harness's tests script the runner. The
format, the metrics and how to add an in-process benchmark to `Polypiler.Benchmarks` are in
[docs/benchmarks/README.md](docs/benchmarks/README.md).

### Generated parsers

A parser generated from a grammar (`*.pgram`, [grammars](docs/architecture/GRAMMARS.md)) is produced
when its project compiles, by the source generator `Polypiler.Core.Syntax.Generator`; it is not
committed. Change the grammar and build: a grammar error is the build error `PLYG001` at the
grammar's line. The generated source is under `obj/<configuration>/<tfm>/generated/` for reading and
debugging. A new grammar is listed as `AdditionalFiles` of its project, beside a reference to the
generator as an analyzer (the build step in [grammars](docs/architecture/GRAMMARS.md#the-build-step)).

```bash
dotnet run --project Polypiler.Tooling -c Release -- grammar generate <path/to/grammar.pgram>   # the same text, written beside a grammar no project builds
```

### Unpaired surrogates in test arguments

An attribute stores its strings as UTF-8, which cannot hold an unpaired surrogate: `[TestCase("\uD83D")]`
runs with U+FFFD. A `const` does not help, since the attribute copies its value. Pass such text through
`[TestCaseSource]` of a static field or property, or build it inside the snippet from a valid pair
(`s.substring(0, 1)`), as `KotlinRegexTemplatesTests` does. `AttributeTextTests` reports the file and line
of every attribute argument that breaks this.

## Commit conventions

- One concern per commit, with a descriptive body.
- Subject lines start with a prefix — `+` added · `-` removed · `*` changed · `#` bug fixed ·
  `!` critical todo. Never begin with "fix"/"changed"/"modified".
- Write everything as if authored by hand: no AI attribution anywhere.

### The support matrix

What the README says about support is generated between its `<!-- …:start -->` and `<!-- …:end -->`
marks, and a pull request does not edit it: the status (from `docs/capabilities.json` and the
summaries of `docs/corpus`), the two tables of the matrix, and the output of the quick start, which
`polypiler` translates from `tests/fixtures/prototype/Adler32.cs`. What a language or format supports
stands in its own file, `docs/support/<id>.md`:

- The metadata between the `---` lines gives its row: `name`, `table` (`languages` or `formats`),
  `order`, `dialect`, `reads` and `writes` (`full`, `partial` or `planned`), and the names
  `translate --from` and `--to` take for it (`sources`, `targets`; `visualbasic:vbnet/` takes only the
  profiles with that prefix).
- The notes below break the line at every clause, so that two changes to one language merge.

A language or profile `polypiler` registers and no file names, and a name it does not register, fail
`SupportMatrixTests`; `polypiler-tooling report support-matrix --check` says the same. The refresh on
`main` writes the README after a landing.

Until then the README may claim less than its sources, never more: a state, a count or a mark above
them is `PLY0061` from `--check`, and fails `ReadmeStatusTests`. A pull request that lowers one of them
therefore runs `polypiler-tooling report support-matrix` and commits the README with it. The commands
of the README's quick start run as printed in `infra-docs-readme.feature`.

## Code style

- K&R braces (opening brace on the same line, `} else` and `} catch` on the closing brace's
  line), 2-space indent (C#), file-scoped namespaces, `_camelCase` private fields, `this.`
  qualification, XML docs on public members, LF endings.
- A raw string keeps the line ends of its source file, so `.gitattributes` checks every `*.cs` out with LF,
  on Windows too, and `HelperLineEndTests` fails when a text of a backend has CRLF line ends. A clone
  from before that rule keeps its CRLF until its files are checked out anew; a fresh clone is the simplest way.
- `Nullable` and `ImplicitUsings` are enabled centrally in `Directory.Build.props`.

## Diagnostic codes

Every `PLY####` code is registered once in [`spec/diagnostics.yaml`](spec/diagnostics.yaml), inside
its area's block ([ADR 0003](docs/adr/0003-diagnostics-and-exit-codes.md)). A change that emits a new
code registers it and declares it next to the code that emits it, as a `[Diagnostic] static readonly
DiagnosticDescriptor` with the same severity, exit code and rule; a code allocated for later is
registered `reserved: true`. `RegistryMatchesCodeTests` fails when the two disagree, and
`polypiler-tooling diagnostics validate` checks the registry by itself (`PLY0045` per problem).

## Spec documents

Every document under `spec/<family>/` starts with the metadata block of PRD §4.1 and carries its family
body under `spec:`. [`spec/README.md`](spec/README.md) lists the keys and their rules and shows how to
add a document or a family; `polypiler-tooling spec validate [--family <folder>]` checks them
(`PLY0040`–`PLY0047`).

The object-model features of PRD §30.1 are data in `spec/objects/features.yaml`, read by
`FeatureRegistry.Load` (`PLY0700`). Code names a feature only through the constants of
`Polypiler.Core.Types/Features/FeatureNames.g.cs`. After you edit the YAML, regenerate that file with
`polypiler-tooling spec feature-names`. CI runs the same verb with `--check` and fails on any
difference. A frontend that meets a construct whose contract is missing reports it with
`FeatureDiagnostics.NeedsContract` (`PLY0703`, or `PLY0701` for a misspelt name). It never writes its
own message.

## GUI screenshots

GUI applications treat screenshots as generated product documentation. The README/docs should show
**all primary dialogs and top-level windows that represent distinct workflows**, not just whatever
window appears at startup. Typical candidates are the main window, settings/preferences,
import/open/add flows, editors/configuration dialogs, export/save/publish flows, previews/results,
reports, and substantial wizards. Do not multiply screenshots for trivial confirmation boxes or
visually identical variants.

One of them is the hero shot and goes directly under the README's pitch, with no heading — it is the
image that decides whether a reader keeps reading. The rest are the tour, under `## 🖼️ Screenshots`.
A repo that sets `repo-readme-gui: true` on the shared workflow has both checked.

Each documented surface needs an application-owned demo scenario. Prefer a hidden/documentation-only
startup option such as `--screenshot-demo=<scenario>:<output>` or an equivalent internal entry point
that opens the real UI in a deterministic state and writes the image without operator interaction.
The exact mechanism is project-specific; these properties are not:

- Build the scenario from the application's real domain models, presenters/view-models and controls.
  Do not draw fake table rows over the UI, stitch screenshots, or maintain a parallel mock screen.
- Populate enough plausible data to make the screenshot useful: multiple representative items,
  meaningful names and values, different statuses, optional fields, edits/warnings where relevant,
  and edge cases worth seeing. An empty dialog is technically reproducible and practically useless.
- Keep it deterministic and private: fixed values/seeds/timestamps, no personal data, no live network
  or cloud dependency, and no dependency on locally installed third-party tools when equivalent
  in-memory/pre-parsed data can drive the same production UI.
- Make scenarios independently addressable so CI can capture each primary dialog/window directly.
  Adding a new primary surface means adding its scenario and screenshot in the same change.
- Store generated images under a descriptive path such as `screenshots/` or `docs/screenshots/`, use
  descriptive kebab-case filenames, reference them from README/docs with useful alt text, and keep
  the surrounding text authoritative — screenshots complement documentation rather than replacing it.

`generate.yml` should regenerate every committed screenshot on a working-branch push and commit the
changed files through `Hawkynt/RepositoryTemplate/commit-generated-file@v1`. The generation job should
also sanity-check that each expected image exists and is a plausible image before committing it.

## Continuous integration

Workflows live in `.github/workflows/`:

| Workflow | Trigger | Purpose |
|---|---|---|
| `smoke.yml` | push to a working branch | The push tier: the fast tier on one OS, and in the same run the jobs of `ci.yml` the branch's changes select ("The three tiers"). |
| `generate.yml` | push to a working branch | Refreshes derived files (screenshots, references) and commits them onto the branch. |
| `ci.yml` | the merge train on `merge-train`; `release.yml`; `smoke.yml` with `tier: push` | The full battery without inputs: every OS, every category, coverage; the tests run in its layer jobs, the category `Sweep` once in `target-sweep`. |
| `_build.yml` | called by release/nightly | Shared build/pack step so both paths produce identical artifacts. |
| `nightly.yml` | automatically after green CI on `main` | Dated `nightly-YYYYMMDD` prerelease, GFS-pruned. |
| `release.yml` | manual dispatch | Cuts a dated `vYYYYMMDD` release; publishes NuGet packages when configured. |
| `claim.yml` | issue comment `/claim` or `/unclaim` | Lets contributors listed in the `CLAIMERS` variable claim and release issues without write access (see [`ISSUES.md`](ISSUES.md)). |

### Fast on push, comprehensive on the pull request

```
your machine              ->  test focus --run                     the tests of what the branch changed
push to a working branch  ->  smoke.yml (+ ci.yml, tier: push)     the fast tier, the selected layers, focused core
merge-train batch         ->  ci.yml                               the full battery: every OS, every category
push to main              ->  nothing                              the batch was already green
```

Both branch-push workflows call shared reusable workflows, so a repo declares intent rather than
copying a matrix:

```yaml
# .github/workflows/smoke.yml
jobs:
  smoke:
    uses: Hawkynt/RepositoryTemplate/.github/workflows/dotnet-smoke.yml@v1
    with:
      solution: Polypiler.slnx
```

Three properties of this split are not negotiable:

- **Every job declares `timeout-minutes`.** Without one a job inherits GitHub's six-hour default, so
  anything wedged — a hung mount, a deadlocked pump, a UI waiting on a window that never opens —
  holds a runner for six hours and queues every other job behind it. Size it at roughly twice the
  observed successful run. The shared workflows take `timeout-minutes` and
  `coverage-timeout-minutes` inputs and default to 60 and 120.
- **Coverage is a reporting metric, not a gate.** Instrumentation costs several times the test run.
  Once it exceeds what a pull request can wait for, set `coverage: false` on the shared workflow and
  measure on a schedule instead, in a workflow that is *not* `cancel-in-progress` so it can actually
  finish. Coverage that never completes before the next push supersedes it reports nothing while
  blocking everything — that is not a stricter gate, it is an unread one.
- **Every category has somewhere it runs.** A category excluded from the main filter needs its own
  step, or its tests execute nowhere. This is easy to get wrong by omission and invisible when you
  do: one repo excluded `ExternalInterop` from the core filter and never added the step, so 17 files
  and ~167 cases — the ones checking our output against real 7-Zip, zstd and flac — never ran on any
  runner. After changing a filter, list the categories and confirm each appears in some step.

Versions come from files, not git tags: the shared `stamp-version` action stamps each manifest with
its own folder's commit count, so sibling packages version independently, while the repo-level marker
is simply the date (`vYYYYMMDD` / `nightly-YYYYMMDD`). The versioning, changelog and prune scripts
live in `Hawkynt/RepositoryTemplate` and reach this repo through composite actions — there is no
`scripts/` directory here to keep in sync.

To validate workflow edits, [`actionlint`](https://github.com/rhysd/actionlint) is the recommended
linter:

```bash
actionlint .github/workflows/*.yml
```

### The layers of ci.yml

The tests of a pull request run in **layer jobs**, one per file of `tooling/ci/layers/`
(format: `spec/schemas/ci-layer.schema.json`): the toolchains of `tooling/toolchains.lock` the layer
installs, the runners it uses, the changed paths that select it, whether the train runs it always and
when the push tier runs it (`push`, see "The three tiers"). The job
`layer-<name>` runs the layer. `layer-core` builds with `-warnaserror`, checks
`dotnet format --verify-no-changes` (the fixtures under `tests/fixtures` excepted, whose exact text
the tests read), runs every test that belongs to no other layer
(`--filter "TestCategory!~Layer.|TestCategory=Layer.core"`) and the `IrVerifier` category, and runs
`polypiler-tooling spec validate` and `ci audit`. The `ci` job keeps the build, the README checks and
the coverage report of the shared workflow, without running the tests a second time.
`layer-jvm` installs the pinned JDK (Temurin) and `kotlinc`, and runs `TestCategory=Layer.jvm`: Java
compiled with `javac -Xlint:all -Werror`, Kotlin with `kotlinc -Werror -include-runtime`, both run
on the pinned JDK's `java` and their outputs compared byte for byte (`Infra/Ci/JvmCommands.cs`).
Locally, a toolchain under your home or `/tmp` is hidden by the bubblewrap sandbox except for its
`bin` folder; install `kotlinc` elsewhere for these tests.

`layer-pyperl` installs `python` and `perl` at their pinned versions with their setup actions (never
the runner image's interpreters, and no package from PyPI or CPAN), probes them and runs
`--filter "TestCategory=Layer.pyperl"`. Its tests start the interpreters through the cross-language
runner with the command lines of `Polypiler.Tests.Acceptance/Infra/Ci/PythonCommands.cs` and
`PerlCommands.cs`: `python -I -B`, `unittest discover -s . -p <file>` (because `-I` keeps the working
directory off `sys.path`), `perl -c`, `perl -I.` and `prove -I.`.
`python-interop-windows` runs `PythonInteropTests` of that layer on windows-latest under the same
pinned CPython (#2182): the native calls of translated Python against msvcrt, an ANSI string in the
system code page, `WinDLL` and `get_last_error`; Perl and py65 are not installed there.

`layer-js` also runs BitPerm's own 51 tests on the pinned page before its build (#266):
`node tooling/bitperm/run-tests.mjs` fails the job when a test fails, when the page defines another
number of tests, or when the audit `tests/fixtures/bitperm-audit/audit.json` no longer names the tests it
ran ([test audit](docs/bitperm/test-audit.md)).

`layer-corpus` is the full cross-corpus layer (#30), run on every batch of the train and on a push whose
changes match its `paths`: it imports the pinned corpus
(the only step that reaches the network), `corpus verify`, `licenses scan --mode corpus` and
`integrity check`, then runs `--filter "TestCategory=Layer.corpus"` - one test per entry of
`tooling/corpus/matrix.yaml` (format: `spec/schemas/corpus-matrix.schema.json`): the fixture's own
vectors through its source harness in the sandbox on the pinned runtime
(`tests/fixtures/infra/ci/corpus/run-cipher-vectors.mjs` for a Cipher file, which loads Cipher's own
framework from the corpus checkout), then each registered pair translated twice, its manifest held to
`verified`, the two outputs compared with `rebuild compare` and the output scanned as a distribution -
and last `report capabilities --check`. An e2e issue that registers a pair appends it to the matrix.
`ci audit` checks the matrix against `tooling/corpus/corpus.yaml` and the lock (`PLY0026`), and the rule
that every fixture runs in at least two languages: a notice on standard error while no pair exists,
`PLY0076` from the first pair on.

- **Every test of `Polypiler.Tests.Acceptance` names its layer**: `[Layer("core")]` on its class, or
  the tag `@Layer.core` on its feature file, exactly one.
- **`tooling/ci/categories.yaml` names the step of every category the fast tier leaves out.**
  `polypiler-tooling ci audit` evaluates the `--filter` of that step's `dotnet test` and fails with
  `PLY0076` when it does not select the category, and when a category has no test unless it is
  `pending` on the issue that brings its first one. It also holds layer files, jobs and the lock to
  each other (`PLY0075`) and checks the numbering of the decision records under `docs/adr/`. It reads
  the categories of the tests from the Release builds of the test projects, so build first:

```bash
dotnet build Polypiler.slnx -c Release
polypiler-tooling ci audit                              # one line per layer, then "<n> categories, <m> problems"
polypiler-tooling ci matrix --changed changed.txt       # the layers a list of changed paths selects, as JSON
polypiler-tooling ci matrix --changed changed.txt --tier push   # the layers the push tier runs for them
polypiler-tooling ci explain --changed changed.txt      # a Markdown table: the layers of each path in either tier
polypiler-tooling ci env --layer core                   # <key>=<version> per toolchain, for $GITHUB_OUTPUT
polypiler-tooling ci coverage --reports coverage --shards 6   # merge the shards' coverlet JSON reports, gate at 95 %
```

The **coverage gate** runs the unit tests under the collector as shards side by side, one job each
(`coverage-shard`), split by the top-level namespace of `Polypiler.Tests`. A named shard runs the
namespaces of its `namespaces`. The shard `rest` runs every namespace that `SHARDED` does not name, so
a new namespace lands there by itself. The job `coverage gate` merges the shards' coverlet JSON
reports with `ci coverage` and fails below 95 % of the lines or of the branches. A line counts as
covered when any shard ran it, and a branch when any shard took it. The job also fails when a shard
did not succeed or did not report. To move a namespace into a shard of its own, add it to the
shard's `namespaces` and to `SHARDED`. To split a namespace that grew too long, give a nested one
(`Backends.Cpp`) a shard and name it in `without` of the parent's shard. `CoverageShardTests` checks
that every unit test runs in exactly one shard.

`layer-core` runs the unit tests on each OS as two halves as well: `unit-backends` runs `Backends` and
`Recognize`, `unit` every other namespace. `CoreUnitPartTests` checks that the halves cover every test.

### When the package-README check fails

The check regenerates each package's README and `REFERENCE.md` from the built assembly plus its XML
docs, and compares. Two things about it are worth knowing before you try to debug one locally.

**The generated output depends on the SDK.** CI installs a preview SDK (`dotnet-quality: preview`),
which emits XML documentation for C# `extension(T)` members; a stable SDK does not. So a reference
regenerated on a stable SDK loses those summaries, and one regenerated on CI gains them — the same
source, the same command, two different correct answers. A check that passes locally can fail on CI
for that reason alone, and a stale reference can ship because the author's SDK could not see the
difference.

**Take CI's output, do not rebuild.** The action uploads the regenerated files as a
`package-readmes` artifact whenever the check fails, precisely so a red build is a download rather
than a debugging session:

```bash
gh api "repos/OWNER/REPO/actions/runs/<run-id>/artifacts" \
  --jq '.artifacts[] | select(.name=="package-readmes") | .id'
gh api "repos/OWNER/REPO/actions/artifacts/<id>/zip" > readmes.zip
```

Diff before committing, and diff with `--strip-trailing-cr`. The check may run on a Windows runner,
where the generator writes CRLF; against LF files in git that shows every line as changed and hides
whether anything real moved.

### When the repo-README check fails

Nothing above applies. This one reads one file and generates nothing, so there is no artifact to
fetch, no SDK to match and no line endings to argue with — reproduce it in full with one command:

```bash
curl -sL https://raw.githubusercontent.com/Hawkynt/RepositoryTemplate/v1/scripts/repo-readme.mjs -o /tmp/repo-readme.mjs
node /tmp/repo-readme.mjs --check . --repo OWNER/REPO
```

Every finding names the rule that produced it and the line it sits on, and CI reports them as
annotations on the diff. `--write` fixes the badge block; the rest are prose decisions, which is why
they are left to a person. The rules and the canonical order are in
[`repo-readme/README.md`](https://github.com/Hawkynt/RepositoryTemplate/blob/main/repo-readme/README.md).

## Releases

Stable releases are cut manually by the maintainer:

```bash
gh workflow run release.yml
```

Never cut a release unless explicitly asked.
