using Observability.Cli.Tui.State;
using Observability.Core;
using Observability.Core.Events;

namespace Observability.Cli.History;

/// <summary>
/// Provides zero-dependency, high-speed binary persistence of rolling telemetry events
/// and RPC audit records across CLI process invocations.
/// </summary>
public static class TelemetryHistoryStore
{
    private const uint Magic = 0x48495354; // 'HIST'
    private const ushort CurrentVersion = 1;

    public static string ResolveDefaultHistoryPath(string? customPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customPath))
        {
            return Path.GetFullPath(customPath);
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
        {
            home = Environment.GetEnvironmentVariable("HOME") ?? "/tmp";
        }

        return Path.Combine(home, ".echoes", "telemetry_history.bin");
    }

    public static bool TryLoad(string filePath, CockpitTuiState state, int maxEvents = 10000)
    {
        try
        {
            if (!File.Exists(filePath)) return false;

            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var br = new BinaryReader(fs);

            uint magic = br.ReadUInt32();
            if (magic != Magic) return false;

            ushort version = br.ReadUInt16();
            if (version != CurrentVersion) return false;

            int eventCount = br.ReadInt32();
            int toRead = Math.Min(eventCount, maxEvents);

            var events = new List<EventEnvelope>(toRead);
            for (int i = 0; i < eventCount; i++)
            {
                var env = new EventEnvelope
                {
                    TimestampNs = br.ReadInt64(),
                    NodeId = br.ReadUInt16(),
                    HighwayId = br.ReadByte(),
                    Level = br.ReadByte(),
                    TemplateId = br.ReadUInt32(),
                    Arg0 = br.ReadUInt64(),
                    Arg1 = br.ReadUInt64()
                };

                if (i >= eventCount - toRead)
                {
                    events.Add(env);
                }
            }

            int auditCount = 0;
            var audits = new List<RpcAuditRecord>();
            if (fs.Position < fs.Length)
            {
                auditCount = br.ReadInt32();
                for (int i = 0; i < auditCount; i++)
                {
                    long ticks = br.ReadInt64();
                    ushort nid = br.ReadUInt16();
                    string op = br.ReadString();
                    sbyte status = br.ReadSByte();
                    string text = br.ReadString();
                    byte level = br.ReadByte();
                    bool overrides = br.ReadBoolean();

                    audits.Add(new RpcAuditRecord(
                        new DateTime(ticks, DateTimeKind.Utc),
                        nid,
                        op,
                        status,
                        text,
                        (DiagnosticLevel)level,
                        overrides
                    ));
                }
            }

            lock (state.Lock)
            {
                state.EventsBuffer.Clear();
                state.EventsBuffer.AddRange(events);

                state.AuditLog.Clear();
                state.AuditLog.AddRange(audits);
            }

            return true;
        }
        catch
        {
            // Transient read corruption fallback
            return false;
        }
    }

    public static bool TrySave(string filePath, CockpitTuiState state, int maxEvents = 10000)
    {
        try
        {
            string? dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            List<EventEnvelope> events;
            List<RpcAuditRecord> audits;
            lock (state.Lock)
            {
                int count = Math.Min(state.EventsBuffer.Count, maxEvents);
                int start = Math.Max(0, state.EventsBuffer.Count - count);
                events = state.EventsBuffer.GetRange(start, count);
                audits = new List<RpcAuditRecord>(state.AuditLog);
            }

            using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
            using var bw = new BinaryWriter(fs);

            bw.Write(Magic);
            bw.Write(CurrentVersion);

            bw.Write(events.Count);
            foreach (var env in events)
            {
                bw.Write(env.TimestampNs);
                bw.Write(env.NodeId);
                bw.Write(env.HighwayId);
                bw.Write(env.Level);
                bw.Write(env.TemplateId);
                bw.Write(env.Arg0);
                bw.Write(env.Arg1);
            }

            bw.Write(audits.Count);
            foreach (var a in audits)
            {
                bw.Write(a.Timestamp.Ticks);
                bw.Write(a.NodeId);
                bw.Write(a.Operation);
                bw.Write(a.StatusCode);
                bw.Write(a.StatusText);
                bw.Write((byte)a.ActiveLevel);
                bw.Write(a.HasOverrides);
            }

            bw.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }
}
