namespace LogSync.Parsing.Internal;

/// <summary>Akış konumuna göre 0..1 ilerleme; yalnızca en az %0.5 değişince raporlar.</summary>
internal sealed class ProgressReporter
{
    private const double MinStep = 0.005;
    private readonly Stream _stream;
    private readonly IProgress<double>? _progress;
    private readonly long _length;
    private double _last = -1;

    public ProgressReporter(Stream stream, IProgress<double>? progress)
    {
        _stream = stream;
        _progress = progress;
        if (progress is not null && stream.CanSeek)
        {
            try { _length = stream.Length; }
            catch (NotSupportedException) { _length = 0; }
        }
    }

    public void Update()
    {
        if (_progress is null || _length <= 0) return;
        double value;
        try { value = Math.Clamp((double)_stream.Position / _length, 0, 1); }
        catch (Exception ex) when (ex is NotSupportedException or ObjectDisposedException) { return; }
        if (_last < 0 || value - _last >= MinStep)
        {
            _last = value;
            _progress.Report(value);
        }
    }

    public void Complete()
    {
        if (_progress is null || _last >= 1.0) return;
        _last = 1.0;
        _progress.Report(1.0);
    }
}
