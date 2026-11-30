# Performance reports

- [RGBender 0.2.12 compared with 0.2.11](0.2.12/README.md) covers startup, the WiZ tab, Hardware Monitor, tray use, and two-bulb screen sync.

## Repeat a benchmark

Use the Windows x64 MSI for the version under test. Note the processor, lighting configuration, and workload so results can be compared across runs. Perform several runs per workload and keep display activity consistent for screen-sync comparisons.

Open a PowerShell session in this folder. Set up the workload, wait for it to reach a steady state, and run the sampler. For example, open Hardware Monitor and minimize RGBender to the tray before running:

~~~powershell
.\Measure-RGBender.ps1 -Version 0.2.12 -Scenario tray-from-monitor
~~~

For startup, exit RGBender from its tray menu, then run:

~~~powershell
.\Measure-RGBender.ps1 -Version 0.2.12 -Scenario startup -Launch -Seconds 12 -IntervalMilliseconds 250
~~~

The sampler measures RGBender and the bundled OpenRGB process separately. It writes a CSV trace and JSON summary to a timestamped folder under `%LOCALAPPDATA%\RGBender\benchmarks`. Use `-OutputDirectory` to choose a different location.
