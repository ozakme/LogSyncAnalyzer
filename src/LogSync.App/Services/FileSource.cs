using LogSync.Core.Models;

namespace LogSync.App.Services;

/// <summary>Parsing katmanının FileLoader'ına ince bir adaptör.</summary>
internal sealed class FileSource
{
    public string ParserName { get; private init; } = "";
    public string EncodingName { get; private init; } = "";
    public int ErrorCount { get; private set; }

    public static FileSource Open(string path) => throw new NotImplementedException("Parsing katmanı birleştirilince bağlanacak.");

    public IEnumerable<LogEntry> ReadEntries(IProgress<double> progress, CancellationToken ct) => [];
}
