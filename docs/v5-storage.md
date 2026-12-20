# LogSync v5 — Depolama, biçimlendirme ve dışa aktarma

## SqliteLogRepository (`LogSync.Storage`)

- **Dosya:** `%LOCALAPPDATA%\LogSync\sessions\{guid:N}.db` (+ `-wal`, `-shm`). `Dispose` bağlantıları kapatıp
  dosyaları siler. Uygulama açılışında `SqliteLogRepository.CleanupStaleSessions(TimeSpan.FromHours(24))`
  çağrılmalı; yalnızca GUID adlı oturum dosyalarına dokunur, başka süreçte açık dosyaları atlar.
- **Şema:** `bodies(id INTEGER PRIMARY KEY, body TEXT)` + içeriksiz FTS5
  `bodies_fts(tokenize='trigram case_sensitive 0', contentless_delete=1)`. Metin yalnızca `bodies`'te durur.
- **Ayarlar:** WAL, `synchronous=OFF` (atılacak önbellek), 64 MB sayfa önbelleği, FTS `hashsize` 64 MB,
  kapanışta WAL aktarımı kapalı (`SQLITE_DBCONFIG_NO_CKPT_ON_CLOSE`). Ekleme 10.000 kayıtlık
  transaction'larla, hazırlanmış komutlarla yapılır (`CommitBatchSize`).
- **Eşzamanlılık:** tek yazıcı bağlantısı (kilit altında) + okuyucu bağlantı havuzu. WAL sayesinde
  `GetBody`/`FindIdsContaining` toplu ekleme sürerken çalışır ve yalnızca commit edilmiş partileri görür.
  `Dispose` süren okumaların bitmesini bekler.
- **Güvenlik:** ağ yok, `load_extension` kullanılmaz; paketle gelen `e_sqlite3` yerel kütüphanesi yüklenir.
  Sınıf hiçbir log yazmaz; gövde metni hiçbir yere loglanmaz. Sorgu parametreli; arama metni tek bir
  tırnaklı FTS ifadesine çevrilir (`"` ikilenir), böylece `OR`, `NEAR`, `*`, `:`, `-`, `^` düz metin aranır.

### Arama davranışı

| Sorgu | Yol |
|---|---|
| ≥ 3 kod noktası | FTS5 trigram ifade sorgusu (kesin alt dize eşleşmesi) |
| 1–2 kod noktası, ASCII ve `i` içermiyor | `instr(lower(body), @q)` (yerel tarama) |
| 1–2 kod noktası, diğer | gövdeler okunup C#'ta katlanarak taranır |

Büyük/küçük harf duyarsızlığı `TextFold` ile sağlanır: hem indekslenen metin hem sorgu katlanır.
**Türkçe:** `I`, `ı`, `İ`, `i` dördü de `i` sayılır ("istanbul" → "İSTANBUL", "ISTANBUL", "ıstanbul" bulunur).
`ş/Ş`, `ğ/Ğ`, `ü/Ü`, `ö/Ö`, `ç/Ç` eşlenir; aksanlar yok sayılmaz (`şaşkın` ≠ `saskin`).

`CompactIndex = true` → `detail=none`: disk ≈ %57 daha az, ekleme ≈ 1,7× hızlı; 4+ karakterlik aramalar
trigram AND'i ile aday bulup gövdeyle doğrular (sık terimlerde ≈ 10× yavaş).

### Ölçüm (1.000.000 gövde × ~1 KB, sentetik SOAP; Release, yerel SSD)

| | detail=full (varsayılan) | CompactIndex |
|---|---|---|
| Ekleme | 98 sn (10.200 kayıt/sn) | 56 sn (17.700 kayıt/sn) |
| DB boyutu (ham metin 1.010 MB) | 3.929 MB | 1.691 MB |
| 1000 rastgele `GetBody` | 26 ms | 23 ms |
| Nadir terim (`TX-00500000`) | 22 ms | 24 ms |
| %3 kayıtta geçen (`<Status>ERR`) | 71 ms | 241 ms |
| Neredeyse tüm kayıtlarda (`istanbul`) | 489 ms | 4.396 ms |
| 2 karakter (`zz`, tam tarama) | 3,1 sn C# taraması; yerel `instr` yolu eklendikten sonra 100 bin kayıtta 351 → 148 ms (1 M için ≈ 1,5 sn tahmini) | aynı |

Yeniden ölçmek için: `LOGSYNC_BENCH=1000000 dotnet test tests/LogSync.Storage.Tests -c Release --filter Category=Benchmark --logger "console;verbosity=detailed"` (`LOGSYNC_BENCH_COMPACT=1` ile sıkı mod).

## PayloadFormatter (`LogSync.Analysis.Formatting`)

`FormatDetailed(payload)` → `FormattedPayload(Text, Kind, IsFormatted, HeaderLength)`. JSON (Türkçe kaçışlanmaz),
XML (bildirim korunur, çok köklü parça, SOAP), tamamen kaçışlı XML (`&lt;…`), XML/CDATA içinde gömülü XML
(en çok 3 düzey, 1000 açılım), başta `KOLON: değer` satırları. `MaxLength` (2 M karakter) üstü ham döner.
DTD yok sayılır, dış varlık çözülmez (XXE yok). Hiçbir durumda istisna fırlatmaz.

`TokenizeForHighlight(text)` → `HighlightSpan(Start, Length, Kind)` listesi; metni boşluksuz, sırayla kapsar.
Razor: `@foreach (var s in spans) { <span class="hl-@s.Kind.ToString().ToLowerInvariant()">@s.GetText(text)</span> }`.

## LogExporter (`LogSync.Analysis.Export`)

Satır = exchange'in bir tarafı. Kolonlar: Çift No, Yön, Zaman (yerel, ms), Seviye, Durum, Dosya,
Endpoint/Operasyon, Özet, Gövde. Gövde bellekte yoksa `ILogRepository.GetBody` ile çekilir.

- **CSV:** `;`, UTF-8 BOM, CRLF, tek satıra indirme, gerektiğinde tırnak; `= + - @` (tam genişlikli dahil),
  sekme ya da CR ile başlayan hücrelere `'` öneki (formül enjeksiyonu). Akış halinde yazılır.
- **XLSX:** ClosedXML; kalın başlık, otomatik filtre, ilk satır sabit, zaman gerçek tarih hücresi.
  Hücreler 32.767 karakterde işaretle kırpılır, XML'de geçersiz karakterler U+FFFD olur. Bellekte kurulur.
- **JSON:** `{ exchanges: [{ pairNo, pairing, durationMs, request, response }], exchangeCount, rowCount }`, akış halinde.
- `ExportToFile` hata/iptalde yarım dosyayı siler. Metotlar eşzamanlıdır: UI'dan `Task.Run` ile çağrılmalı.
