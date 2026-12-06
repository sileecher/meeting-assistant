<p align="center">
  <img src="src/MeetingAssistant.Wpf/Assets/Branding/app-icon-128.png" alt="Meeting Assistant Logosu" width="96" height="96" />
</p>

<h1 align="center">Meeting Assistant</h1>

<p align="center">
  <strong>Toplantı kaydı, çevrimdışı yerel Whisper transkripsiyonu, yerel konuşmacı ayrımı ve açık onaylı iki dilli yapay zekâ raporlaması için yerel-öncelikli Windows masaüstü uygulaması.</strong>
</p>

<p align="center">
  <a href="README.md">English</a> · <a href="README.tr.md">Türkçe</a>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-10.0%20WPF%20(win--x64)-512BD4" alt=".NET 10 WPF" />
  <img src="https://img.shields.io/badge/Transkripsiyon-Whisper.NET%201.9.1%20(CPU)-0F766E" alt="Whisper.NET" />
  <img src="https://img.shields.io/badge/Konusmaci%20Ayrimi-Sherpa--ONNX%202.0.3%20(CPU)-1D4ED8" alt="Sherpa-ONNX" />
  <img src="https://img.shields.io/badge/Depolama-SQLite%20%2B%20DPAPI-334155" alt="SQLite + DPAPI" />
  <img src="https://img.shields.io/badge/Dil%20Destegi-tr--TR%20%7C%20en--US%20(397%20anahtar)-0369A1" alt="Dil Desteği" />
</p>

---

## Genel Bakış

**Meeting Assistant**, **.NET 10** ve **WPF** ile geliştirilmiş gizlilik odaklı yerel bir Windows masaüstü uygulamasıdır. Ses kaydı, konuşmadan metne dönüştürme ve anonim konuşmacı ayrımı **%100 yerel olarak CPU üzerinde** çalışır; ham ses dosyaları asla buluta gönderilmez. İki dilli (Türkçe ve İngilizce) yapılandırılmış toplantı raporları **yalnızca kullanıcının açık talebiyle** OpenAI üzerinden üretilir ve kalıcı SQLite önbelleği ile token/maliyet takibi sağlanır.

## Temel Özellikler

- **Çökme Korumalı Çift Kanallı Ses Kaydı:** WASAPI mikrofon, uygulama bazlı ses yakalama (loopback) ve çift kanallı kayıt; PCM kurtarma ve AAC/M4A kodlama.
- **Çevrimdışı Yerel Transkripsiyon (`Whisper.NET 1.9.1`):** Çok dilli CPU transkripsiyonu (`Base` / `Small` / `Medium` GGML modelleri), kullanıcı onaylı indirme ve SHA-256 doğrulama.
- **Çevrimdışı Yerel Konuşmacı Ayrımı (`Sherpa-ONNX 2.0.3`):** Anonim konuşmacı ayrımı (`pyannote-segmentation-3-0` + `3D-Speaker ERes2Net`, ~28 MB), deterministik zaman damgası hizalama (`SpeakerDiarizationAligner`) ve modeller yüklü değilse elle atamaya güvenli geri dönüş.
- **Transkript ve Konuşmacı İnceleme:** Konuşmacı yeniden adlandırma, birleştirme, filtreleme, segment bazlı elle konuşmacı atama, segment hariç tutma, ses oynatma ve güncel olmayan rapor uyarısı.
- **Açık Onaylı İki Dilli Yapay Zekâ Raporlaması ve Kalıcı Önbellek:** Sıkı JSON şemalı Türkçe/İngilizce raporlar, yeniden başlatmalar arasında kalıcı SHA-256 `AnalysisIdentity` SQLite önbelleği, yapılandırılabilir model/token bütçeleri, kalıcı `analysis_attempts` kullanım defteri (giriş, önbellekli giriş, çıkış ve akıl yürütme tokenları) ve tarihsel fiyat anlık görüntüleri.
- **Toplantı Geçmişi ve Güvenli Silme:** Parametreli SQLite araması (başlık, transkript, konuşmacı adları), durum/tür filtreleme, tarih sıralama, başlık düzenleme ve yol geçişi (path traversal) ile reparse-point korumalı onaylı silme.
- **Çevrimdışı Dışa Aktarım (`Markdown` ve `meeting-export-v1` JSON):** Türkçe karakterleri eksiksiz koruyan UTF-8 dışa aktarım; hiçbir API anahtarı veya gizli bilgi içermez.
- **Tam İki Dilli Arayüz:** Türkçe (`tr-TR`) ve İngilizce (`en-US`) tam eşlik (**397 / 397** eşleşen anahtar).

## Ekran Görüntüleri

<p align="center">
  <img src="docs/screenshots/home-view.png" alt="Meeting Assistant Ana Görünüm" width="48%" />
  <img src="docs/screenshots/history-view.png" alt="Meeting Assistant Geçmiş Görünümü" width="48%" />
</p>

## Mimari ve Veri Akışı

```mermaid
flowchart LR
    A[WASAPI Mikrofon / Uygulama Sesi / İçe Aktar] --> B[Çökme Korumalı PCM & M4A]
    B --> C[Whisper.NET CPU Transkripsiyon]
    B --> D[Sherpa-ONNX CPU Konuşmacı Ayrımı]
    C --> E[SpeakerDiarizationAligner]
    D --> E
    E --> F[TranscriptPostProcessor]
    F --> G[(Kanonik SQLite Veritabanı)]
    G --> H[WPF İnceleme, Geçmiş ve Oynatma]
    G --> I[Markdown ve JSON Dışa Aktarım]
    G -- Açık Kullanıcı İsteği --> J{AnalysisIdentity Önbellekte mi?}
    J -- Evet --> H
    J -- Hayır --> K[OpenAI Yapılandırılmış Analiz]
    K --> L[(meeting_reports + analysis_attempts)]
    L --> H
```

## Windows Gereksinimleri

- Windows 10/11 (`x64`)
- .NET 10 SDK / Desktop Runtime (`x64`)
- Visual C++ 2015–2022 Redistributable (`x64`)

## Windows Kurulumu ve Derleme

### Son Kullanıcı Kurulum Paketi (`win-x64`, Sıfır Ek Çalışma Zamanı Kurulumu)
- **`MeetingAssistant-Setup-1.0.0-win-x64.exe`** (`72.86 MB`, Türkçe ve İngilizce Inno Setup 6 kurulum sihirbazı) dosyasını indirip çalıştırın.
- Kendi kendine yeten **.NET 10 Desktop Runtime (`win-x64`)** ve resmi Microsoft imzalı **Visual C++ 2015–2022 Yeniden Dağıtılabilir (`x64`)** paketlerini birlikte içerir; VC++ yalnızca eksikse otomatik kurulur.
- Güncelleme ve kaldırma sırasında `%LOCALAPPDATA%\MeetingAssistant` altındaki kullanıcı verileri korunur; yerel yapay zekâ modelleri **Ayarlar** ekranından ayrı ve isteğe bağlı indirilir.

### Kaynaktan Derleme

```powershell
# Taşınabilir testler (kilitli mod, net10.0)
dotnet restore src/MeetingAssistant.Portable.Tests/MeetingAssistant.Portable.Tests.csproj --locked-mode
dotnet test src/MeetingAssistant.Portable.Tests/MeetingAssistant.Portable.Tests.csproj -c Release --no-restore

# Tam Windows test paketi
dotnet test src/MeetingAssistant.Tests/MeetingAssistant.Tests.csproj -c Release

# Windows x64 Release yayınlama (win-x64 dışı yerel kütüphaneler otomatik hariç tutulur)
dotnet publish src/MeetingAssistant.Wpf/MeetingAssistant.Wpf.csproj -c Release -r win-x64 --self-contained false -o artifacts/sprint-6e/publish

# Inno Setup kurulum paketini derleme
iscc installer/MeetingAssistant.iss
```

## Yerel Modeller ve OpenAI API Anahtarı

1. **Yerel Whisper Modelleri:** **Ayarlar -> Transkripsiyon** bölümünden `small` (varsayılan) veya `base` modelini seçip **Modeli indir** düğmesine tıklayın (SHA-256 doğrulamalı).
2. **Yerel Konuşmacı Ayrımı Modelleri:** **Ayarlar -> Transkripsiyon** bölümünden **Ayrım modellerini indir** (~28 MB) düğmesine tıklayın.
3. **OpenAI API Anahtarı (İsteğe Bağlı):** **Ayarlar -> Yapay Zekâ Analizi** bölümüne anahtarınızı girip **Kaydet** düğmesine tıklayın. Anahtar Windows DPAPI ile şifrelenir (`%LOCALAPPDATA%\MeetingAssistant\secrets.dpapi`).

## Doğrulama Sonuçları

- **Windows Test Paketi (`MeetingAssistant.Tests`, Release):** **200 / 200 başarılı**
- **Taşınabilir Test Paketi (`MeetingAssistant.Portable.Tests`, Release, `--locked-mode`):** **120 / 120 başarılı**
- **Karışık Dilli Otomatik Algılama (`TR→EN`, `EN→TR`, `TR→EN→TR`):** Hem `Whisper Base` hem `Whisper Small` için **`WER = 0.000`**
- **30 dk ve 60 dk CPU Dayanıklılık Testi:** 30 dk `RTF = 0.448x` STT / `0.160x` ayrım; 60 dk `RTF = 0.334x` STT / `0.091x` ayrım
- **Canlı OpenAI `gpt-6-luna` Kabul Testi (`reasoning_effort = "none"`):** Doğrulandı (`\$0.00145805` USD, yeniden başlatma sonrası önbellek isabetinde `0` ek API çağrısı)
- **Release `win-x64` Yayın Boyutu:** **28.41 MB** (`38` dosya, `0` adet `win-x64` dışı yerel dosya, `.env` hariç)
- **NuGet Güvenlik Açığı Denetimi (`--vulnerable --include-transitive`):** **0 güvenlik açığı**
- **Dil Anahtarı Eşliği:** **399 / 399** eşleşen `tr-TR` / `en-US` anahtarı

## Bilinen Kısıtlar

- Uygulama bazlı ses yakalama **Windows 11 veya Windows 10 Derleme 20348+** gerektirir; daha eski Windows 10 sürümlerinde mikrofon kaydı ve ses dosyası içe aktarma kullanılır.
- Kurulum paketi şu anda kod imzasızdır (Windows SmartScreen uyarısı verebilir).
- Fiziksel konuşmalı mikrofon testi ve temiz makine kurulum doğrulaması manuel kabul adımlarıdır.

## Raporlar ve Belgeler

- [Sprint 3.1 Raporu](docs/SPRINT_3_1_IMPLEMENTATION_REPORT.md) · [Sprint 3.2 Raporu](docs/SPRINT_3_2_IMPLEMENTATION_REPORT.md) · [Sprint 4B Raporu](docs/SPRINT_4B_IMPLEMENTATION_REPORT.md) · [Sprint 5 Raporu](docs/SPRINT_5_IMPLEMENTATION_REPORT.md) · [Sprint 6A Denetim Raporu](docs/SPRINT_6A_TECHNICAL_AUDIT_REPORT.md) · [Sprint 6G QA Raporu](docs/SPRINT_6G_FULL_APPLICATION_QA_REPORT.md)
