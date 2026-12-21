# LogSyncAnalyzer (v5)

Servis, veritabanı, mobil ve sunucu loglarını tek ekranda açıp **bir request'in response'unu (ya da tersini) tek tuşla bulan**, TCKN/GSM/GUID gibi kimliklerle arayan Windows masaüstü uygulaması.

## Neler değişti (v4 → v5)
- **Request/response eşleştirme motoru.** v4'te eşleştirme yoktu ve kimlik çoğu zaman çiftin yalnız bir tarafında olduğundan arama diğer tarafı kaçırıyordu. v5 şu sırayla eşler:
  1. Aynı kayıt: DB export'taki REQUEST/RESPONSE, PL_IN/PL_OUT, GIDEN/GELEN_MESAJ sütunları.
  2. MessageId ↔ RelatesTo.
  3. Aynı thread ve uyumlu operasyon adı (svclog; ActivityID her zaman sıfır olduğu için).
  4. Aynı URL ile sıra.
  5. Ardışık blok.
- **Düz liste, istenince eşleşme.** Her request ve response ayrı satırdadır; eşleştirme arka planda durur. Kayıt seçiliyken **Response'u bul / Request'i bul** karşı kayda gider ve ikisini yan yana açar. Kesin eş yoksa ya da eş yanlışsa olası kayıtlar gerekçesiyle listelenir; seçiminiz dosyalar temizlenene ya da uygulama kapanana kadar geçerlidir.
- **Eşini de getiren arama.** Aranan değer yalnız bir taraftaysa karşı kayıt da "eşi" etiketiyle gelir. Anahtar kelimeler VEYA ile bağlanır; hariç tutma her iki tarafa bakar.
- **Kimlik çıkarımında 10.000 karakter sınırı yok.** Gövdeler diskte geçici bir SQLite deposunda tutulur ve FTS5 trigram indeksiyle aranır; Türkçe I/ı/İ/i eşit sayılır.
- **Bilinmeyen zaman damgası "şimdi" sayılmaz.** Bu kayıtlar işaretlenir ve zaman filtresinde elenmez.
- **Yeni arayüz.** WPF + Blazor Hybrid. İçinde zaman akışı ve dosya bazlı yan yana görünüm, request/response detay paneli, ilişkilileri bul, karşılaştırma ve Excel/CSV/JSON dışa aktarma bulunur.

| Veri | Eşleşen / request |
|---|---|
| moim-MessageLog.svclog | 152 / 155 |
| WSC_WS_CAGRI_LOG (DB XML) | 400 / 409 |
| E2E_SALE_LOG, WS_LOG_E2ESALE | 9/9, 10/10 |
| iOS ApiTest / OkHttp | 46/46, 59/62 |

## Modlar
Üst çubuktaki **⚙ Modlar** ile tek tek açılır; hepsi kapalı başlar. Kapalı modun menüsü görünmez, DLL'i yüklenmez.

| Mod | Ne yapar | Ağ |
|---|---|---|
| Analiz | Aynı hataları gruplar, yavaş servis çağrılarını listeler | Yok |
| Veritabanı | Oracle, SQL Server ve PostgreSQL'deki log tablolarını okur; sütun eşleme, kayıtlı sorgular, DBeaver'dan bağlantı bilgisi alma | Girdiğiniz sunucu |
| Yapay zekâ | Seçilen kaydı, çifti ya da akışı yorumlar; hata kaydı taslağı yazar; cümleden filtre üretir. Claude ya da OpenAI uyumlu (kurum içi de olabilir) sunucu | Girdiğiniz adres |

- **Veritabanı:** Uygulama yalnız tek bir SELECT kabul eder; süre ve satır sınırı vardır. Asıl güvence, yalnız SELECT yetkisi olan bir veritabanı kullanıcısıdır.
- **Yapay zekâ:** Gönderilecek metin önce ekranda gösterilir, onaydan sonra gider. TCKN, telefon, oturum, ad ve adres gibi bilgiler maskelenir; maskeleme serbest metindeki her adı yakalayamaz.
- Şifre ve API anahtarı Windows DPAPI ile kullanıcıya bağlı şifrelenir.
- Ağ kullanan modlar için kurum izni gerekebilir.

## Güvenlik
- Uygulama port açmaz. Modlar kapalıyken ağa bağlanmaz; açıkken yalnız sizin girdiğiniz adrese, siz işlem başlatınca bağlanır. Arayüz WebView2 içinde süreç içi sanal bir adresten (`https://0.0.0.1/`) sunulur.
- Uygulama dışına gezinme ve yeni pencere açma engellenir. CSP yalnızca uygulamanın kendi betiklerine izin verir. Release derlemesinde geliştirici araçları ve sağ tık menüsü kapalıdır.
- Yayın klasör tabanlıdır. Sıkıştırılmış tek dosya (self-extract) paketler EDR yazılımlarında şüpheli göründüğü için kullanılmaz. Exe'nin kurum sertifikasıyla imzalanması önerilir.
- Uygulama günlüğü (`%LOCALAPPDATA%\LogSync\logs`) mesaj gövdesi içermez. Geçici depo (`%LOCALAPPDATA%\LogSync\sessions`) kapanışta silinir; 24 saatten eski artıklar açılışta temizlenir.
- Gerçek log örnekleri `tests/` kökünde yalnız lokalde durur ve `.gitignore` ile dışlanır. Testlerdeki örnek veriler sentetiktir.

## Yapı
```
src/LogSync.Core       Modeller ve sözleşmeler (LogEntry, LogExchange, ILogParser, ILogRepository)
src/LogSync.Parsing    Akış tabanlı parser'lar, kodlama tespiti, FileLoader
src/LogSync.Analysis   Eşleştirme, arama, karşılaştırma, biçimlendirme, dışa aktarma
src/LogSync.Storage    SQLite + FTS5 gövde deposu
src/LogSync.Database   İsteğe bağlı mod: salt okunur veritabanı kaynağı
src/LogSync.Ai         İsteğe bağlı mod: maskeleme ve yapay zekâ istemcisi
src/LogSync.App        WPF + Blazor Hybrid arayüz (LogSyncAnalyzer.exe)
src/LogSyncAnalyzer    v4 (yalnız referans)
tests/*                Katman testleri + gerçek örneklerle entegrasyon testleri
docs/v5-*.md           Sözleşme ve katman notları
```

## Çalıştırma
Gerekenler: .NET 10 SDK ve WebView2 Runtime (Windows 10/11'de hazır gelir).

```powershell
dotnet test LogSyncAnalyzer.sln
```

```powershell
dotnet run --project src/LogSync.App
```

Dosyalar sürükle-bırak, **Dosya aç** ya da komut satırı (`LogSyncAnalyzer.exe a.svclog b.xml`) ile yüklenebilir.

Kısayollar: Ctrl+O aç · Ctrl+F ara · Ctrl+E dışa aktar · Ctrl+L filtreleri temizle · ↑/↓ satır gez · F8/Shift+F8 sonraki/önceki hata · Esc seçimi kaldır.

## Yayın
```powershell
./build/publish.ps1
```
Testleri çalıştırır; `publish/v5/<rid>/` altında self-contained, sıkıştırmasız klasör ve zip üretir.
