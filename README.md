# PlantGateway

A .NET 10 background service that reads a boiler plant over **Modbus TCP**, turns raw registers into named engineering values, raises and clears alarms the way an operator would expect, and keeps reading through dropped links and a frozen plant.

I'm a C# developer working toward a Fourth Class power engineering certificate. I wrote the boiler plant simulator in Rust for my own exam study. This project is the bridge between the two: the simulator runs a boiler house in real time, and PlantGateway is the kind of service a plant historian or monitoring system would use to collect its data.

![Main boiler drum level and steam pressure after feed pump 1 is stopped](docs/demo.png)

*A real run: feed pump 1 is stopped at 2.5 minutes. The drum level falls through its low alarm, the low-water cutoff puts the fire out, and the steam pressure falls after it. Every point was read by the gateway over Modbus.*

## What it does

- **Speaks Modbus TCP itself.** The client in `src/PlantGateway.Modbus` is under 300 lines with no third-party library: it builds the MBAP frame, checks every reply's transaction id, unit id, function code and length, and turns exception replies into typed errors.
- **Maps registers to tags from config.** Each tag in `appsettings.json` has a name, an address, a format (`Int16`, `UInt16`, `Float32`, or word-swapped `Float32`), scaling, a unit and optional alarm limits. Changing what is read needs no code.
- **Reads efficiently.** Tags are grouped into as few reads as possible, within Modbus's 125-register limit. Sixteen tags here take four reads.
- **Alarms with a deadband.** A level hovering on its limit raises one alarm, not one per poll. Each alarm and each clear is logged once.
- **Notices a frozen plant.** The simulator publishes its clock as a heartbeat. If it stops moving for three polls, the gateway says the data is stale instead of reporting old numbers as live.
- **Recovers on its own.** Timeouts, refused connections, dropped sockets and garbage replies are logged, the socket is closed (so a late reply can never be read as the answer to the next request), and it reconnects with a doubling backoff.
- **Runs as a service.** Windows service or systemd unit, or a plain console app. Each poll can also be written as one JSON line for later analysis.

Log from the run above (the logger category is trimmed from each line):

```text
21:34:23 info: Reading 16 tags from 127.0.0.1:5020 unit 1 in 4 read(s) every 1000 ms.
21:34:23 info: Connected to 127.0.0.1:5020.
21:34:46 warn: ALARM main_drum_level Low at -66.61 mm, limit -60 (Main boiler drum level).
21:35:00 warn: ALARM main_steam_pressure Low at 1682.49 kPa, limit 1700 (Main boiler steam pressure).
21:35:21 warn: ALARM heating_drum_level Low at -62.46 mm, limit -60 (Heating boiler water level).
21:35:22 warn: ALARM header_pressure Low at 616.58 kPa, limit 620 (Site steam header pressure).
21:35:26 warn: ALARM deaerator_level High at 354.11 mm, limit 350 (Deaerator level).
```

## How it is built

```text
┌──────────────────────────┐   Modbus TCP    ┌──────────────────────────────────────────┐
│ plant-bridge (Rust)      │  input regs     │ PlantGateway (.NET worker service)       │
│ boiler simulator, 20 Hz  │ ◄────────────── │ ModbusTcpClient → PlantPoller → alarms   │
│ 80 readings as float32   │   function 04   │ → log, readings.jsonl                    │
└──────────────────────────┘                 └──────────────────────────────────────────┘
```

| Part | Where | What it is |
|---|---|---|
| Modbus client | `src/PlantGateway.Modbus` | Framing, decoding, the TCP client. No dependencies. |
| Service | `src/PlantGateway` | Config, read planning, polling, alarms, reconnects, output. |
| Tests | `tests/PlantGateway.Tests` | 44 tests, including a fake Modbus server that can go silent, drop connections, send exceptions or send the wrong transaction id. |
| Bridge | `bridge` | A small Rust program that runs the simulator in real time and serves it over Modbus TCP. |

### Register map served by the bridge

| Input registers | Value |
|---|---|
| `2i`, `2i+1` | Reading *i* of the simulator (0 to 79) as float32, high word first |
| 160, 161 | Simulator clock in seconds (the heartbeat) |
| 162 | 0 while the model runs, otherwise the reason it stopped |

`appsettings.json` reads sixteen of the eighty: steam pressure, drum level, flows, fuel valve, flue gas oxygen and stack temperature for the main boiler, and the heating boiler, steam header, deaerator, condenser, turbine and generator values. The bridge serves reads only. Orders to the plant come from its command line, so nothing on the network can change the plant.

## Run it

You need the .NET 10 SDK.

```bash
dotnet test                       # all tests, no simulator needed
dotnet run --project src/PlantGateway
```

To run against the simulator, clone the simulator repository next to this one so that `../sharp-to-rust-main/crates/plant` exists, then:

```bash
cd bridge
cargo run --release -- --speed 10 --at 150:108:0   # 10x real time; stop feed pump 1 after 150 s
```

and start the gateway in a second terminal. Any other Modbus TCP device or simulator works too: change `Host`, `Port`, `UnitId` and `Tags` in `appsettings.json`.

To redraw the chart from a run: `python tools/plot_readings.py src/PlantGateway/readings.jsonl docs/demo.png 150` (needs matplotlib).

## Decisions worth explaining

- **Why write the Modbus client instead of using a library?** The protocol is small, and owning it made every failure mode testable. A production system would weigh a maintained library such as NModbus or FluentModbus against this.
- **Why close the socket on a timeout?** Modbus TCP allows a reply to arrive late. If the connection stays open, that late reply looks like the answer to the next request, and the gateway would report the wrong value under the right name. Closing costs one reconnect and removes the whole class of bug.
- **Why a heartbeat?** A plant that has stopped updating still answers reads. Without a moving value to check, the gateway cannot tell a steady plant from a frozen one.
- **Why one request at a time?** Many field devices handle one request per connection. The client serializes reads with a semaphore, and a test fires 50 reads at once to prove each one gets its own answer.

## Next steps

- Buffer readings on disk while the upstream link is down, then send them in order.
- Publish to MQTT or OPC UA, and feed a shift log web app.
- Publish as a single-file NativeAOT build.

## About the plant

The simulator's plant is invented. Its pressures, levels, alarm limits and trips are made up for study and have not been reviewed by a power engineer. Do not carry a number from it to a real plant.
