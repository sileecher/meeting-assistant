# Meeting Assistant temel mimarisi

Windows masaüstü uygulaması, toplantı kaydından konuşmacı etiketli bir transkript ve Türkçe ile İngilizce bir rapor taslağı üretir. Çalışma zamanı .NET 10 LTS ve WPF, yerel veri deposu SQLite WAL'dır.

## Kayıttan rapora

```mermaid
flowchart LR
    Capture["Mikrofon ve uygulama sesi"] --> PCM["Yerel PCM ve kanal bilgisi"]
    Import["Ses dosyası"] --> Audio["STT için ses kopyası"]
    PCM --> Audio
    Audio --> STT["Soniox async STT"]
    STT --> SQLite["Kanal sonuçları ve nihai transkript"]
    SQLite --> Review["Örnek dinleme ve konuşmacı incelemesi"]
    Review --> Report["Türkçe ve İngilizce rapor taslağı"]
    SQLite --> Export["Tam transkript"]
    Report --> Export
```

- Çevrimiçi bir toplantıda Process Loopback uygulama sesini, WASAPI mikrofonu ayrı dosyalara kaydeder. Uzak katılımcıların kendi aralarında üst üste konuşmaları tek bir kanala gelir. Tarayıcıda hedef süreç ağacındaki diğer sekmeler de duyulabilir. Yerel odada birden fazla kişi varsa hibrit oda seçeneği yerel kanalda da konuşmacı ayrımı açar.
- PCM ve kanal bilgisi kayıt başında oluşturulur. Her kanal, oturum başlangıcına göre ilk sesi ve kesintileri zaman çizelgesinde tutar. Process Loopback paket zamanını, mikrofon NAudio geri çağrısının zamanını kullanır. Uzun kayıtlarda fiziksel cihaz saatlerinin kayması için gerçek cihaz testi gerekir.
- Kayıt kesilirse bir sonraki açılış, diske ulaşmış tam PCM örneklerini kurtarabilir. Disk tamponunda kalmış ses kaybolabilir. Kodlanan M4A ancak kodlama tamamlanınca nihai dosya adına taşınır.
- Soniox ve OpenAI ayrı aşamalardır. Soniox anahtarı transkript için yeterlidir. Rapor hatası transkripti korur. STT işleri ve dönen tokenlar ayrı kanallar için SQLite'a kaydedilir. Uzak iş ve ses dosyası, sonuç yerelde saklandıktan sonra silinir. Geçici silme hataları sonraki denemeye bırakılır.
- Otomatik rapor ayarı kapatıldığında akış transkriptte bekler. Kullanıcı arka plan seslerini işaretledikten sonra **Analiz / Rapor** düğmesiyle taslağı oluşturabilir.
- Dosya içe aktarma ve canlı kayıt, ayarlanan toplantı süresi sınırını kullanır. Canlı altyazı yeni kurulumda isteğe bağlıdır. Canlı altyazı ve sonradan üretilen STT satırları ayrı saklanır. Nihai kaynak seçildiğinde ekran, dışa aktarma ve AI girdisi yalnızca o transkripti kullanır.

## Arka plan sesi ve konuşmacı incelemesi

- Arka plan uğultusunda önce yakın mikrofon, kulaklık ve ayrı uygulama kanalı kullanılır. İsteğe bağlı 80 Hz high-pass filtresi yalnızca STT kopyasına uygulanır. Canlı Silero VAD seçeneği sessizlik göndermeyi azaltır. Konuşan bir arka plan kişisi ile kısa bir itirazı VAD ayırt edemez.
- Konuşma olarak çözülen satır zaman damgasıyla tutulur. Kısa konuşmacı ve belirsiz etiket otomatik olarak incelemeye işaretlenir. Kısa onaylar ve itirazlar rapora dahil edilmeye devam eder. Dolgular ve kullanıcının rapor dışında bıraktığı kişi veya satırlar görünümde gizlenebilir. Markdown ve JSON transkriptleri bu satırları saklar.
- Konuşmacı paneli aynı toplantıdan bir örnek dinletir. Kullanıcı adı doğrulayabilir, ayrı çıkan iki etiketi seçtiği hedefte birleştirebilir veya bir sesi rapor dışında bırakabilir.
- İsteğe bağlı kimlik tanıma sonraki bir özellik olabilir. Önce konuşmacı bölümleri bulunur, ardından açıkça verilen referans klipleriyle eşleşme önerilir. Karışık veya düşük güvenli sonuçlar belirsiz kalır. Şu anki temel sürüm, referans olarak toplantının kendi ses örneğini ve elle doğrulamayı kullanır.

## Rapor ve kanıt

Tek bir yapılandırılmış rapor taslağı, aynı başlıkları iki dilde sunar. Karar, görüş, ayrışma, görev ve açık sorular mevcut transkript satırından kelimesi kelimesine alıntılanır. Görevlerde sorumlu ve tarih iki dil için ortak alanlardır. Uygulama alıntıyı satırla karşılaştırır, bilinen bazı tarih uyuşmazlıklarını işaretler ve rapor üretildikten sonra transkript değişmişse uyarır. Kanıtlar ekranından ilgili ses konumuna gidilebilir. Alıntı eşleşmesi raporun yorumunu tek başına doğrulamadığı için rapor taslak olarak sunulur.

Yerel ses dosyaları ve SQLite kayıtları kullanıcı veri klasöründe durur. Soniox ses kopyasını, OpenAI rapora dahil edilen konuşma metnini işler. API anahtarları Windows DPAPI ile saklanır.

## Çalıştırma ve doğrulama

- Windows ve .NET 10 SDK ile `Start-MeetingAssistant.cmd` uygulamayı derleyip açar.
- Ayarlar ekranından Soniox ve OpenAI anahtarları ayrı ayrı eklenebilir. Kayıt ve yerel oynatma için anahtar gerekmez.
- `dotnet test MeetingAssistant.sln -c Release` sentetik ses, SQLite ve sağlayıcı yerine kontrollü yanıtlar kullanan senaryoları çalıştırır. Gerçek toplantılarda Türkçe, İngilizce ve karma dil, uzaktan söz kesme, arka plan konuşması ve cihaz geçişi ayrıca ölçülmelidir.
