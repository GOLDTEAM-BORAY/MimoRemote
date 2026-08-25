namespace LanScreen.Server.Core.Video;

public sealed class H264AnnexBParser
{
    private const byte AccessUnitDelimiterType = 9;
    private const int MaximumBufferedBytes = 16 * 1024 * 1024;

    private readonly List<byte> _buffer = [];
    private bool _sawAccessUnitDelimiter;

    public IReadOnlyList<H264AccessUnit> Feed(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return [];
        }

        if (_buffer.Count + bytes.Length > MaximumBufferedBytes)
        {
            throw new InvalidDataException("H.264 parser buffer exceeded 16 MiB without an access-unit boundary.");
        }

        _buffer.AddRange(bytes.ToArray());
        return ExtractCompletedUnits();
    }

    public IReadOnlyList<H264AccessUnit> Complete()
    {
        var completed = new List<H264AccessUnit>(ExtractCompletedUnits());
        var nals = FindNalUnits(_buffer);
        if (nals.Count == 0)
        {
            if (_buffer.Count > 0 && !_sawAccessUnitDelimiter)
            {
                throw new InvalidDataException("H.264 stream ended without an access-unit delimiter.");
            }

            _buffer.Clear();
            return completed;
        }

        var firstAud = nals.FindIndex(nal => nal.Type == AccessUnitDelimiterType);
        if (firstAud < 0)
        {
            throw new InvalidDataException("H.264 stream ended without an access-unit delimiter.");
        }

        var accessUnitStart = nals[firstAud].Offset;
        var accessUnitNals = nals.Skip(firstAud).ToArray();
        if (accessUnitNals.Length > 1)
        {
            completed.Add(CreateAccessUnit(_buffer.GetRange(accessUnitStart, _buffer.Count - accessUnitStart).ToArray()));
        }

        _buffer.Clear();
        return completed;
    }

    public static IReadOnlyList<H264AccessUnit> ParseComplete(ReadOnlySpan<byte> bytes)
    {
        var parser = new H264AnnexBParser();
        var units = new List<H264AccessUnit>(parser.Feed(bytes));
        units.AddRange(parser.Complete());
        return units;
    }

    private IReadOnlyList<H264AccessUnit> ExtractCompletedUnits()
    {
        var completed = new List<H264AccessUnit>();
        while (true)
        {
            var nals = FindNalUnits(_buffer);
            var firstAudIndex = nals.FindIndex(nal => nal.Type == AccessUnitDelimiterType);
            if (firstAudIndex < 0)
            {
                return completed;
            }

            _sawAccessUnitDelimiter = true;
            var firstAudOffset = nals[firstAudIndex].Offset;
            if (firstAudOffset > 0)
            {
                _buffer.RemoveRange(0, firstAudOffset);
                continue;
            }

            var nextAud = nals.Skip(firstAudIndex + 1).FirstOrDefault(nal => nal.Type == AccessUnitDelimiterType);
            if (nextAud == default)
            {
                return completed;
            }

            var data = _buffer.GetRange(0, nextAud.Offset).ToArray();
            if (FindNalUnits(data).Count > 1)
            {
                completed.Add(CreateAccessUnit(data));
            }

            _buffer.RemoveRange(0, nextAud.Offset);
        }
    }

    private static H264AccessUnit CreateAccessUnit(byte[] data)
    {
        var nalTypes = FindNalUnits(data).Select(nal => nal.Type).ToArray();
        return new H264AccessUnit(
            data,
            nalTypes.Contains((byte)5),
            nalTypes.Contains((byte)7) && nalTypes.Contains((byte)8),
            nalTypes);
    }

    private static List<NalUnit> FindNalUnits(IReadOnlyList<byte> bytes)
    {
        var units = new List<NalUnit>();
        for (var index = 0; index <= bytes.Count - 4; index++)
        {
            int prefixLength;
            if (index <= bytes.Count - 5
                && bytes[index] == 0 && bytes[index + 1] == 0
                && bytes[index + 2] == 0 && bytes[index + 3] == 1)
            {
                prefixLength = 4;
            }
            else if (bytes[index] == 0 && bytes[index + 1] == 0 && bytes[index + 2] == 1)
            {
                prefixLength = 3;
            }
            else
            {
                continue;
            }

            var headerIndex = index + prefixLength;
            if (headerIndex < bytes.Count)
            {
                units.Add(new NalUnit(index, (byte)(bytes[headerIndex] & 0x1F)));
            }

            index = headerIndex - 1;
        }

        return units;
    }

    private readonly record struct NalUnit(int Offset, byte Type);
}
