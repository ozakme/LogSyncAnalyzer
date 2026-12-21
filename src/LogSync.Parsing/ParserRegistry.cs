using LogSync.Core.Abstractions;
using LogSync.Parsing.Parsers;

namespace LogSync.Parsing;

/// <summary>
/// Kayıtlı parser'lar. <see cref="Select"/> en yüksek puanı vereni seçer (eşitlikte kayıt sırası);
/// hiçbiri puan vermezse <see cref="GenericTextParser"/>.
/// </summary>
public sealed class ParserRegistry
{
    private readonly List<ILogParser> _parsers;
    private readonly ILogParser _fallback;

    public ParserRegistry() : this(CreateDefaultParsers())
    {
    }

    public ParserRegistry(IEnumerable<ILogParser> parsers)
    {
        _parsers = parsers.ToList();
        _fallback = _parsers.OfType<GenericTextParser>().FirstOrDefault() ?? new GenericTextParser();
    }

    public static ParserRegistry Default { get; } = new();

    public IReadOnlyList<ILogParser> Parsers => _parsers;

    public static IReadOnlyList<ILogParser> CreateDefaultParsers() =>
    [
        new SvcLogParser(),
        new DbXmlParser(),
        new CharlesParser(),
        new ApiTestParser(),
        new OkHttpParser(),
        new WebLogicOutParser(),
        new LogcatParser(),
        new JsonLogParser(),
        new GenericXmlParser(),
        new GenericTextParser(),
    ];

    public ILogParser Select(FileProbe probe)
    {
        ILogParser? best = null;
        int bestScore = 0;
        foreach (var parser in _parsers)
        {
            int score = parser.Score(probe);
            if (score > bestScore)
            {
                best = parser;
                bestScore = score;
            }
        }
        return best ?? _fallback;
    }

    /// <summary>Ada göre parser (büyük/küçük harf duyarsız); yoksa null.</summary>
    public ILogParser? Find(string name)
        => _parsers.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}
