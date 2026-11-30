# RGBender 0.2.12 performance report

Measured on the same Windows 11 PC with an AMD Ryzen 5 5600 and 12 logical processors. Both runs used the installed Windows x64 MSI with the saved Spectrum fan effect on D_LED1. The screen-sync case followed the primary display on both WiZ bulbs.

Startup samples cover the first 12 seconds with about 250 ms between measurements. Each steady-state case ran once for 20 seconds with about 1 second between samples. CPU is percentage of total processor capacity across RGBender and bundled OpenRGB. Working set is resident memory summed across both processes and can count shared pages twice. Private memory is committed process memory, which may include nonresident pages. Standalone traces record both processes separately.

| Workload | 0.2.11 CPU avg / peak | 0.2.12 CPU avg / peak | 0.2.11 working set avg / peak | 0.2.12 working set avg / peak |
|---|---:|---:|---:|---:|
| Startup, first 12 seconds | 2.69% / 15.00% | 1.24% / 9.37% | 206.3 / 223.8 MiB | 155.1 / 170.0 MiB |
| WiZ tab idle, fan effect active | 0.26% / 0.51% | 0.13% / 0.51% | 225.0 / 225.6 MiB | 171.6 / 173.5 MiB |
| Hardware Monitor visible, fan effect active | 0.73% / 3.76% | 0.77% / 4.37% | 232.8 / 235.6 MiB | 229.4 / 230.4 MiB |
| Tray after hiding Hardware Monitor, fan effect active | 0.24% / 0.64% | 0.18% / 0.51% | 232.2 / 233.2 MiB | 228.4 / 230.1 MiB |
| Two-bulb screen sync, fan effect active | 1.19% / 6.56% | 0.96% / 4.61% | 238.1 / 244.7 MiB | 239.1 / 243.7 MiB |

- First responding window appeared after 0.88 s on 0.2.11 and 1.29 s on 0.2.12. This timestamp measures window availability. Bulb and fan restoration continue asynchronously.
- The 0.2.12 app and engine averaged 126.1 MiB of private memory while in the tray after using Hardware Monitor. The monitor retains its readings and min/max history for reopening.
- Task coverage included opening Hardware Monitor, receiving 248 sensor readings, minimizing to tray, and reopening the same process. Version 0.2.12 explicitly stops polling when the monitor is hidden or minimized and resumes when visible.
- These samples capture one run per version and workload. Normal Windows activity, display content, caches, and time spent on earlier tabs can change the numbers. Treat small deltas as variable and repeat each workload before attributing a difference to a code change.

## Raw data and reproduction

The [samples](samples) folder contains the CSV time series and JSON summaries for each workload on both versions. See the [benchmark guide](../README.md) for the sampler and the steps to repeat a workload.
