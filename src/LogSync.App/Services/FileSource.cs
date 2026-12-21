using LogSync.Core.Abstractions;
using LogSync.Core.Models;
using LogSync.Parsing;

namespace LogSync.App.Services;

/// <summary>Parsing katmanının FileLoader'ına ince adaptör.</summary>
internal sealed class FileSource : IEntrySource
{
    private static readonly FileLoader Loader = new();
    private readonly ParsedFile _file;

    private FileSource(string path, ParsedFile file) => (Id, _file) = (path, file);

    public string Id { get; }
    public string Kind => _file.ParserName;

    public string EncodingName => _file.Encoding.WebName;
    public int ErrorCount => _file.ErrorCount;

    public static FileSource Open(string path) => new(path, Loader.Open(path));

    public IEnumerable<LogEntry> Read(IProgress<double> progress, CancellationToken ct) =>
        _file.Entries(progress, ct);
}
