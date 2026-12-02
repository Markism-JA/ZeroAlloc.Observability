using System.Diagnostics;
using Observability.Cli.Commands.Common;
using Observability.Cli.Formatting;
using Observability.Cli.History;
using Observability.Cli.Tui.State;
using Observability.Core.Egress;
using Observability.Core.Events;
using Observability.Core.Metrics;
using Observability.Reader.Client;
using Observability.Reader.Discovery;
using Observability.Reader.Engine;
using Observability.Reader.Filtering;
using Observability.TelemetryManifest.Schema.Decoding;
using Terminal.Gui.App;

namespace Observability.Cli.Tui;

public static class CockpitApp
{
    private const int EventsBatchSize = 256;
    private const int HistoryScanBatchSize = 4096;
    private const int MetricsBatchSize = 128;
    private const int DriversBatchSize = 64;
    private const int DaemonEventsBatchSize = 64;

    public static unsafe int Run(ObservabilitySettings settings)
    {
        using var obsContext = ObservabilityContext.Create(settings);
        var state = new CockpitTuiState();

        if (settings is Commands.Top.TopSettings topSettings)
        {
            if (topSettings.NodeId.HasValue)
            {
                state.IsolatedNodeId = topSettings.NodeId.Value;
                state.SelectedNodeId = topSettings.NodeId.Value;
            }
            if (topSettings.MinLevel != Observability.Core.DiagnosticLevel.Trace)
            {
                state.FilterMinLevel = topSettings.MinLevel;
            }
        }

        bool isMock = (settings is Commands.Top.TopSettings ts && ts.Mock);
        obsContext.IsMockMode = isMock;

        string? customHistory = (settings is Commands.Top.TopSettings hSettings) ? hSettings.HistoryPath : null;
        bool noHistory = (settings is Commands.Top.TopSettings noHistSettings) && noHistSettings.NoHistory;
        string historyPath = TelemetryHistoryStore.ResolveDefaultHistoryPath(customHistory ?? obsContext.Config.HistoryPath);
        bool shouldPersist = !noHistory && obsContext.Config.PersistHistory;

        if (shouldPersist && !isMock)
        {
            TelemetryHistoryStore.TryLoad(historyPath, state);
        }

        var mockProvider = isMock ? new CockpitMockDataProvider() : null;
        if (isMock)
        {
            mockProvider!.SeedInitialState(state, obsContext);
        }

        var app = Application.Create();
        app.Init();

        var win = new CockpitWindow(app, obsContext, state);

        // Pre-allocate zero-allocation polling scratch buffers
        var transitions = new NodeTransition[obsContext.Session.MaxNodes];
        var eventsBatch = new EventEnvelope[EventsBatchSize];
        var historyBatch = new EventEnvelope[HistoryScanBatchSize];
        var metricsBatch = new MetricRecord[MetricsBatchSize];
        var driversBatch = new DriverMetricRecord[DriversBatchSize];
        var daemonBatch = new DaemonDiagnosticEvent[DaemonEventsBatchSize];
        var activeNodesScratch = new ushort[obsContext.Session.MaxNodes];
        var activeHighwaysScratch = new byte[256];

        delegate* <uint, ulong, ulong, char*, int, int> formatterPtr = &DefaultEventFormatter.Format;

        int topologyTick = 9; // Trigger topology sweep on first tick
        int saveTick = 0;
        bool initialHistoryBackfillDone = false;

        // Polling loop running at 25 Hz (every 40ms)
        var timerToken = app.AddTimeout(TimeSpan.FromMilliseconds(40), () =>
        {
            try
            {
                if (isMock)
                {
                    mockProvider!.Tick(state);
                    win.RefreshCurrentTab();
                    return true;
                }

                // 1. Topology sweep (every 10 ticks = 400ms)
                if (++topologyTick >= 10)
                {
                    topologyTick = 0;
                    int transCount = obsContext.Session.PollTopology(transitions.AsSpan());
                    for (int t = 0; t < transCount; t++)
                    {
                        state.AddTopologyTransition(transitions[t].NodeId, transitions[t].Transition);
                    }

                    int activeCount = obsContext.Session.GetActiveNodeIds(activeNodesScratch.AsSpan());
                    var nodesList = new List<NodeSummaryModel>(activeCount);

                    for (int i = 0; i < activeCount; i++)
                    {
                        ushort nid = activeNodesScratch[i];
                        bool isActive = obsContext.Session.IsNodeActive(nid);
                        bool hasDaemon = obsContext.Session.TrySampleDaemonMetrics(nid, out var dMetrics);
                        int rings = obsContext.Session.GetActiveHighways(nid, activeHighwaysScratch.AsSpan());

                        string hb = hasDaemon
                            ? TelemetryTimeFormatter.FormatHeartbeat(dMetrics.LastSweepTimestampTicks)
                            : "Never";

                        bool hasDaem = hasDaemon;
                        bool hasDevt = false;
                        bool hasDrvm = false;
                        bool hasMetr = false;
                        bool hasEvnt = false;

                        if (obsContext.Session.TryInspectNode(nid, out var report))
                        {
                            foreach (var p in report.Partitions)
                            {
                                if (p.Tag is Segments.DaemonMetricsSegment or "DAEM") hasDaem = true;
                                else if (p.Tag is Segments.DaemonEventSegment or "DEVT") hasDevt = true;
                                else if (p.Tag is Segments.DriverMetricsSegment or "DRVM") hasDrvm = true;
                                else if (p.Tag is Segments.MetricSlabSegment or "METR") hasMetr = true;
                                else if (p.Tag is Segments.EventWindowSegment or "EVNT") hasEvnt = true;
                            }
                        }

                        nodesList.Add(new NodeSummaryModel(
                            NodeId: nid,
                            State: isActive ? "ACTIVE" : "STALE",
                            Heartbeat: hb,
                            HasDaem: hasDaem,
                            HasDevt: hasDevt,
                            HasDrvm: hasDrvm,
                            HasMetr: hasMetr,
                            HasEvnt: hasEvnt,
                            ActiveRings: rings
                        ));
                    }

                    lock (state.Lock)
                    {
                        state.DiscoveredNodes.Clear();
                        state.DiscoveredNodes.AddRange(nodesList);

                        if (state.SelectedNodeId == 0 && nodesList.Count > 0)
                        {
                            state.SelectedNodeId = nodesList[0].NodeId;
                        }

                        // Update highways for selected node
                        state.ActiveHighways.Clear();
                        ushort targetNode = state.SelectedNodeId > 0 ? state.SelectedNodeId : (nodesList.Count > 0 ? nodesList[0].NodeId : (ushort)0);
                        if (targetNode > 0)
                        {
                            int hwyCount = obsContext.Session.GetActiveHighways(targetNode, activeHighwaysScratch.AsSpan());
                            for (int h = 0; h < hwyCount; h++)
                            {
                                byte hId = activeHighwaysScratch[h];
                                state.ActiveHighways.Add(new HighwaySummaryModel(
                                    HighwayId: hId,
                                    Health: "HEALTHY",
                                    SenderName: $"HwyWorker_{hId}",
                                    ThreadId: 1000 + hId,
                                    Overruns: 0
                                ));
                            }
                        }
                    }
                }

                // 2. Event stream ingestion (Live or Reverse History)
                if (!state.IsPaused)
                {
                    var tier1 = BuildEventFilter(state);

                    EventSemanticGrepDescriptor tier2 = string.IsNullOrWhiteSpace(state.DynamicGrepPattern)
                        ? default
                        : new EventSemanticGrepDescriptor(
                            state.DynamicGrepPattern.AsSpan(),
                            state.GrepIgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal,
                            state.GrepInvertMatch
                        );

                    // Backfill initial historical events from EVNT circular window if buffer is empty on startup
                    // or when the user applies/resets filters in EventFilterDialog
                    if ((!initialHistoryBackfillDone || state.FilterRefreshRequested) && state.DiscoveredNodes.Count > 0)
                    {
                        bool wasFilterRefresh = state.FilterRefreshRequested;
                        initialHistoryBackfillDone = true;
                        state.FilterRefreshRequested = false;

                        if (wasFilterRefresh || state.EventsBuffer.Count == 0)
                        {
                            int backfillCount = obsContext.Session.QueryClusterHistory(
                                historyBatch.AsSpan(),
                                in tier1,
                                in tier2,
                                formatterPtr);
                            if (backfillCount > 0)
                            {
                                // QueryClusterHistory returns newest-first (T_new -> T_old); reverse so EventsBuffer is chronological
                                Span<EventEnvelope> backfillSpan = historyBatch.AsSpan(0, backfillCount);
                                backfillSpan.Reverse();
                                if (wasFilterRefresh) state.ClearEvents();
                                state.AddEvents(backfillSpan);
                            }
                        }
                    }

                    if (state.IsHistoricalMode)
                    {
                        if (state.HistoricalScanRequested)
                        {
                            state.HistoricalScanRequested = false;
                            int histRead = state.IsolatedNodeId.HasValue
                                ? obsContext.Session.QueryNodeHistory(
                                    state.IsolatedNodeId.Value,
                                    historyBatch.AsSpan(),
                                    in tier1,
                                    in tier2,
                                    formatterPtr)
                                : obsContext.Session.QueryClusterHistory(
                                    historyBatch.AsSpan(),
                                    in tier1,
                                    in tier2,
                                    formatterPtr);

                            if (histRead > 0)
                            {
                                Span<EventEnvelope> histSpan = historyBatch.AsSpan(0, histRead);
                                histSpan.Reverse();
                                state.ClearEvents();
                                state.AddEvents(histSpan);
                            }
                        }
                    }
                    else
                    {
                        int read = obsContext.Session.ReadMergedEvents(
                            eventsBatch.AsSpan(),
                            in tier1,
                            in tier2,
                            formatterPtr,
                            out long dropped
                        );

                        if (dropped > 0) state.TotalDroppedFrames += dropped;
                        if (read > 0)
                        {
                            state.AddEvents(eventsBatch.AsSpan(0, read));
                        }
                    }
                }

                // 3. Driver metrics sweep (preserve 0xFFFF wildcards via CreateDefault)
                var driverFilter = DriverMetricFilterDescriptor.CreateDefault();
                if (state.IsolatedNodeId.HasValue) driverFilter.TargetNodeId = state.IsolatedNodeId.Value;
                driverFilter.OnlyWithTraffic = state.DriversOnlyWithTraffic;

                int driversSwept = obsContext.Session.SweepClusterDriverMetrics(driversBatch.AsSpan(), in driverFilter);
                if (driversSwept > 0 || state.DriversOnlyWithTraffic)
                {
                    lock (state.Lock)
                    {
                        state.DriverSlots.Clear();
                        for (int d = 0; d < driversSwept; d++)
                        {
                            ref readonly var drv = ref driversBatch[d];
                            double transitMs = (drv.Snapshot.LastTransitDurationTicks * 1000.0) / Stopwatch.Frequency;
                            state.DriverSlots.Add(new DriverSummaryModel(
                                NodeId: drv.NodeId,
                                DriverId: drv.DriverId,
                                DriverTypeId: drv.DriverTypeId,
                                DriverName: obsContext.Drivers.GetDriverName(drv.DriverTypeId),
                                BatchesProcessed: drv.Snapshot.BatchesProcessed,
                                ItemsProcessed: drv.Snapshot.ItemsProcessed,
                                BytesEgressed: drv.Snapshot.BytesEgressed,
                                LastTransitMs: transitMs,
                                Custom0: drv.Snapshot.Custom0,
                                Custom1: drv.Snapshot.Custom1,
                                Custom2: drv.Snapshot.Custom2
                            ));
                        }
                    }
                }

                // 4. Telemetry metrics sweep (preserve 0xFFFF/0xFFFFFFFFU wildcards via CreateDefault)
                var metricFilter = MetricFilterDescriptor.CreateDefault();
                if (state.IsolatedNodeId.HasValue) metricFilter.TargetNodeId = state.IsolatedNodeId.Value;
                if (state.FilterMetricTypeId.HasValue) metricFilter.TargetMetricTypeId = state.FilterMetricTypeId.Value;

                int metricsSwept = obsContext.Session.SweepAllMetrics(metricsBatch.AsSpan(), in metricFilter);
                if (metricsSwept > 0)
                {
                    long nowTicks = Stopwatch.GetTimestamp();
                    lock (state.Lock)
                    {
                        for (int m = 0; m < metricsSwept; m++)
                        {
                            ref readonly var r = ref metricsBatch[m];
                            var frame = r.Frame;
                            double val = ExtractMetricValue(obsContext, r.MetricTypeId, in frame);

                            if (state.MetricSlots.TryGetValue(r.MetricTypeId, out var existing))
                            {
                                if (r.Frame.TimestampNs != existing.LastUpdatedNs || Math.Abs(val - existing.ActiveValue) > 1e-9)
                                {
                                    double dtSec = (nowTicks - existing.LastSampleTicks) / (double)Stopwatch.Frequency;
                                    if (dtSec > 0.05)
                                    {
                                        existing.DeltaPerSec = (val - existing.ActiveValue) / dtSec;
                                    }
                                    existing.ActiveValue = val;
                                    existing.LastSampleTicks = nowTicks;
                                    existing.LastUpdatedNs = r.Frame.TimestampNs;
                                }
                                existing.SnapshotFrame = r.Frame;
                            }
                            else
                            {
                                string name = $"Metric_0x{r.MetricTypeId:X4}";
                                string tbl = "shm_metrics_slab";
                                if (obsContext.Schema != null && obsContext.Schema.TryGetMetric(r.MetricTypeId, out var mDef) && mDef != null)
                                {
                                    name = mDef.StructName ?? name;
                                    tbl = mDef.TableName ?? tbl;
                                }

                                state.MetricSlots[r.MetricTypeId] = new MetricSlotModel
                                {
                                    MetricTypeId = r.MetricTypeId,
                                    OriginNodeId = r.NodeId,
                                    HighwayId = r.Frame.HighwayId,
                                    StructName = name,
                                    ClickHouseTable = tbl,
                                    ActiveValue = val,
                                    DeltaPerSec = 0,
                                    LastUpdatedNs = r.Frame.TimestampNs,
                                    LastSampleTicks = nowTicks,
                                    SnapshotFrame = r.Frame
                                };
                            }
                        }
                    }
                }

                // 5. Daemon metrics & DEVT events (preserve 0xFFFF wildcards via CreateDefault)
                var daemonFilter = DaemonEventFilterDescriptor.CreateDefault();
                if (state.FilterDaemonDriverId.HasValue) daemonFilter.TargetDriverId = state.FilterDaemonDriverId.Value;
                daemonFilter.OnlyErrors = state.ErrorsOnlyDaemonEvents;

                lock (state.Lock)
                {
                    for (int n = 0; n < state.DiscoveredNodes.Count; n++)
                    {
                        ushort sampleNode = state.DiscoveredNodes[n].NodeId;
                        if (sampleNode == state.SelectedNodeId && obsContext.Session.TrySampleDaemonMetrics(sampleNode, out var dStats))
                        {
                            state.CurrentDaemonMetrics = dStats;
                            state.HasDaemonMetrics = true;
                        }

                        int devtRead = obsContext.Session.ReadDaemonEvents(sampleNode, daemonBatch.AsSpan(), in daemonFilter, out long devtDrops);
                        if (devtDrops > 0) state.TotalDaemonDroppedEvents += devtDrops;
                        if (devtRead > 0)
                        {
                            state.AddDaemonEvents(daemonBatch.AsSpan(0, devtRead));
                        }
                    }
                }

                // Periodic history auto-save (every ~4 seconds)
                if (shouldPersist && ++saveTick >= 100)
                {
                    saveTick = 0;
                    TelemetryHistoryStore.TrySave(historyPath, state);
                }

                // 6. Refresh current active workspace
                win.RefreshCurrentTab();
            }
            catch
            {
                // Catch any transient tick errors gracefully
            }

            return true;
        });

        try
        {
            app.Run(win);
        }
        finally
        {
            if (timerToken != null)
            {
                app.RemoveTimeout(timerToken);
            }
            if (shouldPersist && !isMock)
            {
                TelemetryHistoryStore.TrySave(historyPath, state);
            }
            app.Dispose();
        }

        return 0;
    }

    private static EventFilterDescriptor BuildEventFilter(CockpitTuiState state)
    {
        var filter = EventFilterDescriptor.CreateDefault();
        if (state.IsolatedNodeId.HasValue) filter.TargetNodeId = state.IsolatedNodeId.Value;
        if (state.FilterHighwayId.HasValue) filter.TargetHighwayId = state.FilterHighwayId.Value;
        if (state.FilterTemplateId != 0) filter.SingleTemplateId = state.FilterTemplateId;

        var minLvl = state.FilterMinLevel;
        var maxLvl = state.FilterMaxLevel;
        if (minLvl != Observability.Core.DiagnosticLevel.Off && maxLvl != Observability.Core.DiagnosticLevel.Off && (byte)minLvl < (byte)maxLvl)
        {
            (minLvl, maxLvl) = (maxLvl, minLvl);
        }
        filter.MinLevel = minLvl;
        filter.MaxLevel = maxLvl;

        if (state.FilterSinceDurationNs > 0)
        {
            long nowNs = (DateTimeOffset.UtcNow.Ticks - DateTimeOffset.UnixEpoch.Ticks) * 100L;
            filter.MinTimestampNs = Math.Max(0, nowNs - state.FilterSinceDurationNs);
        }
        filter.Arg0Bitmask = state.FilterArg0Mask;
        filter.Arg0Expected = state.FilterArg0Expected & state.FilterArg0Mask;
        filter.Arg1Bitmask = state.FilterArg1Mask;
        filter.Arg1Expected = state.FilterArg1Expected & state.FilterArg1Mask;
        if (string.IsNullOrWhiteSpace(state.DynamicGrepPattern))
        {
            filter.InvertMatch = state.GrepInvertMatch;
        }
        return filter;
    }

    private static unsafe double ExtractMetricValue(ObservabilityContext obsContext, uint metricTypeId, in MetricSnapshotFrame frame)
    {
        if (obsContext.Schema != null && obsContext.Schema.TryGetMetric(metricTypeId, out var metricDef) && metricDef != null && metricDef.Fields.Count > 0)
        {
            int payloadLen = Math.Clamp((int)frame.PayloadSize, 0, MetricSnapshotFrame.MaxPayloadSize);
            fixed (byte* p = frame.Payload)
            {
                var span = new ReadOnlySpan<byte>(p, payloadLen);
                var decoded = MetricPayloadDecoder.DecodeField(span, metricDef.Fields[0]);
                if (decoded is IConvertible conv)
                {
                    try { return conv.ToDouble(System.Globalization.CultureInfo.InvariantCulture); }
                    catch { /* fallback below */ }
                }
            }
        }

        if (frame.PayloadSize >= 8)
        {
            fixed (byte* p = frame.Payload)
            {
                return *(ulong*)p;
            }
        }
        return 0;
    }
}
