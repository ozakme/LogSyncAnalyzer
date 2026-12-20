# LogSync v5 — Parsing katmanı

`LogSync.Parsing` dosyayı akış halinde okur; hiçbir parser dosyanın tamamını belleğe almaz.
Bağlayıcı kurallar için `v5-sozlesme.md`'ye bakın.

## Kullanım (FileLoader)

```csharp
var loader = new FileLoader();                 // ParserRegistry.Default
ParsedFile file = loader.Open(path);           // yalnızca ilk 64 KB okunur: kodlama + parser seçimi
// file.ParserName, file.Encoding, file.Detection.HasBom, file.Length
foreach (var entry in file.Entries(progress, ct)) { ... }   // tembel; her çağrı dosyayı baştan okur
// numaralandırmadan sonra: file.Diagnostics.MalformedRecords / SkippedLines / RegexTimeouts / Messages
```

- Dosya `FileShare.ReadWrite | Delete` ile açılır (yazılmakta olan log okunabilir).
- `Entries` SourcePath (tam yol), Sequence (parser atamadıysa), Format, BodyLength ve boş Summary
  yedeğini (gövdenin ilk boş olmayan satırı, ≤160) tamamlar; Summary tek satıra indirilir.
- `loader.Open(path, "Logcat")` otomatik seçimi atlar.
- Hata sayaçları için parser'lar `LogParserBase.Parse(stream, context, diagnostics, ct)` aşırı yüklemesini
  sunar (Core `ParseContext`'te sayaç alanı yok).

## Kodlama tespiti (EncodingDetector)

BOM (UTF-8, UTF-16 LE/BE) → BOM'suz UTF-16 sezgisi (sıfır bayt oranı) → ilk 64 KB katı UTF-8
doğrulaması (sondaki yarım çok baytlı karakter hata sayılmaz) → aksi halde Windows-1254.

## Parser'lar ve tespit (yalnızca probe başı, ~64 KB)

| Parser | Format | Puan | Tespit |
|---|---|---|---|
| SvcLog | svclog | 100 / 90 | `<E2ETraceEvent` ya da `.svclog` |
| DbXml | dbxml | 95 / 90 | `<DATA_RECORD>` ya da kök `SELECT_FROM…` |
| Charles | charles | 95 / 90 | `/* Export Start */` ya da `URL:` + sonraki satır `Method:` |
| ApiTest | apitest | 90 | `---Request---` / `---Response---` ayırıcı satırı |
| OkHttp | okhttp | 85 / 70 | satır başında `Start time:`, `--> GET url`, `<-- 200 url` |
| WebLogic | weblogic | 85 | `<Feb 19, 2026 2:08:58,083 PM EET>` satırları ya da (weblogic/ExecuteThread ipucu veya `.out`) + log4j satırları |
| Logcat | logcat | 85 | `--------- beginning of`, satırların ≥%50'si logcat biçimi ya da JSON logcat satırı |
| Json | json | 70 / 60 / 40 | `{` / `[` ile başlama, `.json` |
| GenericXml | xml | 30 / 20 | `<` ile başlama, `.xml` |
| GenericText | text | 10 / 1 | son çare (zaman damgalı satır görürse 10) |

En yüksek puan kazanır; eşitlikte kayıt sırası; hiçbiri puan vermezse GenericText.

## Biçim notları

- **svclog:** olaylar metin düzeyinde kesilir, her biri ayrı XmlReader (fragment) ile SOAP Body'nin ilk
  elemanına kadar okunur. Bozuk/yarım olay sayılır, atlanır. Body = MessageLogTraceRecord'un ham içi.
  Timestamp = `TimeCreated@SystemTime` (ofset korunur). StatusCode = HttpResponse/StatusCode (sayıya çevrilir).
- **dbxml:** request sütunları REQUEST, REQUEST_XML, REQUEST_BODY, PL_IN, GIDEN_MESAJ, INPUT…; response
  RESPONSE, RESPONSE_XML, PL_OUT, GELEN_MESAJ, OUTPUT…. `WS_CAGRI_YONU=2` ise GIDEN/GELEN yer değiştirir;
  ayrıca request kökü `…Response` ise taraflar değiştirilir. RecordKey = `dosya#ID` (binlik ayraçsız).
  Zaman: başlangıç sütunu (START_DATE, CDATE, TTARIH, DATE_TIME…), bitiş (END_DATE, UDATE…) ya da
  başlangıç + süre (GECEN_SURE_MS, ET_MS…); BASLAMA_MS/BITIS_MS (epoch ms) varsa onlar tercih edilir.
  Gövdenin başında payload dışı sütunlar `SÜTUN: değer` satırları olarak durur.
- **logcat:** yıl dosyanın son değiştirilme tarihinden (dosya tarihinden 2 günden sonraya düşen kayıt önceki
  yıl). Aynı TID+tag+seviye ve aynı zaman (ya da ≤1 sn ve önceki parça ≥1000 karakter) satırlar birleşir.
  Mesajı `--> METHOD url` / `<-- 200 url` olan satırlar (kutu çizgileri atılır) PID/TID/tag bazında
  END satırına kadar toplanıp Request/Response olur (ThreadId = TID).
- **WebLogic:** `EET` = +02:00, `EEST` = +03:00, `TRT` = +03:00. log4j satırlarındaki `[ADSL_NO=…]` gibi
  çiftler kimlik olarak eklenir (DSL → xDSL).
- **json:** dizi/NDJSON/art arda nesneler karakter bazında kesilir; aynı kayıtta `request` ve `response`
  varsa iki parçaya bölünür (ortak RecordKey). JSON olmayan satır bozuk sayılır, ham kayıt üretilir.
