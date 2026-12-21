# LogSync v5 — Analysis API (Pairing, Search, Compare, InMemoryLogRepository)

Bağlayıcı kurallar `v5-sozlesme.md`'dedir; burada yalnızca API ve sözleşmenin açık bıraktığı kararlar var.

## Pairing (`LogSync.Analysis.Pairing`)

```csharp
public interface IPairingEngine
{
    IReadOnlyList<LogExchange> Pair(IEnumerable<LogEntry> entries, CancellationToken ct = default);
}
public sealed class PairingEngine(PairingOptions options) : IPairingEngine;   // parametresiz ctor da var
public sealed record PairingOptions { TimeSpan MaxResponseDelay = 10 dk; }
public static class OperationNameMatcher
{
    string? Normalize(string? operation, LogDirection direction);
    bool AreCompatible(string? requestOperation, string? responseOperation);
}
public static class ExchangeOrder { IComparer<LogExchange> Comparer; int Compare(LogExchange?, LogExchange?); }
```

- Kurallar sırayla: `SameRecord` → `MessageIdRelatesTo` → `ThreadAndOperation` → `UrlOrder` → `BlockOrder`.
  Her kural yalnızca eşleşmemiş kayıtlara bakar. 1–2 dosyalar arası, 3–5 aynı dosya içinde.
- Kural 1 ve 2'de zaman sınırı yok (kesin kimlik). 3–5'te iki zaman da biliniyorsa response request'ten önce
  olamaz ve aradaki süre `MaxResponseDelay`'i (10 dk, dahil) aşamaz. Zamanı bilinmeyende yalnızca Sequence sırası.
- 3 ve 4 FIFO: grup dosya sırasında (Sequence) gezilir, response en eski bekleyen request'i alır; süresi
  geçen request kuyruktan düşer (cevapsız kalır).
- Kural 4 grubu: dosya + endpoint (büyük/küçük harf duyarsız) + normalize operasyon adı (yoksa boş).
  Böylece svclog'da cevap başka thread'de olsa da aynı endpoint + uyumlu operasyon eşleşir.
- Kural 5: aynı dosyada `Sequence + 1`. Çelişen ipucu varsa eşlemez (iki tarafta farklı ThreadId,
  uyumsuz operasyon adı ya da zaman kuralı ihlali).
- Operasyon uyumu: önek atılır (`ns:`, `{uri}`, `.../IService/`, `A.B.`), küçük harf; request'te
  `RequestMessage|Request`, response'ta `ResponseMessage|Response|Result` (ardından `Request`) son eki atılır;
  kalanlar eşitse uyumlu. Aynı ad iki tarafta da uyumludur.
- Çıktı: StartTime (UTC; bilinmeyenler en sonda) → SourcePath (ordinal) → Primary.Sequence → Id.
  Direction=None ve cevapsız request `Request` alanında, sahipsiz response `Response` alanında; Method = None.
- **Artımlı kullanım:** Ayrı bir artımlı API yok. `Pair` deterministik ve O(n log n); her dosya
  yüklemesinden sonra oturumdaki tüm kayıtlarla yeniden çağrılır (1M kayıt ≈ 1,2 sn). Bu, yeni dosyanın
  kural 1–2 ile eski dosyalardaki tek taraflı kayıtları tamamlamasını ve öncelik sırasının korunmasını garanti eder.

## Search (`LogSync.Analysis.Search`)

```csharp
public interface ISearchEngine
{
    SearchResult Search(IReadOnlyList<LogExchange> exchanges, ILogRepository? repository, SearchQuery query, CancellationToken ct = default);
    IReadOnlyList<string> FindRelatedKeywords(LogExchange exchange);
}
public sealed record SearchQuery
{
    IReadOnlyList<string> Keywords, Excludes;
    IReadOnlySet<LogLevel>? Levels; IReadOnlySet<LogDirection>? Directions; IReadOnlySet<string>? Files;
    TimeOnly? TimeFrom, TimeTo; DateOnly? DateFrom, DateTo;
    bool OnlyMatches = true; bool PairAware = true;
}
public sealed record SearchRow { LogExchange Exchange; LogExchange Source; int RequestMatchCount; int ResponseMatchCount;
                                 IReadOnlySet<string> MatchedKeywords; bool TimeUnknown; bool IsMatch; }
public sealed record SearchSummary { TotalExchanges, FilteredExchanges, MatchedRows, ReturnedRows,
                                     EntriesPerFile, EntriesPerLevel, CompletePairs, RequestOnly, ResponseOnly, Singles, TimeUnknownRows }
public sealed record SearchResult(IReadOnlyList<SearchRow> Rows, SearchSummary Summary);
public static class TextMatch { string FoldNeedle(string); bool Contains(string? haystack, string foldedNeedle); }
```

- Eşleşme alanları: Identifiers değerleri, Summary, Endpoint, Operation, Tag, StatusCode, gövde.
  GSM aramasında `05…`, `905…`, `+905…` yazımları kimlikteki `5XXXXXXXXX` ile de karşılaştırılır.
- Gövde: `repository` doluysa anahtar kelime ve hariç tutma terimi başına **bir** `FindIdsContaining`;
  null ise bellekteki `LogEntry.Body` taranır.
- **PairAware = true:** birim exchange. Filtreleri (seviye/yön/dosya/tarih/saat) taraflardan biri geçerse
  exchange geçer; anahtar kelime iki tarafta da aranır; hariç tutma terimi herhangi bir tarafta geçerse
  exchange elenir. Satır iki tarafı birlikte taşır.
- **PairAware = false:** her taraf bağımsız (filtre, hariç tutma, eşleşme); `Exchange` yalnızca koşulu
  sağlayan tarafları, `Source` özgün exchange'i taşır.
- Saat/tarih filtresi kaydın kendi ofsetindeki duvar saatine uygulanır; saniye hassasiyetli bitiş o saniyeyi
  kapsar; `TimeFrom > TimeTo` gece yarısını aşan aralıktır. Zamanı null olan taraf elenmez, `TimeUnknown` işaretlenir
  (işaret, zaman filtresi olmasa da null zamanlı taraf varsa true'dur).
- Seviye kümesi birebir uygulanır (v4'teki Fatal→Error, Debug→Info gruplamasını UI kümeye çevirir).
- Satırlar giriş sırasını korur. 20.000 exchange üstünde paralel çalışır; iptal desteklenir.
- `FindRelatedKeywords`: iki taraftaki tüm kimlik değerleri, tekrarsız; sıra TCKN, GSM, xDSL, TransactionId,
  GUID, ActivityID, sonra diğer anahtarlar (alfabetik).

### Büyük/küçük harf ve Türkçe I
`TextMatch` ordinal-ignore-case kullanır ve ek olarak I, i, İ, ı dördünü aynı harf sayar
(`OrdinalIgnoreCase` bunları eşlemez). Hızlı yol vektörel `Contains(OrdinalIgnoreCase)`; yalnızca metinde
İ/ı varsa katlanmış kopyada ikinci bir arama yapılır. `InMemoryLogRepository` aynı kuralı kullanır.
Not: SQLite FTS5 trigram yalnızca ASCII katlar; `SqliteLogRepository` aynı davranışı istiyorsa
indekslenen metni ve sorguyu aynı katlama ile yazmalıdır.

## InMemoryLogRepository (`LogSync.Analysis`)
`ConcurrentDictionary<long,string>`; `FindIdsContaining` 20.000 gövde üstünde paralel tarar; boş sorgu boş küme döner.

## Compare (`LogSync.Analysis.Compare`)

```csharp
public static class PayloadCompareEngine
{
    PayloadCompareResult Compare(string? left, string? right, PayloadCompareOptions? options = null);
}
public sealed record PayloadCompareOptions { int MaxEditDistance = 1000; bool IgnoreLineWhitespace; }
public sealed record PayloadCompareResult { Mode, LeftFormat, RightFormat, LeftPayload, RightPayload,
                                            IReadOnlyList<PayloadDiffRow> Rows, Approximate, EqualCount, ChangedCount,
                                            OnlyLeftCount, OnlyRightCount, AreEqual }
public sealed record PayloadDiffRow(string Path, string? Left, string? Right, PayloadDiffStatus Status, int? LeftLine, int? RightLine);
public static class PayloadExtractor { ExtractedPayload Extract(string? content); }
public static class PayloadFlattener { Flatten(JsonElement); Flatten(XDocument); }
public static class LineDiff { IReadOnlyList<LineOp> Compute(left, right, int maxEdits, StringComparer, out bool approximate); }
public static class LogSetCompareEngine { string BuildKey(LogEntry); LogSetCompareResult Compare(IReadOnlyDictionary<string, IReadOnlyList<LogEntry>>); }
```

- Yük ayıklama: gövdedeki ilk `{`/`[` (dengeli parantez) ya da `<harf` adayından başlayıp ayrıştırmayı dener
  (en çok 32 aday). DB/svclog başlık blokları böylece atlanır. DTD yok sayılır, dış kaynak çözülmez.
- İki taraf aynı biçimdeyse (JSON-JSON, XML-XML) yol bazlı: JSON `$.a.b[0]`, XML `/Root[1]/Child[2]/@attr`,
  karışık içerikte `/#text`. Ad alanı önekleri ve xmlns bildirimleri yok sayılır. Satırlar sol belge sırasında;
  yalnızca sağdakiler sağ belgedeki komşularının arkasına yerleşir. Değer karşılaştırması ordinal.
- Aksi halde satır bazlı Myers farkı (ortak baş/son atılır). Ardışık silme+ekleme blokları `Changed` satırlarına
  eşlenir. Düzenleme sayısı `MaxEditDistance`'ı aşarsa orta bölüm blok olarak verilir (`Approximate = true`).
  Metin modunda `Path = "sol:sağ"` satır numarası.
- `LogSetCompareEngine`: v4 `CompareEngine` uyarlaması; anahtar `EP|yön|endpoint ?? operation ?? tag|durum`,
  yoksa `MSG|yön|özet[..60]`. Dosya başına seviye/yön/başarı metrikleri ve endpoint kırılımı (tek geçiş).
