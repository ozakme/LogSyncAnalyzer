# LogSync v5 — Katmanlar arası sözleşme

Bu belge parser, eşleştirme, arama, depolama ve UI katmanlarının birbirine ne vaat ettiğini tanımlar.
Bir katman değişirse önce burası güncellenir.

## Katmanlar ve bağımlılıklar

```
LogSync.Core      ← modeller (LogEntry, LogExchange, IdentifierKeys), ILogParser, ILogRepository
LogSync.Parsing   → Core          (parser'lar, encoding tespiti, kimlik çıkarma, FileLoader)
LogSync.Analysis  → Core          (Pairing/, Search/, Export/, Compare/, InMemoryLogRepository)
LogSync.Storage   → Core          (SqliteLogRepository)
LogSync.App       → hepsi         (WPF + BlazorWebView; servisler + Razor bileşenleri)
```

Analysis ile Storage birbirini tanımaz; ikisi de yalnızca `ILogRepository` üzerinden konuşur.

## Genel kurallar

- **Akış:** Parser'lar dosyayı satır/eleman bazında okur, `yield return` ile üretir. Tüm dosyayı
  `ReadToEnd`/`List<string>` ile belleğe almak yasak. (Tek kayıt içinde blok toplamak serbest.)
- **İptal:** Her kayıtta `cancellationToken.ThrowIfCancellationRequested()`.
- **İlerleme:** `context.Progress` 0.0–1.0 arası; yalnızca en az %0.5 değiştiğinde raporlanır.
- **Zaman:** `Timestamp` `DateTimeOffset?`. Okunamazsa `null` (asla `DateTime.Now`).
  Kaynakta saat dilimi varsa (svclog `...Z`, `+0300`, `GMT+03:00`, `EET`) korunur; yoksa
  yerel saat dilimi ofseti kullanılır. Yılı olmayan biçimlerde (logcat) yıl dosyanın son
  değiştirilme tarihinden alınır.
- **Sequence:** Dosya içindeki 0'dan başlayan sıra; parser atar.
- **Id:** Parser atamaz (0 bırakır). Uygulama katmanı oturum genelinde benzersiz id verir.
- **SourcePath:** Tam yol; `ParseContext.SourcePath`'ten.
- **Body:** Ham metin (formatlanmamış). Pretty-print gösterim anında yapılır. `BodyLength = Body.Length`.
- **Summary:** Tek satır, en çok 160 karakter. Request için `"POST /path"` ya da operasyon adı,
  response için `"200 /path"` ya da `"XResponse"`.
- **Identifiers:** `IdentifierKeys` anahtarları; değer listesi tekrarsız. Tüm gövde taranır
  (10.000 karakter sınırı yok); regex zaman aşımı 250 ms.
  - TCKN: 11 hane, ilk hane ≠ 0, **resmi kontrol hanesi algoritması doğrulanır**.
  - GSM: `5XXXXXXXXX`, `05XXXXXXXXX`, `905XXXXXXXXX`, `+905XXXXXXXXX` → hepsi `5XXXXXXXXX`
    biçimine normalize edilir. Önünde/arkasında rakam olmamalı.
  - GUID: standart 8-4-4-4-12; `{}` olmadan, küçük harfe normalize.
  - ActivityID: svclog'da sıfır olmayan ActivityID (sıfır GUID eklenmez).

## Biçim bazında eşleştirme ipuçları

| Format | Direction | Eşleştirme alanları |
|---|---|---|
| `svclog` | `MessageLogTraceRecord@Source`: `*Request` → Request, `*Reply` → Response. Transport kayıtları için gövde kökü `...Response` ise Response. | `ThreadId` = `System/Execution@ThreadID`; `Operation` = SOAP Body'nin ilk elemanının yerel adı (`InquireCustomerRequestMessage`, `InquireCustomerResponseMessage`); `MessageId` = `a:MessageID`; `RelatesTo` = `a:RelatesTo`; `Endpoint` = `To` adresinin yolu. |
| `dbxml` (DB export: `<DATA_RECORD>` satırları) | **Her satır iki kayda bölünür:** request alanı (REQUEST, REQUEST_XML, PL_IN, GIDEN_MESAJ…) → Request; response alanı (RESPONSE, RESPONSE_XML, PL_OUT, GELEN_MESAJ…) → Response. Sadece biri doluysa tek kayıt. | `RecordKey` = `"{dosya adı}#{satır kimliği ya da sıra}"`. İki parça aynı `RecordKey`'i taşır. Timestamp: başlangıç alanı (CDATE, TTARIH, DATE_TIME, START_DATE…) request'e, bitiş alanı (UDATE, END_DATE…) varsa response'a; yoksa `start + süre(ms)` ya da start. |
| `xml` (genel) | None | — |
| `okhttp` | `-->` Request, `<--` Response | `Endpoint` = sorgusuz URL; `ThreadId` varsa (satırda `[thread]`). |
| `apitest` (`---Request---`/`---Response---`) | blok tipi | `Endpoint` = URL; sıra. |
| `charles` | Her blok Request + Response'a bölünür | `RecordKey` = `"{dosya}#{blok sırası}"`. |
| `json` | `type/direction` alanı ya da `request`/`response` anahtarları | `MessageId`/`RelatesTo` = `correlationId`, `requestId`, `transactionId` varsa. |
| `logcat`, `weblogic`, `text` | None (OkHttp satırları logcat içinde ise Request/Response) | `ThreadId` = logcat TID. |

## Eşleştirme (Analysis/Pairing)

`IPairingEngine.Pair(IEnumerable<LogEntry>) → IReadOnlyList<LogExchange>`; her girdi tam olarak bir
exchange'te yer alır. Direction = None olanlar tek kayıtlı exchange olur (Method = None).
Kural öncelik sırası (yüksek güvenden düşüğe), her kural bir öncekinin eşleyemediklerine uygulanır:

1. `SameRecord` — aynı `RecordKey`.
2. `MessageIdRelatesTo` — response.RelatesTo == request.MessageId.
3. `ThreadAndOperation` — aynı dosya, aynı `ThreadId`, operasyon adları uyumlu
   (`X`↔`XResponse`, `XRequest`↔`XResponse`, `XRequestMessage`↔`XResponseMessage`, `X`↔`XResult`),
   response zamanı request'ten sonra ve en çok 10 dk; FIFO.
4. `UrlOrder` — aynı dosya, aynı Endpoint, FIFO, response request'ten sonra.
5. `BlockOrder` — aynı dosya, Sequence'te hemen ardışık Request → Response.

Eşleşmeyenler tek taraflı exchange olarak kalır (UI'da "cevapsız request" / "sahipsiz response").
Sonuç `StartTime`, sonra dosya, sonra Sequence'e göre sıralanır.

## Arama (Analysis/Search)

`SearchQuery`: Keywords (OR), Excludes, Levels, Directions, Files (SourcePath seti),
zaman aralığı (saat), tarih aralığı, OnlyMatches, PairAware (varsayılan true).
Bir kayıt bir anahtar kelimeyle eşleşir: Identifiers değerleri, Summary, Endpoint, Operation, Tag,
StatusCode ya da `ILogRepository.FindIdsContaining` (gövde). **PairAware:** exchange'in herhangi bir
tarafı eşleşirse exchange tümüyle sonuçtadır. Exclude: herhangi bir tarafın alanlarında ya da gövdesinde
geçerse exchange elenir. Timestamp'i null olan kayıtlar zaman filtresi aktifken elenmez, "zamanı bilinmiyor"
olarak işaretli kalır.

## Depolama

`SqliteLogRepository`: oturum veritabanı `%LOCALAPPDATA%\LogSync\sessions\{guid}.db`; FTS5 `trigram`
tokenizer (case_sensitive 0) ile alt dize arama; 3 karakterden kısa aramalar `instr(lower())` ile.
Dispose'da dosya silinir; açılışta 24 saatten eski oturum dosyaları temizlenir. Ağ yok, eklenti yok.

## Test verisi

Gerçek loglar `tests\` kökünde sadece lokalde durur, depoya girmez. Testlerdeki fixture'lar
**sentetiktir**: gerçek TCKN/GSM/şifre/IP içermez. Geçerli kontrol haneli sahte TCKN örneği: `10000000146`.
