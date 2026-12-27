using PlantGateway.Modbus;

namespace PlantGateway;

public readonly record struct ReadBlock(ushort Start, ushort Count);

/// <summary>
/// Groups tags into as few reads as possible. Tags close together share a read; a gap wider than
/// <paramref name="maxGap"/> registers, or a block that would pass 125 registers, starts a new one.
/// </summary>
public static class ReadPlan
{
    public static IReadOnlyList<ReadBlock> For(IEnumerable<(ushort Address, RegisterFormat Format)> tags, int maxGap = 8)
    {
        var spans = tags
            .Select(t => (Start: (int)t.Address, End: t.Address + RegisterDecoding.Width(t.Format)))
            .OrderBy(s => s.Start)
            .ToList();

        var blocks = new List<ReadBlock>();
        if (spans.Count == 0) return blocks;

        var (start, end) = spans[0];
        foreach (var (s, e) in spans.Skip(1))
        {
            var merged = Math.Max(end, e);
            if (s - end <= maxGap && merged - start <= ModbusFrame.MaxRegistersPerRead)
            {
                end = merged;
                continue;
            }
            blocks.Add(new ReadBlock((ushort)start, (ushort)(end - start)));
            (start, end) = (s, e);
        }
        blocks.Add(new ReadBlock((ushort)start, (ushort)(end - start)));
        return blocks;
    }
}
