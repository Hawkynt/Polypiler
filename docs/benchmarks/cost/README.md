# Cost harness reports

The reports the shipped cost profiles cite under `source.report` (#2201). Each is the artifact of one run of the
workflow [`cost-bench.yml`](../../../.github/workflows/cost-bench.yml), copied here unchanged; the run is the
report's `run`.

| Report | Cost profile | Runner | Runtime |
| --- | --- | --- | --- |
| [`csharp-net10.0.json`](csharp-net10.0.json) | [`csharp/net10.0`](../../../spec/targets/csharp/net10.0/cost.yaml) | `ubuntu-latest` | `dotnet-sdk` and its .NET 10 runtime |
| [`csharp-net2.0.json`](csharp-net2.0.json) | [`csharp/net2.0`](../../../spec/targets/csharp/net2.0/cost.yaml) | `windows-latest` | `netfx`, standing in for CLR 2.0 |
| [`javascript-es5.json`](javascript-es5.json) | [`javascript/es5`](../../../spec/targets/javascript/es5/cost.yaml) | `ubuntu-latest` | `node` (V8) |
| [`javascript-es2022.json`](javascript-es2022.json) | [`javascript/es2022`](../../../spec/targets/javascript/es2022/cost.yaml) | `ubuntu-latest` | `node` (V8) |

A report holds, per launch, the median time per operation of the empty loop and of every form, and per form its
size, allocations and `spread`: the range of the launch ratios over their median, record only (ADR 0006). To
measure again, run `cost-bench.yml`, replace the report and derive the profile:

```sh
polypiler-tooling cost derive --report docs/benchmarks/cost/<language>-<profile>.json --profile <language>/<profile> --out spec/targets/<language>/<profile>/cost.yaml
```

The rule and the harnesses are described in [`spec/targets/README.md`](../../../spec/targets/README.md#costyaml).
