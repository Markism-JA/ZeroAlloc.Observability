### Architecture & Execution Model

The `obs-cli` binary operates as an operational cockpit for the observability infrastructure, structured around two distinct operational modes and a strict architectural division between the **Data Plane** (shared memory ingestion) and the **Control Plane** (Unix Domain Socket RPC).

```
                            ┌──────────────────────────────────────┐
                            │               obs-cli                │
                            │  Command Routing & Flag Translation  │
                            └──────────────────┬───────────────────┘
                                               │
                       ┌───────────────────────┴───────────────────────┐
                       ▼                                               ▼
            ┌─────────────────────┐                         ┌─────────────────────┐
            │   Stream / Pipe     │                         │   Interactive TUI   │
            │  (stdout / stdout)  │                         │ (Alt Screen Buffer) │
            └──────────┬──────────┘                         └──────────┬──────────┘
                       │                                               │
                       └───────────────────────┬───────────────────────┘
                                               │
                     ┌─────────────────────────┴─────────────────────────┐
                     ▼                                                   ▼
         ┌────────────────────────┐                          ┌───────────────────────┐
         │  Data-Plane Operations │                          │ Control-Plane (RPC)   │
         │ (ClusterReaderSession) │                          │ (DiagnosticControlCli)│
         └───────────┬────────────┘                          └───────────┬───────────┘
                     │                                                   │
                     ▼                                                   ▼
            Shared Memory Slab                                 Unix Domain Sockets
         (/dev/shm or NT Section)                            (/run/obs or /tmp/obs)

```

---

### Strict Architectural Boundaries

1. **Façade Boundary:** The CLI layer references **only** `Observability.Reader.Client` and `Observability.Core`. It has **no project references** to `Observability.Reader.Engine`, `Observability.Reader.Discovery`, `Platform.Memory`, or native pointer implementations.
2. **Buffer Inversion:** The CLI provides the scratch space (`Span<EventEnvelope>`, `Span<MetricRecord>`). It never receives heap-allocated collections from the session layer.
3. **Plane Decoupling:** Data-plane commands (`nodes`, `tail`, `grep`, `metrics`, `daemon`) operate via read-only memory mappings. The control plane (`ctl`) is an isolated network client connecting over UDS. Neither requires the other to function.

---

### Dual-Mode Execution Specification

The tool dynamically selects its rendering engine based on terminal capabilities and command-line flags.

#### 1. UNIX Pipeline Mode (Standard)

Active when `stdout` is redirected, when flags request deterministic outputs (`--json`, `--raw`, `--csv`), or for non-continuous commands (`grep`, `metrics get`).

* **Stdout Invariant:** Pure data stream only (events, metrics, JSON lines, TSV). Ideal for consumption by `jq`, `awk`, `grep`, or file redirection.
* **Stderr Invariant:** Diagnostic messages, warnings, writer lap overrun notifications (`totalDroppedFrames > 0`), and connection progress.
* **TTY Handling:** If connected to a standard TTY, emits ANSI color-highlighted tabular/log formats. If redirected, ANSI escape sequences are automatically disabled (`NO_COLOR` and `isatty` compliant).
* **Exit Codes:**
* `0`: Operation succeeded (or match found).
* `1`: Command execution succeeded, but zero records matched filter conditions.
* `2`: Target node/metric not found, or node unreachable.
* `3`: Protocol, ABI version mismatch, or corrupted segment detected.



#### 2. Interactive TUI Mode

Active when passing the `--tui` flag (or running bare `obs-cli` on an interactive TTY).

* **Display Model:** Switches to the alternate terminal buffer (`\e[?1049h`), disabling cursor wrap and mouse scroll capture as appropriate.
* **Refresh Strategy:** Decoupled polling loop running at 30–60 Hz. The UI pulls data on a timer without blocking the underlying unmanaged ring readers.
* **Global Hotkeys:**
* `q` / `Ctrl+C`: Exit alternate buffer and restore console state.
* `Tab` / `Shift+Tab`: Cycle active panels (Topology, Live Events, Metrics Watch).
* `Space`: Pause/resume real-time streaming buffers.
* `/`: Open in-place Tier 2 grep filter input prompt.
* `c`: Clear local buffers.



---

### Command Specifications

```
obs-cli
├── nodes               # Topology discovery, liveness, and partition layout
│   ├── (list)          # Default: tabular summary of all discovered nodes
│   ├── show <nodeId>   # Detailed partition dump and superblock validation
│   └── watch           # Live terminal topology state-transition watcher
│
├── tail                # Forward-chronological multi-node live event streaming
│
├── grep                # Reverse-chronological historical event scanning
│
├── metrics             # Double-buffered telemetry inspection
│   ├── get             # O(1) point query for a specific (NodeId, MetricTypeId)
│   ├── list <nodeId>   # Lists all active MetricTypeIds on a node
│   ├── watch           # Delta-only terminal monitor of mutating metric slots
│   └── daemon <nodeId> # Seqlock snapshot of the DAEM partition
│
├── daemon              # DEVT diagnostic stream (failures, circuit breakers)
│
└── ctl                 # Synchronous UDS control plane RPC
    ├── status          # Query node diagnostic levels and active overrides
    ├── set-level       # Update global node diagnostic level
    ├── set-highway     # Apply targeted highway override
    └── clear           # Clear node highway overrides

```

---

#### 1. `nodes` — Topology & Liveness

Validates node heartbeat liveness, shared memory allocations, and partition layout.

* **Usage:**
```bash
obs-cli nodes [list] [--all] [--json]
obs-cli nodes show <nodeId> [--json]
obs-cli nodes watch [--interval <ms>]

```


* **Flags:**
* `--all`: Show dead and unlinked nodes (defaults to hiding detached slots).
* `--json`: Emit machine-readable JSON array of discovered node objects.
* `--interval <ms>`: Polling sweep interval for `watch` (default: `250ms`).


* **Pipeline Output (`nodes list`):**
```text
NODE   STATE    HEARTBEAT   LAST SWEEP   DAEM   DEVT   METR   EVNT   ACTIVE RINGS
0001   active   12ms ago    4ms ago      ✓      ✓      ✓      ✓      4
0002   stale    1.82s ago   1.81s ago    ✓      ✓      ✓      ✓      2
0007   dead     8.31s ago   8.30s ago    ✓      ✓      ✓      ✓      0

```


* **Pipeline Output (`nodes show 1`):**
```text
Superblock Metadata:
  Node ID:              1
  Magic:                0x4F425331 (OBS1)
  ABI Version:          1
  Total Length:         16,777,216 bytes (16.00 MB)
  Created Timestamp:    2026-09-19T05:08:12.441982Z
  Liveness State:       Active (Heartbeat delta: 14ms)

Partitions:
  TAG    OFFSET        LENGTH        ALIGN   CAPACITY / DETAILS
  DAEM   0x00000040    0x00000080    64      128 bytes (Seqlock Metrics)
  DEVT   0x000000C0    0x00020000    64      2,047 slots (Daemon Events)
  METR   0x000200C0    0x00080000    64      4,096 double-buffered slots
  EVNT   0x000A00C0    0x00F5FF40    64      32,768 slots (Event Window)

```



---

#### 2. `tail` — Unified Live Event Streaming

Merges live streams forward across cluster nodes using `ClusterStreamMultiplexer`.

* **Usage:**
```bash
obs-cli tail [flags]

```


* **Filtering Flags (Mapped to `EventFilterDescriptor` & `SemanticGrepDescriptor`):**
* `-n, --node <id>`: Target logical Node ID (default: `0xFFFF` wildcard).
* `-w, --highway <id>`: Target highway/lane ID (default: `0xFF` wildcard).
* `-l, --level <min> [max]`: Minimum/maximum severity boundary (`Trace`, `Debug`, `Info`, `Warn`, `Error`, `Critical`).
* `-t, --template <id>`: Filter by pre-compiled Template ID.
* `--arg0-mask <hex> --arg0-expected <hex>`: In-register 64-bit mask against `Arg0`.
* `--arg1-mask <hex> --arg1-expected <hex>`: In-register 64-bit mask against `Arg1`.
* `-g, --grep <pattern>`: In-place text pattern evaluation via unmanaged formatter.
* `-i, --ignore-case`: Case-insensitive semantic grep match.
* `-v, --invert-match`: Inverts overall filter match result.


* **Format & Output Flags:**
* `-o, --output text|json|compact|raw`: Rendering format.
* `--no-color`: Disable ANSI color escapes.


* **Pipeline Output (`obs-cli tail -l Warn -o text`):**
```text
2026-09-19T05:12:01.104820124Z [NODE:0001] [HWY:02] [WARN]  [TID:1042] Socket backpressure detected on client slot 14
2026-09-19T05:12:01.105194012Z [NODE:0002] [HWY:00] [ERROR] [TID:2099] Ring buffer overrun; dropped 182 frames

```


* **Writer Lap Handling:**
  When `totalDroppedFrames > 0`, the engine immediately emits a formatted warning to `stderr`:
```text
[WARN] Data-plane lap detected: 182 unread frames overwritten by fast producers.

```



---

#### 3. `grep` — Historical Event Traversal

Executes a backward-chronological scan ($T_{\text{new}} \to T_{\text{old}}$) across node circular buffers using `ClusterHistoricalMultiplexer`.

* **Usage:**
```bash
obs-cli grep "<pattern>" [flags]

```


* **Query Flags:**
* `-c, --limit <count>`: Maximum records to output (default: `100`).
* `--since <duration>`: Relative start window (e.g., `30s`, `5m`, `2h`).
* `--until <duration>`: Relative end cutoff (e.g., `10s`).
* `--from-epoch <ns>` / `--to-epoch <ns>`: Explicit nanosecond timestamps.
* *Inherits all Tier 1 bitmask and Tier 2 grep filter flags from `tail`.*


* **Pipeline Example (Piped to `jq`):**
```bash
obs-cli grep "circuit breaker" --node 1 --since 15m -o json | jq '.templateId'

```



---

#### 4. `metrics` — Telemetry Sampling & Sweeps

Exposes point-in-time and continuous metrics via `ClusterMetricsAggregator` and `DoubleBufferReader`.

* **Usage:**
```bash
obs-cli metrics get <nodeId> <metricTypeId> [--json]
obs-cli metrics list <nodeId> [--json]
obs-cli metrics watch [--node <id>] [--highway <id>] [--interval <ms>]
obs-cli metrics daemon <nodeId> [--json]

```


* **Pipeline Output (`metrics get 1 102`):**
```text
Node ID:           1
Metric Type ID:    102
Timestamp:         2026-09-19T05:15:20.128491000Z
Highway ID:        2
Buffer Index:      1 (BufferB)
Values:
  Counter:         4,198,201
  Gauge:           18.429
  Histogram Min:   1.042 ms
  Histogram Max:   14.891 ms
  Histogram Mean:  2.188 ms

```


* **Continuous Monitor (`metrics watch`):**
  Uses `SweepClusterMutations` to bypass dormant slots and display only active cache-line updates:
```text
TIME           NODE   METRIC   HIGHWAY   ACTIVE VALUE     DELTA/SEC
05:16:02.100   0001   0012     01        1,048,576        +12,400
05:16:02.100   0001   0102     02        4,198,201        +384
05:16:02.100   0002   0004     00        18.42            -0.12

```



---

#### 5. `daemon` — System & Circuit-Breaker Diagnostics

Streams the `DEVT` partition via `DaemonEventStreamReader` to track operational faults, driver state, and circuit-breaker activations.

* **Usage:**
```bash
obs-cli daemon [--node <id>] [--driver <id>] [--errors] [--follow]

```


* **Flags:**
* `-f, --follow`: Continue tailing the circular DEVT stream.
* `-e, --errors`: Filter for `LastErrorCode != 0 || ConsecutiveFailures > 0`.
* `-d, --driver <id>`: Filter by transport driver identifier.
* `--min-failures <n>`: Match failure streaks greater than or equal to `n`.


* **Pipeline Output:**
```text
TIMESTAMP                      NODE   DRIVER   KIND               CODE   FAILURES   DETAILS
2026-09-19T05:18:10.128910Z   0001   0002     CircuitTripped     -32    5          Consecutive write timeouts
2026-09-19T05:18:12.448102Z   0001   0002     DriverRestarted    0      0          Transport worker thread recovered

```



---

#### 6. `ctl` — Synchronous Control-Plane RPC

Communicates directly with the `UdsControlTransport` listener using `UdsEndpointResolver` to dispatch 16-byte wire frames without referencing the reader session.

* **Usage:**
```bash
obs-cli ctl status <nodeId> [flags]
obs-cli ctl set-level <nodeId> <level> [flags]
obs-cli ctl set-highway <nodeId> <highwayId> <level> [flags]
obs-cli ctl clear <nodeId> [flags]

```


* **Transport & Discovery Flags:**
* `--scope <name>`: Application scope (default: `UdsEndpointResolver.DefaultAppScope` -> `"obs"`).
* `--socket <path>`: Explicit override path to the Unix domain socket.
* `--timeout <ms>`: Socket RPC response timeout (default: `1000ms`).


* **RPC Mapping & Behavior:**

| Command | Wire Opcode | Request Frame Parameters | Expected Response Handling |
| --- | --- | --- | --- |
| `status` | `QueryState` (`0x13`) | `TargetNodeId = nodeId` | Prints `ActiveLevel`, `HasOverrides`, and responding node. |
| `set-level` | `SetGlobalLevel` (`0x10`) | `Level = <level>`, `TargetNodeId = nodeId` | Asserts `StatusCode == Ok` or prints failure description. |
| `set-highway` | `SetHighwayLevel` (`0x11`) | `HighwayId = <id>`, `Level = <level>` | Returns `HighwayOutOfRange` if ID exceeds runtime capacity. |
| `clear` | `ClearOverrides` (`0x12`) | `TargetNodeId = nodeId` | Resets all per-highway overrides back to global baseline. |

* **Command Output:**
```bash
$ obs-cli ctl set-highway 1 2 Debug
OK: Node 1 Highway 2 level set to Debug (ActiveLevel: Debug, OverridesActive: true)

$ obs-cli ctl set-highway 1 99 Debug
ERROR (-33): HighwayOutOfRange - Target highway ID exceeds node configured ring capacity.

```



---

### Implementation Progression & Phased Delivery

```
Phase 1: Foundation & Discovery
  │  ├── Wire UdsEndpointResolver & DiagnosticControlClient into Core.
  │  └── Implement `nodes` (list, show, watch) via ClusterReaderSession.
  │
Phase 2: Live Ingestion Pipeline
  │  ├── Implement `tail` with Tier 1 register filters & Tier 2 grep.
  │  └── Support pipe formatters (JSON Lines, CSV, Text) and TTY auto-detection.
  │
Phase 3: Historical Queries & Telemetry
  │  ├── Implement `grep` using ClusterHistoricalMultiplexer (T_new -> T_old).
  │  └── Implement `metrics` (point lookup, mutation sweep, DAEM seqlock snapshot).
  │
Phase 4: Diagnostics & Control Plane
  │  ├── Implement `daemon` streaming for circuit breakers (DEVT partition).
  │  └── Implement `ctl` synchronous UDS client (opcodes 0x10-0x13).
  │
Phase 5: Interactive TUI
     └── Build full terminal dashboard combining topology, tail, and metrics sweeps.

```

### Zero-Allocation Invariants for the CLI Layer

To prevent the CLI itself from causing GC pauses during high-throughput tailing:

1. **Pre-allocated Span Buffers:** Event polling passes stackalloc/pinned array buffers (e.g., `Span<EventEnvelope> batch = stackalloc EventEnvelope[128]`) into `ReadMergedEvents`.
2. **Streaming Writers:** JSON and Text renderers write directly to standard out using `Utf8JsonWriter` or UTF-8 byte buffers over `Console.OpenStandardOutput()`, bypassing managed string allocations in steady-state piping loops.
3. **Formatter Interop:** Tier 2 grep delegates use native `stackalloc char[512]` scratch buffers via the unmanaged formatter function pointer.