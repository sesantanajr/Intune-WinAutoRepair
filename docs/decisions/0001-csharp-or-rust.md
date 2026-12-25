**English** · [Português (Brasil)](0001-csharp-or-rust.pt-BR.md)

# 0001: Keep the agent in C#

- **Status:** accepted
- **Date:** 2026-12-24, for version 1.2.0. Looked at again on 2026-12-25 with the finished version; the decision stands.

## Question

Version 1.2.0 is the largest update of WinAutoRepair so far. Before it was written, one question had to be settled: is the agent better rewritten in Rust, or should it stay a C# program on .NET Framework 4.8?

## Decision

The agent stays in C# on .NET Framework 4.8.

## Reasons

### The agent is not where the time goes

A repair is DISM, SFC and Disk Cleanup. These are Windows programs, and they take the same time whoever starts them. Measured on the Windows machines of the CI:

| What | Result |
|---|---|
| Audit of a device, 13 min 46 s | DISM took 12 min 5 s and SFC 1 min 41 s |
| Repair that resumed after an interruption, x64, 6 min 2 s | the agent itself used 0.3 s of CPU time |
| The same on Windows 11 on Arm, which emulates x64, 12 min 50 s | the agent itself used 1.3 s of CPU time |
| Service at rest (1.2.0) | at most 16 ms of CPU time in a minute, which is one tick of the clock; 16.9 MB of private memory on x64, 40.3 MB on Arm |
| Service while a run waits for the user (1.2.0) | at most 16 ms of CPU time in a minute, on x64 and on Arm |
| Service after a repair (1.2.0) | 22.6 MB of private memory on x64, 41.4 MB on Arm |

A Rust service would probably need only a few megabytes of memory (an estimate, it was not built). That saving, about 15 MB on an x64 device that runs Windows 11, is the only gain in resources to expect.

### Rust would not have prevented the defects that were found

The review for 1.2.0 found defects in schedules and clocks, in the text of SFC in other languages, in checkpoints after a restart, in the quoting of a DISM command line, in waiting and retrying. All of them are mistakes about how Windows behaves or about the rules of the agent. The same mistakes can be written in Rust, and the compiler accepts them.

Rust is strong where memory is managed by hand or shared between threads. C# already is a memory-safe language, and the agent does its work on one thread. The calls into the Windows API are the risky part, and they would be `unsafe` code in Rust too.

### The runtime is already there

.NET Framework 4.8 is part of Windows 11 and is serviced by Windows Update. The agent brings no runtime, and its two files together are small. A Rust program would also need no runtime, but it links its libraries into the file: a security fix in one of them would mean a new release of the agent.

### A rewrite is a risk for the devices

- Devices of version 1.1.0 with self-update turned on install whatever is published as the latest release. A rewritten service that runs as SYSTEM and deletes files would reach all of them at once.
- The unit tests call the C# code directly. They would have to be written again together with the code that they check, so nothing would prove that both versions behave the same.
- The releases are not signed. A new native program that installs a service and deletes files is more likely to be stopped by antivirus reputation checks than the assembly that is already in use.
- Administrators who read, check or change the agent usually know PowerShell and .NET better than Rust.

### The second look, with the finished version

Before the release the question was asked once more, with the finished version on the machines of the CI and with a search for anything that a native program would do better. Three things were tried and measured.

- **Rest.** The service uses at most one tick of the clock, 16 ms, of CPU time in a minute, so nothing is left to gain there. Another setting of the garbage collector (`gcConcurrent` off) made no difference in memory, 17.8 against 17.9 MB, and was not adopted.
- **After a run.** Collecting the memory of a run as soon as it ends was tried. After a repair the service had 22.4 MB, against 22.6 MB without it: what stays is code that was loaded, not garbage. It was not adopted.
- **Arm.** The agent is an x64 program, the platform that the project is made for. Windows 11 on Arm emulates x64, and there the service needs about twice the memory and several times the CPU time. A trial build of the agent for any processor, whose manifest lists `arm64` as a supported architecture, ran as a native process in the end-to-end tests on Windows 11 on Arm: 16.8 MB at rest, like on x64, instead of 39.1 MB. So the extra cost on Arm comes from the emulation and not from C#, and a native build stays possible without a rewrite. Version 1.2.0 does not include it.

What Rust would still add is about 15 MB of memory for each device. Against that stand the risks listed above, which have not changed. The decision stands.

## Options

| | C#, .NET Framework 4.8 | Rust | C#, .NET 10 Native AOT |
|---|---|---|---|
| Speed of a maintenance run | same | same | same |
| Runtime on the device | part of Windows 11 | none | none |
| Memory at rest | 16.9 MB on x64 (measured) | a few MB (estimate) | less than now (estimate) |
| Memory safety | yes, except Windows API calls | yes, except Windows API calls | yes, except Windows API calls |
| Security fixes of the libraries | Windows Update | new release of the agent | new release of the agent |
| Existing code and tests | stay | written again | mostly stay, some parts change |
| Risk for devices in use | low | high | medium |

## Consequences

- The effort of 1.2.0 went into fixing the defects and into the new policies.
- The core library is also built for .NET 10, and the unit tests run on both. A later move to a current .NET stays possible without a rewrite.
- The agent keeps the limits of .NET Framework. The known one, paths longer than 260 characters, is solved in 1.2.0 by listing and deleting through Windows handles.

## When to look at this again

- Microsoft announces the end of .NET Framework 4.8 in Windows.
- The agent gets work of its own that needs a lot of CPU time or memory, instead of starting Windows programs.
- The agent has to run where .NET Framework does not exist, such as Windows PE.
