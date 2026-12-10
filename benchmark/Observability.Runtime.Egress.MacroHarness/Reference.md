# Observability Bare-Metal Baseline Budgets

**Target Environment:** Arch Linux x86_64 | Linux Kernel 7.2.x | Intel Core i3-1115G4 (2C/4T @ 4.10 GHz)

**Memory Architecture:** 832 KiB Unified Shared Memory Slab (`/dev/shm`)

**Alignment Invariant:** 64-Byte Cache Line Boundary

---

## 1. Inter-Core Interconnect Latency

**Command:**

```bash
dotnet run -c Release --project benchmark/Observability.Runtime.Egress.MacroHarness/ -- \
    --mode pingpong --producer-cpu 0 --daemon-cpu 1

```

*Measures L3 interconnect cache coherence without pipeline/memory copy overhead.*

| Metric | Target Baseline | Regression Threshold (Alert if >) |
| --- | --- | --- |
| **Minimum Latency** | `65 ns - 75 ns` | `> 100 ns` |
| **p50 (Median)** | `140 ns - 150 ns` | `> 180 ns` |
| **p90** | `250 ns - 270 ns` | `> 320 ns` |
| **p99** | `280 ns - 360 ns` | `> 500 ns` |

* **Primary Failure Cause:** False sharing (flags placed in the same 64-byte line) or broken thread affinity pinning.

---

## 2. Hot-Path Slab Write Scaling

**Command:**

```bash
dotnet run -c Release --project benchmark/Observability.Runtime.Egress.MacroHarness/ -- \
    --mode batch --producer-cpu 0 --daemon-cpu 1

```

*Measures SPSC ring transfer + open-addressing table lookup + double-buffered Seqlock publishing.*

| Batch Size ($N$) | Target Throughput | Target Dispatch $\Delta t$ | Target Bandwidth | Min Acceptable Floor |
| --- | --- | --- | --- | --- |
| **$N = 1$** | **`30.0 M ops/s`** | `~33.0 ns` | `~2,500 MB/s` | **`< 25.0 M ops/s`** (`> 40 ns`) |
| **$N = 2$** | **`40.0 M ops/s`** | `~49.5 ns` | `~3,200 MB/s` | **`< 35.0 M ops/s`** (`> 57 ns`) |
| **$N = 4$** | **`49.0 M ops/s`** | `~81.5 ns` | `~3,800 MB/s` | **`< 42.0 M ops/s`** (`> 95 ns`) |
| **$N = 8$** | **`52.5 M ops/s`** | `~152.0 ns` | `~4,100 MB/s` | **`< 46.0 M ops/s`** (`> 175 ns`) |
| **$N = 16$** | **`56.0 M ops/s`** | `~285.0 ns` | `~4,300 MB/s` | **`< 50.0 M ops/s`** (`> 320 ns`) |
| **$N = 32$** | **`57.0 M ops/s`** | `~558.0 ns` | `~4,380 MB/s` | **`< 51.0 M ops/s`** |
| **$N = 64$** | **`57.5 M ops/s`** | `~1,113.0 ns` | `~4,400 MB/s` | **`< 52.0 M ops/s`** |
| **$N = 128$** | **`58.5 M ops/s`** | `~2,175.0 ns` | `~4,490 MB/s` | **`< 53.0 M ops/s`** |
| **$N = 256$** | **`59.5 M ops/s`** | `~4,300.0 ns` | `~4,540 MB/s` | **`< 54.0 M ops/s`** |

* **Primary Failure Cause ($N = 1$):** Branch mispredictions in `MetricRegistry.RegisterOrGetSlot` or `TablePtr` offset calculation regression.
* **Primary Failure Cause ($N \ge 64$):** Extra memory fences inserted into the inner batch copy loop or memory bus saturation.

---

## 3. Pure Unloaded Transit Latency

**Command:**

```bash
dotnet run -c Release --project benchmark/Observability.Runtime.Egress.MacroHarness/ -- \
    --mode transit --producer-cpu 0 --daemon-cpu 1 --reader-cpu 3

```

*Measures single-frame transit through the SPSC ring into `/dev/shm` at steady 1,000,000 ops/s with queue depth $\approx 0$.*

| Metric | Target Baseline | Regression Threshold (Alert if >) |
| --- | --- | --- |
| **Minimum Transit Latency** | `180 ns - 220 ns` | `> 300 ns` |
| **p50 (Median)** | `600 ns - 700 ns` | `> 1,200 ns` (`1.2 µs`) |
| **p90** | `700 µs - 750 µs` | `> 1,500 µs` (`1.5 ms`) |
| **p99** | `3.0 ms - 3.5 ms` | `> 6.0 ms` |
| **Overrun Drops** | **`0`** | **`> 0`** |
| **Effective Ingestion Rate** | `999,900 - 1,000,000 ops/s` | `< 995,000 ops/s` |

* **Primary Failure Cause:** Timer drift in producer pacing loop or cache misses during cross-thread atomic synchronization.

---

## 4. End-to-End Glass-to-Glass Pipeline

**Command:**

```bash
dotnet run -c Release --project benchmark/Observability.Runtime.Egress.MacroHarness/ -- \
    --mode e2e --producer-cpu 0 --daemon-cpu 1 --reader-cpu 3 --duration 3000

```

*Measures Producer (C0) $\rightarrow$ Ring $\rightarrow$ Daemon (C1) $\rightarrow$ `/dev/shm` $\rightarrow$ Reader (C3).*

| Profile | Target Sustained Throughput | Target p50 Latency | Target Drop Ratio |
| --- | --- | --- | --- |
| **UltraLowLatency** (`FlushIntervalMs = 0`) | **`6.8 M - 7.0 M ops/s`** | `~1.05 ms` | `< 1.0%` of produced |
| **MaxThroughput** (`FlushIntervalMs = 1`) | **`5.5 M - 6.2 M ops/s`** | `~1.70 ms` | `< 2.5%` of produced |

* **Primary Failure Cause:** Reader thread falling behind due to SMT execution unit contention with Daemon on a dual-core chip.

---

## 5. Downstream ClickHouse Egress Sinking

**Command:**

```bash
dotnet run -c Release --project benchmark/Observability.Runtime.Egress.MacroHarness/ -- \
    --mode ch-paced --rate 2500000 --duration 5000 --producer-cpu 0 --daemon-cpu 1 --network-cpu 2

```

*Measures Producer (C0) $\rightarrow$ Daemon (C1) $\rightarrow$ Network Worker (C2) $\rightarrow$ ClickHouse over local socket.*

| Metric | Target Baseline (5s Burst) | Target Baseline (10s Sustained) |
| --- | --- | --- |
| **Engine Ingestion Rate** | **`2.45 M ops/s`** | **`2.42 M ops/s`** |
| **SPSC Queue Latency (p50)** | `40 ns - 55 ns` | `40 ns - 55 ns` |
| **SPSC Queue Latency (p99)** | `85 ns - 140 ns` | `110 ns - 160 ns` |
| **ClickHouse Dispatch Rate** | **`1.8 M - 2.4 M ops/s`** | **`350 K - 500 K ops/s`** *(Merged-part backpressure)* |
| **Inbound Engine Drops** | `< 500,000` | `< 1,000,000` |
| **ClickHouse Driver Drops** | `0` *(Under 5s)* | `10 M - 20 M` *(Expected backpressure shed)* |

---

## Quick CI Smoke Test Command

```bash
dotnet run -c Release --project benchmark/Observability.Runtime.Egress.MacroHarness/ -- \
    --mode batch --producer-cpu 0 --daemon-cpu 1

```

### Calibrated CI Smoke Gate
* **Pass (Green):** $N = 1 \ge 24.0\text{ M ops/s}$ AND $N = 256 \ge 52.0\text{ M ops/s}$
* **Warning (Yellow - Retest):** $20.0\text{ M} \le N = 1 < 24.0\text{ M ops/s}$
* **Fail (Red - Real Regression):** $N = 1 < 20.0\text{ M ops/s}$ OR $N = 256 < 45.0\text{ M ops/s}$
