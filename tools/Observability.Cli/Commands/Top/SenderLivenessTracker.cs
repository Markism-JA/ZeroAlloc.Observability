using System.Diagnostics;

namespace Observability.Cli.Commands.Top;

public sealed class SenderLivenessTracker
{
    private readonly Dictionary<SenderKey, SenderLivenessInfo> _senders = new();

    public IReadOnlyCollection<SenderLivenessInfo> Senders => _senders.Values;

    public void RecordPulse(ushort nodeId, byte highwayId, long timestampNs) // Fixed: was ulong
    {
        var key = new SenderKey(nodeId, highwayId);
        long now = Stopwatch.GetTimestamp();

        if (!_senders.TryGetValue(key, out var info))
        {
            info = new SenderLivenessInfo(key, now, timestampNs);
            _senders[key] = info;
        }
        else
        {
            if (info.State == SenderHealthState.Disconnected)
            {
                info.State = SenderHealthState.Active;
            }
            info.RecordPulse(now, timestampNs);
        }
    }

    public void MarkNodeDisconnected(ushort nodeId)
    
    {
        foreach (var pair in _senders)
        {
            if (pair.Key.NodeId == nodeId)
            {
                pair.Value.State = SenderHealthState.Disconnected;
                pair.Value.FrequencyHz = 0.0;
            }
        }
    }

    public void RefreshStates()
    {
        long now = Stopwatch.GetTimestamp();
        foreach (var sender in _senders.Values)
        {
            sender.UpdateState(now);
        }
    }

    public SenderHealthState GetSenderState(ushort nodeId, byte highwayId)
    {
        var key = new SenderKey(nodeId, highwayId);
        return _senders.TryGetValue(key, out var info) ? info.State : SenderHealthState.Dead;
    }

    public int PruneDead(out HashSet<ushort> prunedNodes)
    {
        prunedNodes = new HashSet<ushort>();
        var deadKeys = _senders
            .Values.Where(s => s.State is SenderHealthState.Dead or SenderHealthState.Disconnected)
            .Select(s => s.Key)
            .ToList();

        foreach (var key in deadKeys)
        {
            prunedNodes.Add(key.NodeId);
            _senders.Remove(key);
        }

        return deadKeys.Count;
    }
}
