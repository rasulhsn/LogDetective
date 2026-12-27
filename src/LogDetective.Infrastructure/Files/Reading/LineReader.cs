using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;

namespace LogDetective.Infrastructure.Files.Reading;

/// <summary>
/// Reads lines without ever holding more than a fixed number of characters, and knows at which byte each line starts, so
/// reading can continue there later. Line breaks are searched in the bytes: that needs no decoder state between lines,
/// and works in every encoding whose line break is not part of another character (all common ones).
/// </summary>
public sealed class LineReader : IDisposable
{
    private readonly Stream _stream;
    private readonly Encoding _encoding;
    private readonly int _maxLineChars;
    private readonly byte[] _carriageReturn;
    private readonly byte[] _lineFeed;
    private readonly int _unit;
    private readonly byte[] _buffer = new byte[64 * 1024];
    private readonly ArrayBufferWriter<byte> _pending = new(256);
    private readonly byte[] _byteOrderMark;
    private long _bufferOffset;
    private int _start;
    private int _end;
    private bool _skipLineFeed;
    private bool _begun;

    /// <summary>Reads from the current position of the stream. A byte order mark at the beginning is not part of the first line.</summary>
    public LineReader(Stream stream, Encoding encoding, int maxLineChars)
    {
        (_stream, _encoding, _maxLineChars) = (stream, encoding, maxLineChars);
        (_carriageReturn, _lineFeed) = (encoding.GetBytes("\r"), encoding.GetBytes("\n"));
        _unit = _lineFeed.Length;
        _bufferOffset = stream.CanSeek ? stream.Position : 0;
        var mark = encoding.GetBytes("\uFEFF");
        _byteOrderMark = _bufferOffset == 0 && encoding.GetString(mark) == "\uFEFF" ? mark : [];
    }

    /// <summary>Lines cut at the limit. The rest of such a line is skipped, not turned into extra lines.</summary>
    public long TruncatedLines { get; private set; }

    /// <summary>Position of the first byte of the line that was returned last.</summary>
    public long LineStart { get; private set; }

    /// <summary>False when the last line has no line break yet. A program may still be writing it.</summary>
    public bool IsLineComplete { get; private set; }

    /// <summary>Position after everything that was read.</summary>
    public long Position => _bufferOffset + _start;

    public async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
    {
        if (!_begun)
        {
            _begun = true;
            await SkipByteOrderMarkAsync(cancellationToken);
        }

        _pending.ResetWrittenCount();
        var maxBytes = 4L * _maxLineChars;
        var any = false;
        while (true)
        {
            if (_end - _start < _unit && !await FillAsync(cancellationToken))
            {
                // What is left is less than one character; show it as damaged text instead of dropping it.
                _pending.Write(_buffer.AsSpan(_start, _end - _start));
                any |= _end > _start;
                _start = _end;
                IsLineComplete = false;
                return any ? Decode(_pending.WrittenSpan) : null;
            }

            if (_skipLineFeed)
            {
                _skipLineFeed = false;
                if (_buffer.AsSpan(_start, _unit).SequenceEqual(_lineFeed))
                {
                    _start += _unit;
                    continue;
                }
            }

            if (!any)
            {
                any = true;
                LineStart = Position;
            }

            var available = (_end - _start) / _unit * _unit;
            var length = FindLineBreak(_buffer.AsSpan(_start, available));
            var part = _buffer.AsSpan(_start, length < 0 ? available : length);
            if (length >= 0 && _pending.WrittenCount == 0)
            {
                EndLine(length);
                return Decode(part);
            }

            _pending.Write(part[..(int)Math.Min(part.Length, maxBytes + 4 - _pending.WrittenCount)]);
            if (length >= 0)
            {
                EndLine(length);
                return Decode(_pending.WrittenSpan);
            }

            _start += available;
        }
    }

    public void Dispose() => _stream.Dispose();

    private void EndLine(int length)
    {
        _start += length;
        _skipLineFeed = _buffer.AsSpan(_start, _unit).SequenceEqual(_carriageReturn);
        _start += _unit;
        IsLineComplete = true;
    }

    private string Decode(ReadOnlySpan<byte> bytes)
    {
        var line = _encoding.GetString(bytes);
        if (line.Length <= _maxLineChars)
        {
            return line;
        }

        TruncatedLines++;
        return line[.._maxLineChars];
    }

    private int FindLineBreak(ReadOnlySpan<byte> bytes)
    {
        var index = _unit switch
        {
            1 => bytes.IndexOfAny(_carriageReturn[0], _lineFeed[0]),
            2 => MemoryMarshal.Cast<byte, ushort>(bytes).IndexOfAny(MemoryMarshal.Read<ushort>(_carriageReturn), MemoryMarshal.Read<ushort>(_lineFeed)),
            _ => MemoryMarshal.Cast<byte, uint>(bytes).IndexOfAny(MemoryMarshal.Read<uint>(_carriageReturn), MemoryMarshal.Read<uint>(_lineFeed)),
        };
        return index < 0 ? -1 : index * _unit;
    }

    private async ValueTask SkipByteOrderMarkAsync(CancellationToken cancellationToken)
    {
        while (_byteOrderMark.AsSpan().StartsWith(_buffer.AsSpan(0, Math.Min(_end, _byteOrderMark.Length))))
        {
            if (_end >= _byteOrderMark.Length)
            {
                _start = _byteOrderMark.Length;
                return;
            }

            if (!await FillAsync(cancellationToken))
            {
                return;
            }
        }
    }

    /// <summary>Reads more bytes behind the unread ones. False at the end of the stream.</summary>
    private async ValueTask<bool> FillAsync(CancellationToken cancellationToken)
    {
        do
        {
            _buffer.AsSpan(_start, _end - _start).CopyTo(_buffer);
            _bufferOffset += _start;
            (_start, _end) = (0, _end - _start);
            var read = await _stream.ReadAsync(_buffer.AsMemory(_end), cancellationToken);
            if (read == 0)
            {
                return false;
            }

            _end += read;
        }
        while (_end < _unit);

        return true;
    }
}
