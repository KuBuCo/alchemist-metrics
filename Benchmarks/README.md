# Alchemist Benchmarks

These are end-to-end benchmarks for Alchemist. The runner targets .NET 10
and uses the SDK selected by `global.json`. It creates a deterministic solution
in a temporary directory, times one invocation of `alchemist`, and writes
JSON and CSV reports.

## Profiles

| Profile | Projects | Methods |
| --- | ---: | ---: |
| `small` | 1 | 100 |
| `medium` | 10 | 1,000 |
| `large` | 100 | 10,000 |

`--framework` chooses the unit test framework and `--mode` chooses the
regeneration mode passed to Alchemist.

## Run

```bash
scripts/RunBenchmarks.sh --profile small
```

The fixture targets `net8.0` by default, matching the historical benchmark
workload. Run the same workload against a .NET 10 project with:

```bash
scripts/RunBenchmarks.sh --profile small --target-framework net10.0
```

For comparisons, use the same Alchemist build, SDK, profile, unit test
framework, and regeneration mode. The reported duration covers the Alchemist
process. Fixture creation and report writing happen outside that measurement.

To select another test framework or regeneration mode, run:

```bash
scripts/RunBenchmarks.sh --profile medium --framework nunit --mode update
```

Results are written under `Benchmarks/Results/{ddMMyyyy}/` with the profile,
fixture target, timestamp, and process ID in the filename. Both formats record
the fixture target, SDK version selected in the fixture directory, runner
runtime, and Alchemist version.

The Alchemist process has a 900-second time limit by default. Change it with
`--timeout-seconds`. A timeout records exit code `124` and sets `timedOut`.
When Alchemist fails, the runner writes the reports and returns a nonzero exit
code. Failed runs report zero throughput. Use `--keep-fixtures` to retain
solutions for diagnosis.

If `alchemist` is not on `PATH`, pass it.

```bash
scripts/RunBenchmarks.sh --alchemist /path/to/alchemist
```

Run `scripts/RunBenchmarks.sh --help` for all options.
