# Development

This document is for contributors. To use the library, see the [README](../README.md).

- [Build and test](#build-and-test)
- [Coverage](#coverage)
- [Native AOT test](#native-aot-test)
- [Generated code](#generated-code)
- [Benchmarks](#benchmarks)
  - [Current results](#current-results)
  - [Historical results](#historical-results)

## Build and test

The .NET 11 SDK is required.

```sh
dotnet build CrossChannel.slnx -c Release -warnaserror
dotnet test --solution CrossChannel.slnx -c Release --no-build
```

`global.json` selects the Microsoft.Testing.Platform runner, so `dotnet test` takes `--solution` or `--project`.

- `XUnitTest` covers delivery, subscription lifetimes, keyed channels, concurrency, dependency injection, and field copying.
- `GeneratorTest` runs the source generator with Roslyn. It checks the diagnostics for invalid declarations, and that the generated code compiles without warnings.

On every push to `main`, CI builds the solution, runs the tests, and publishes and runs `AotTest` on Windows and Linux.

## Coverage

The test projects are executables, so collect the coverage by running them under `dotnet-coverage` after building:

```sh
dotnet tool install --global dotnet-coverage
dotnet-coverage collect -f cobertura -o TestResults/runtime.cobertura.xml dotnet XUnitTest/bin/Release/net11.0/XUnitTest.dll
dotnet-coverage collect -f cobertura -o TestResults/generator.cobertura.xml dotnet GeneratorTest/bin/Release/net11.0/GeneratorTest.dll
```

In the runtime report, read the `CrossChannel` package; in the generator report, the `CrossChannelGenerator` package. Native AOT itself is checked only by [`AotTest`](#native-aot-test).

## Native AOT test

`AotTest` is a smoke test which runs as a Native AOT binary. It exercises the radios, keyed channels, dependency injection (including struct keys and the registration opt-out), synchronous and asynchronous delivery, and field copying. To run it on Windows (with the [Native AOT prerequisites](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/#prerequisites) installed):

```powershell
dotnet publish AotTest/AotTest.csproj -c Release -r win-x64 -warnaserror
./AotTest/bin/Release/net11.0/win-x64/publish/AotTest.exe --require-no-dynamic-code
```

`AotTest` sets `PublishAot` in its project file, so that the setting does not propagate to the `netstandard2.0` source generator project.

Without a native linker, the trimming and the reflection fallback can be checked on CoreCLR instead. This does not replace the Native AOT run:

```powershell
dotnet publish AotTest/AotTest.csproj -c Release -r win-x64 -p:PublishAot=false -p:DynamicCodeSupport=false --self-contained true -o artifacts/trimmed-reflection -warnaserror
./artifacts/trimmed-reflection/AotTest.exe --require-no-dynamic-code
```

## Generated code

- For each service interface, the generator emits a broker class and its registration in `RadioServiceRegistry`. The registrations run in a module initializer.
- The generated root class and its module initializer are `internal`. For a nested service interface, the generator adds an `internal` `__Initialize__` method and a private broker class to the containing type.
- The broker implements every abstract or virtual (default) instance method of the service interface and of its base interfaces, including the ones of `System` interfaces such as `IProgress<T>` and `IDisposable`. It skips private, sealed, and non-abstract static methods, and protected or private protected methods with a body. An explicit implementation of a base interface method in the service interface is skipped too, but the base method itself is brokered.
- Every name is qualified with `global::` and keeps its nullable annotations, so the code works next to user types or namespaces named `System`, `CrossChannel`, `Channel`, and so on. Escaped keywords (`@event`), namespaces which differ only in case, and attribute aliases are supported.
- Service interfaces, methods, and types marked `[Obsolete]` (with any `DiagnosticId`, even with `error: true`) produce no diagnostics in the generated code.
- To look at the generated code, build a project with `--no-incremental -p:EmitCompilerGeneratedFiles=true`. The files are written to `obj/<configuration>/net11.0/generated`.

## Benchmarks

Run the benchmarks from the `Benchmark` directory:

```sh
dotnet run -c Release -- --allocation-check
dotnet run -c Release -- --filter "*AllocationBenchmark*"
dotnet run -c Release -- --filter "*H2HBenchmark*"
```

- `--allocation-check` prints the bytes allocated per operation, without BenchmarkDotNet: `void`, completed `Task`, and `RadioResult<int>` delivery to 0, 1, and 8 receivers, and a sparse `Task<RadioResult<int>>` aggregation.
- Other arguments go to BenchmarkDotNet's `BenchmarkSwitcher` (`--filter`, `--list flat`, and so on); without arguments, it asks which benchmark to run. The benchmarks are `AllocationBenchmark`, `AggregateAllocationBenchmark`, `FieldCopierBenchmark`, `RadioResultTest`, `H2HBenchmark` (CrossChannel versus other Pub/Sub libraries), and `CrossChannelBenchmark`.
- BenchmarkDotNet 0.15.8, which the project references, does not recognize .NET 11 and stops with `NotImplementedException: GetRuntimeVersion not implemented for NotRecognized`. Until a stable version supports .NET 11, set its version in `Benchmark/Benchmark.csproj` to `0.16.0-preview.2` on your machine. `--allocation-check` works in any case.

`H2HBenchmark` compares CrossChannel with other Pub/Sub libraries. Each benchmark opens a link (subscribe), sends messages (publish), and disposes the link (unsubscribe). `OpenSend` sends one message to one receiver, `OpenSend8` sends eight messages to one receiver, and `OpenSend88` sends eight messages to eight receivers.

- CC: [CrossChannel](https://github.com/archi-Doc/CrossChannel) (static `Radio`)
- CC2: [CrossChannel](https://github.com/archi-Doc/CrossChannel) (`LocalRadio`)
- MP: [Cysharp/MessagePipe](https://github.com/Cysharp/MessagePipe)
- PS: [upta/pubsub](https://github.com/upta/pubsub)

### Current results

```
BenchmarkDotNet v0.16.0-preview.2, Windows 11 (10.0.26300.10253)
13th Gen Intel Core i9-13900K 3.00GHz, 1 CPU, 32 logical and 24 physical cores
.NET SDK 11.0.101, .NET 11.0.1 (11.0.1, 11.0.126.57004), X64 RyuJIT x86-64-v3
Job=MediumRun  IterationCount=15  LaunchCount=2  WarmupCount=10
CrossChannel 3.5.0 (its code is the same as 3.6.0), MessagePipe 2.0.0, PubSub 4.0.2
```

| Method         | Mean        | Error      | StdDev     | Gen0   | Allocated |
|--------------- |------------:|-----------:|-----------:|-------:|----------:|
| CC_OpenSend    |    28.75 ns |   0.342 ns |   0.480 ns | 0.0025 |      48 B |
| CC_OpenSend8   |    30.68 ns |   0.303 ns |   0.435 ns | 0.0025 |      48 B |
| CC_OpenSend88  |   276.09 ns |  10.820 ns |  15.518 ns | 0.0200 |     384 B |
| CC2_OpenSend   |    29.21 ns |   0.527 ns |   0.739 ns | 0.0025 |      48 B |
| CC2_OpenSend8  |    31.21 ns |   0.446 ns |   0.667 ns | 0.0025 |      48 B |
| CC2_OpenSend88 |   271.08 ns |   4.003 ns |   5.992 ns | 0.0200 |     384 B |
| MP_OpenSend    |    60.20 ns |   0.576 ns |   0.844 ns | 0.0029 |      56 B |
| MP_OpenSend8   |    72.36 ns |   1.706 ns |   2.553 ns | 0.0029 |      56 B |
| MP_OpenSend88  |   582.28 ns |   8.543 ns |  12.252 ns | 0.0229 |     448 B |
| PS_OpenSend    |   166.89 ns |   2.240 ns |   3.141 ns | 0.0224 |     424 B |
| PS_OpenSend8   |   444.06 ns |  58.436 ns |  87.465 ns | 0.0730 |    1376 B |
| PS_OpenSend88  | 2,983.65 ns | 138.900 ns | 199.206 ns | 0.2022 |    3840 B |

### Historical results

The following results were measured with earlier versions of CrossChannel and are kept for reference only. They are not measurements of the current implementation; runtime, hardware, and package versions affect the results, so re-run the benchmarks before comparing.

**Comparison with other Pub/Sub libraries** ([H2HBenchmark](../Benchmark/Benchmarks/H2HBenchmark.cs)): each benchmark opens a link (subscribe), sends messages (publish), and disposes the link (unsubscribe). `OpenSend8` sends eight messages to one receiver; `OpenSend88` sends eight messages to eight receivers.

CC: [archi-Doc/CrossChannel](https://github.com/archi-Doc/CrossChannel) (static `Radio`)

CC2: [archi-Doc/CrossChannel](https://github.com/archi-Doc/CrossChannel) (`LocalRadio`, slightly slower than the static `Radio`, but still very fast)

MP: [Cysharp/MessagePipe](https://github.com/Cysharp/MessagePipe) (these rows also include resolving the publisher and subscriber from DI on each operation; the current benchmark resolves them once)

PS: [upta/pubsub](https://github.com/upta/pubsub)

| Method         |        Mean |     Error |    StdDev |      Median |   Gen0 | Allocated |
| -------------- | ----------: | --------: | --------: | ----------: | -----: | --------: |
| CC_OpenSend    |    29.57 ns |  0.502 ns |  0.751 ns |    29.21 ns | 0.0025 |      48 B |
| CC_OpenSend8   |    34.50 ns |  0.876 ns |  1.283 ns |    34.24 ns | 0.0025 |      48 B |
| CC_OpenSend88  |   279.59 ns |  3.614 ns |  5.184 ns |   281.12 ns | 0.0200 |     384 B |
| CC2_OpenSend   |    29.70 ns |  0.203 ns |  0.304 ns |    29.68 ns | 0.0025 |      48 B |
| CC2_OpenSend8  |    56.28 ns |  0.227 ns |  0.333 ns |    56.21 ns | 0.0025 |      48 B |
| CC2_OpenSend88 |   346.41 ns |  1.120 ns |  1.676 ns |   346.32 ns | 0.0200 |     384 B |
| MP_OpenSend    |    65.33 ns |  0.121 ns |  0.174 ns |    65.34 ns | 0.0029 |      56 B |
| MP_OpenSend8   |    67.14 ns |  0.125 ns |  0.175 ns |    67.13 ns | 0.0029 |      56 B |
| MP_OpenSend88  |   595.81 ns | 14.852 ns | 22.230 ns |   596.29 ns | 0.0229 |     448 B |
| PS_OpenSend    |   154.14 ns |  3.246 ns |  4.859 ns |   153.97 ns | 0.0229 |     432 B |
| PS_OpenSend8   |   382.60 ns | 14.223 ns | 21.288 ns |   369.83 ns | 0.0734 |    1384 B |
| PS_OpenSend88  | 2,756.65 ns | 49.612 ns | 72.721 ns | 2,788.00 ns | 0.2060 |    3904 B |

**CrossChannel operations** ([CrossChannelBenchmark](../Benchmark/Benchmarks/CrossChannelBenchmark.cs)): the `Class_` rows use `LocalRadio` (formerly `RadioClass`). The `Class_` and `OpenSend8_Key` benchmarks are currently commented out in the benchmark code.

- `Radio` is the fastest since it caches channels in static generic types.
- `LocalRadio` looks channels up in a lock-free table indexed by the service type, which is a bit slower than static caching, but still fast enough.
- Keyed channels are slightly slower.
- Weak subscriptions allocate a weak-reference object in addition to their link.

| Method               |       Mean |      Error |     StdDev |   Gen0 | Allocated |
| -------------------- | ---------: | ---------: | ---------: | -----: | --------: |
| Send                 |   1.916 ns |  0.0200 ns |  0.0287 ns |      - |         - |
| OpenSend             |  39.654 ns |  0.3066 ns |  0.4494 ns | 0.0038 |      48 B |
| OpenSend8            |  54.575 ns |  0.3954 ns |  0.5796 ns | 0.0038 |      48 B |
| OpenSend_Weak        | 134.302 ns |  7.7571 ns | 11.3703 ns | 0.0057 |      72 B |
| OpenSend8_Weak       | 139.289 ns |  3.1632 ns |  4.5366 ns | 0.0057 |      72 B |
| SendKey              |   8.722 ns |  0.1016 ns |  0.1520 ns |      - |         - |
| OpenSend_Key         | 124.375 ns |  4.7073 ns |  6.5990 ns | 0.0241 |     304 B |
| OpenSend8_Key        | 287.545 ns |  9.2775 ns | 13.8862 ns | 0.0238 |     304 B |
| Class_Send           |   8.061 ns |  0.4541 ns |  0.6656 ns |      - |         - |
| Class_OpenSend       |  47.849 ns |  2.0198 ns |  2.9606 ns | 0.0038 |      48 B |
| Class_OpenSend8      |  82.368 ns |  0.6213 ns |  0.8911 ns | 0.0038 |      48 B |
| Class_OpenSend_Weak  | 156.877 ns |  8.0446 ns | 11.5373 ns | 0.0057 |      72 B |
| Class_OpenSend8_Weak | 217.078 ns | 17.0128 ns | 23.8496 ns | 0.0057 |      72 B |
| Class_SendKey        |   9.470 ns |  0.2608 ns |  0.3823 ns |      - |         - |
| Class_OpenSend_Key   | 126.246 ns |  2.0165 ns |  2.8920 ns | 0.0241 |     304 B |
| Class_OpenSend8_Key  | 285.156 ns |  8.0497 ns | 11.5447 ns | 0.0238 |     304 B |
