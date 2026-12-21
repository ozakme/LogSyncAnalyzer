namespace LogSync.Parsing.Internal;

/// <summary>Metinden kesilmiş bir XML eleman parçası. <see cref="Complete"/> false ise kapanış bulunamadı (dosya sonu).</summary>
internal readonly record struct ElementChunk(string Text, bool Complete);

/// <summary>
/// Metni karakter tamponuyla tarayıp <c>&lt;Name …&gt;…&lt;/Name&gt;</c> parçalarını tek tek verir.
/// Satır sonlarına dayanmaz (tek satırlık dev dosyalarda da çalışır); bir parçanın XML hatası
/// sonraki parçaları etkilemez. Elemanın kendi içinde aynı adla iç içe geçmediği varsayılır.
/// </summary>
internal sealed class ElementChunkReader
{
    private const int InitialBuffer = 64 * 1024;
    private readonly TextReader _reader;
    private readonly string _open;
    private readonly string _close;
    private char[] _buf = new char[InitialBuffer];
    private int _start;
    private int _end;
    private bool _eof;

    public ElementChunkReader(TextReader reader, string elementName)
    {
        _reader = reader;
        _open = "<" + elementName;
        _close = "</" + elementName + ">";
    }

    /// <summary>Parçalar arasındaki boş olmayan metin parçası sayısı.</summary>
    public int SkippedSegments { get; private set; }

    public IEnumerable<ElementChunk> ReadChunks()
    {
        while (true)
        {
            int open = FindOpen();
            while (open < 0)
            {
                // Açılış etiketi yok: yarım kalmış olabilecek son birkaç karakter dışındakileri at.
                int keep = Math.Min(_end - _start, _open.Length);
                DiscardGarbage(_end - keep);
                if (!Fill())
                {
                    DiscardGarbage(_end);
                    yield break;
                }
                open = FindOpen();
            }

            DiscardGarbage(open);
            int scanFrom = _start + _open.Length;
            int close;
            while ((close = IndexOf(_close, scanFrom)) < 0)
            {
                int scanned = Math.Max(_end - _close.Length + 1, _start + _open.Length) - _start;
                if (!Fill())
                {
                    if (_end > _start) yield return new ElementChunk(new string(_buf, _start, _end - _start), false);
                    _start = _end;
                    yield break;
                }
                scanFrom = _start + scanned;
            }

            int stop = close + _close.Length;
            yield return new ElementChunk(new string(_buf, _start, stop - _start), true);
            _start = stop;
        }
    }

    private int FindOpen()
    {
        int from = _start;
        while (true)
        {
            int idx = IndexOf(_open, from);
            if (idx < 0) return -1;
            int after = idx + _open.Length;
            if (after >= _end)
            {
                // Etiketin devamını görmek için daha fazla veri gerekiyor.
                if (_eof) return -1;
                int rel = idx - _start;
                if (!Fill()) return -1;
                from = _start + rel;
                continue;
            }
            char c = _buf[after];
            if (c is ' ' or '>' or '/' or '\t' or '\r' or '\n') return idx;
            from = after;
        }
    }

    private int IndexOf(string value, int from)
    {
        if (from >= _end) return -1;
        int rel = _buf.AsSpan(from, _end - from).IndexOf(value.AsSpan(), StringComparison.Ordinal);
        return rel < 0 ? -1 : from + rel;
    }

    private void DiscardGarbage(int upTo)
    {
        if (upTo <= _start) return;
        if (!_buf.AsSpan(_start, upTo - _start).Trim().IsEmpty) SkippedSegments++;
        _start = upTo;
    }

    /// <summary>Tamponu sıkıştırır, gerekirse büyütür ve okur. Okunacak veri kalmadıysa false.</summary>
    private bool Fill()
    {
        if (_eof) return false;
        if (_start > 0)
        {
            Array.Copy(_buf, _start, _buf, 0, _end - _start);
            _end -= _start;
            _start = 0;
        }
        if (_end == _buf.Length) Array.Resize(ref _buf, _buf.Length * 2);
        int n = _reader.Read(_buf, _end, _buf.Length - _end);
        if (n <= 0)
        {
            _eof = true;
            return false;
        }
        _end += n;
        return true;
    }
}
