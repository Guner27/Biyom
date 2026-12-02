# Biyom’da video algılamayı geliştirme

Bazı sitelerde **İndir** menüsü MP4 adreslerini ve birden fazla kaliteyi gösteriyor. Bazı sitelerde yalnızca tek kaynak çıkıyor, menü boş kalıyor veya bulunan kaynak masaüstünde açılamıyor. Bu not, geliştirmeye döndüğümüzde bu belirtileri ayrı ayrı incelemek için hazırlandı.

## Video nasıl bulunuyor ve MP4 olarak kaydediliyor?

Doğrudan medya oynatan bir site, `<video>` veya `<source>` üzerinden tamamı indirilebilir bir dosya adresi verebilir. Adaptif oynatıcılarda JavaScript, görüntü ve ses parçalarını arka planda yükler ve tarayıcının Media Source Extensions (MSE) arayüzüne verir. Oynatıcıda görülen `blob:` adresi bu yerel medya kaynağını işaret edebilir.

HLS ana listesi (`.m3u8`) veya DASH manifesti (`.mpd`) mevcutsa kalite seçenekleri oradan okunabilir. Ana HLS listesi birden fazla kaliteyi içerebilir. Tek kaliteye ait HLS listesi, o kalitenin parçalarını tarif eder. Biyom seçilen görüntü ve ses akışlarını indirebilir ve codec’ler MP4 ile uyumluysa FFmpeg ile yeniden kodlamadan tek bir MP4 oluşturabilir. [W3C MSE](https://www.w3.org/TR/media-source-2/) · [HLS ana liste biçimi](https://www.rfc-editor.org/rfc/rfc8216.html#section-4.3.4.2) · [DASH-IF](https://dashif.org/Guidelines-TimingModel/#structure-of-a-dash-presentation) · [FFmpeg Streamcopy](https://ffmpeg.org/ffmpeg.html#Streamcopy)

## İncelenen araçlar

| Araç | Doğrulanan yaklaşım |
| --- | --- |
| **Internet Download Manager** | Oynatıcı medya isteğini gönderince IDM bunu kaydedip indirme panelini gösterir. Bazı durumlarda oynatmayı başlatmak veya kaliteyi değiştirmek gerekir. Tonec’in açık belgeleri akışı anlatıyor. Oynatıcıyla isteği eşleştirmek için kullanılan iç kurallar bu belgelerde açıklanmıyor. Sürüm notlarında eksik kalite seçenekleri, parçaların tam video gibi listelenmesi ve görünmeyen panel için düzeltmeler var. [IDM yardım](https://www.internetdownloadmanager.com/register/new_faq/functions20.html) · [Sürüm notları](https://www.internetdownloadmanager.com/news.html) |
| **Video DownloadHelper** | `webRequest` ve `webNavigation` ile doğrudan medya, HLS ve DASH isteklerini izler. Bazı sitelerde oynatıcıyı bulmak için yardımcı betikler kullanır. V10, tarayıcı önbelleğinden ve istek bağlamından yararlanabilir. Medya birleştirme işlemi tarayıcı içinde yapılır. [Tarayıcı izinleri ve işleme](https://downloadhelper.net/privacy) · [V10 belgeleri](https://help.downloadhelper.net/article/21-about-v10) |
| **Xtreme Download Manager** | XDM 9 uzantısı oynatıcının yüklediği kaynakları izleyip masaüstü uygulamasına aktarır. Ana liste varsa çözünürlük ve ses seçeneklerini oradan okur. Bazı videolarda yeni kalite, oynatıcı o akışı yükledikten sonra listelenir. Masaüstü uygulaması segmentleri indirip birleştirir. [Video rehberi](https://xtremedownloadmanager.com/guide/download-streaming-video/) · [Geliştirici deposu](https://github.com/subhra74/xdm) |
| **AB Download Manager** | Doğrudan medya yanıtları ve `.m3u8` istekleri için ayrı algılama yolları var. Doğrudan dosya için `Content-Disposition`, URL ve `Content-Type` değerlendirilir. HLS ana listesinden çözünürlük, bit hızı ve FPS çıkarılır. İncelenen HLS işleme kodu, şifrelenmemiş ve `.ts` segmentli akışları işler. [İstek yakalama kodu](https://github.com/amir1376/ab-download-manager-browser-integration/blob/master/src/linkgrabber/DownloadLinkInterceptor.ts#L280) · [HLS işleme kodu](https://github.com/amir1376/ab-download-manager-browser-integration/blob/master/src/media/MediaOnTab.ts#L145) |

## Biyom’da doğrulanan durum

- Uzantı ağ yanıtlarını izliyor. Uygun MP4, WebM, Ogg ve MKV dosyalarını URL veya MIME türünden, HLS ve DASH kaynaklarını URL veya bilinen manifest MIME türünden tanıyor. Yerel örnekte uzantısız bir MP4, `video/mp4` ile algılandı. `application/octet-stream` ile aynı adres kaçtı. `video/mp4` olarak dönen bir CMAF segmenti de tam dosya adayı olarak kabul edildi. [Medya sınıflandırması](Eklenti/media.js)
- Oynatıcı üstündeki menü seçili `currentSrc` ve aynı belge ve çerçevede gözlenen kaynaklarla başlıyor. Diğer `<source>` adresleri topluca alınmıyor. Araç çubuğundaki kaynak listesi HLS ve DASH kayıtlarını filtreliyor. [Oynatıcı menüsü](Eklenti/content.js) · [Ağ gözlemi ve araç çubuğu listesi](Eklenti/background.js)
- YouTube için sayfa bazlı kalite çözümleme kullanılır. Diğer sitelerde HLS/DASH kaliteleri için Biyom önce manifesti inceler ve gerektiğinde yt-dlp’ye başvurur. Aşağıdaki yerel motor bölümü hangi yayınların yt-dlp gerektirmediğini açıklar.

## Önerilen geliştirme sırası

1. [ ] **Kalite listesini kaynaktan çıkar.** HLS ana listesinden ve DASH manifestinden kalite ve ses seçeneklerini **İndir** menüsünde göster. Doğrudan oynatıcıda mevcut `<source>` adreslerini topla. Yalnızca seçili kalitesi görünür olan oynatıcılarda, yeni kaynaklar geldikçe menüyü güncelle. Çözünürlük bilgisi doğrulanabiliyorsa göster.
2. [ ] **Tam dosyayı ve yayın parçasını ayır.** Birlikte değerlendirilecek ipuçları arasında URL, `Content-Type`, `Content-Disposition`, toplam boyut ve oynatıcıyla eşleşme bulunuyor. Belirsiz adaylarda sınırlı içerik doğrulamasını değerlendir. İlk testler uzantısız MP4, genel MIME ile gelen manifest, `206 Partial Content` ile oynatılan tam MP4 ve `video/mp4` görünen tek CMAF segmentini kapsasın.
3. [ ] **HLS ve DASH’i araç çubuğunda da göster.** Oynatıcı üstüne düğme yerleştirilemeyen sayfalarda Biyom simgesinden kalite listesine erişilebilsin. Kaynağı sekme, çerçeve ve belge bilgisiyle ilişkilendir. Aynı sayfadaki birden fazla video ve reklamla karışma durumlarını test et.
4. [ ] **Bulunan kaynağın indirilememesini ayrı teşhis et.** Algılama, kalite çözümleme ve indirme hataları için ayrı durum mesajları göster. `403` vakasında önce oynatıcının ve masaüstü uygulamasının isteklerini karşılaştır. Gerektiği doğrulanırsa, seçilen kaynak için gerekli `Referer` gibi bilgilerin kullanımını incele. Süresi dolmuş adres ve DRM koruması için anlaşılır durum mesajları göster.

İlk geliştirme turunda aynı video üzerinde **ana listeden kalite çıkarma** ve **yayın parçalarının tam dosya olarak listelenmesini önleme** birlikte doğrulanabilir. Siteye özgü nedenleri, sorun gözlenen bir sayfanın ağ istekleriyle teyit etmek gerekir.


## yt-dlp olmadan akış indirme

Biyom daha önce HLS kalitelerini tarayıcıda okuyabiliyordu. Kart seçildiğinde yerel köprü, seçilen ses ve görüntü adreslerini yt-dlp’nin format kimliklerine çevirmek zorundaydı. DASH çözümleme ve indirme de yt-dlp’ye bağlıydı.

| Araç | Doğrulanan yaklaşım |
| --- | --- |
| IDM | Sürüm notları TS sunan sitelerde MP4 çıktısını, TS indirme düzeltmelerini ve MP4’e geçişte ses-görüntü eşitleme sorunlarının giderildiğini doğruluyor. Parça kuyruğu ve devam algoritması yayımlanmıyor. [IDM sürüm notları](https://www.internetdownloadmanager.com/news.html) |
| Video DownloadHelper | V10, HLS/DASH’ı yeniden oluşturulacak medya olarak işler. Tarayıcı önbelleğinden ve istek bağlamından yararlanabilir. Eski CoApp FFmpeg içeriyordu. [V10 belgeleri](https://help.downloadhelper.net/article/21-about-v10) · [Akış indirme](https://help.downloadhelper.net/article/29-non-premium-restrictions) · [CoApp kaynak kodu](https://github.com/aclap-dev/vdhcoapp) |
| AB Download Manager | Tarayıcı uzantısı şifresiz HLS’yi tanır. Masaüstü sürüm notlarında HLS parçalarının birleştirilmesine ilişkin düzeltmeler bulunur. DASH desteği yayımlanmış bir yetenek olarak doğrulanamadı. [Uzantı sürümleri](https://github.com/amir1376/ab-download-manager-browser-integration/releases) · [Masaüstü sürüm notları](https://github.com/amir1376/ab-download-manager/blob/master/CHANGELOG.md) |
| Mister Download Manager | Düz dosya, gözlenen HLS/DASH kaynağı ve sayfa adresi için farklı yollar kullanır. Sayfa çözümlemek için yt-dlp, birleştirme için FFmpeg çalıştırır. Tek oynatıcı varsa sayfada açıkça belirtilen manifesti de değerlendirebilir. [Tarayıcı entegrasyonu](https://github.com/anefzaoui/misterdownloadmanager/blob/main/docs/browser-integration.md) · [Mimari](https://github.com/anefzaoui/misterdownloadmanager/blob/main/docs/ARCHITECTURE.md) |
| N_m3u8DL-RE ve Streamlink | N_m3u8DL-RE beklenen parça sayısını denetler ve HLS, DASH, Smooth Streaming destekler. Streamlink eşzamanlı indirme sayısını ve parça başına yeniden denemeyi sınırlar. [N_m3u8DL-RE](https://github.com/nilaoda/N_m3u8DL-RE/blob/main/README.en.md) · [Streamlink seçenekleri](https://streamlink.github.io/cli.html#stream-transport-options) |

### Biyom’daki yerel motor

- Şifresiz, sonlu HLS’te TS ve parçalı MP4 okunur. Başlangıç parçası, bayt aralığı, ayrı ses listesi ve zaman çizelgesi korunur. DASH tarafında tek dönemli, sabit ve parçalı MP4 kullanan uygun **SegmentTemplate** ve **SegmentList** düzenleri işlenir. [HLS standardı](https://www.rfc-editor.org/rfc/rfc8216) · [DASH-IF zamanlama modeli](https://dashif.org/Guidelines-TimingModel/)
- İndirilecek parçalar sunucunun manifestinden gelir. Bir görev en çok sekiz bağlantı kullanır ve daha düşük genel, site veya dosya sınırlarına uyar. Geçici ağ hatalarında parça yeniden denenir. Aynı manifestle devam ederken bitmiş parçalar tekrar istenmez. Manifest değişirse eski ve yeni düzenin parçaları karıştırılmaz.
- FFmpeg yereldeki parçaları okur ve uyumlu ses ile görüntüyü yeniden kodlamadan MP4 veya MKV’ye birleştirir. Eksiksiz parça listesi ve başarılı birleştirme tamamlanma koşuludur. Canlı yayın ve şifreli içerik yerel motor kapsamı dışındadır. [FFmpeg Streamcopy](https://ffmpeg.org/ffmpeg.html#Streamcopy)
- Yerel motorun çözemediği manifest düzenleri için mevcut yt-dlp çözümleme yolu kullanılabilir. Panel her iki yolun seçeneklerini ortak kartlarda sunar.

### Diğer yayın biçimleri

- **CMAF / fMP4.** CMAF parçalı medya biçimidir ve parçalar HLS ya da DASH üzerinden sunulabilir. Tekil parçaların tam video sanılmasını önlemek için algılama tarafında başlangıç parçası, manifest ve oynatıcı ilişkisi doğrulanabilir. [CMAF ve HLS/DASH ilişkisi](https://lists.w3.org/Archives/Public/public-web-and-tv/2018Jun/att-0016/WAVE-CMAF_-_Draft_A.pdf)
- **Smooth Streaming.** Bir ISM manifesti gözlenirse ayrı bir çözümleyici ortak parça kuyruğuna bağlanabilir. [Microsoft Smooth Streaming belirtimi](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-sstr/) · [N_m3u8DL-RE](https://github.com/nilaoda/N_m3u8DL-RE)
- **MSE ve blob adresleri.** Blob adresi oynatıcının bellekteki kaynağı olabilir. Doğrulanabilir manifest veya özgün medya isteklerini aynı sekme, belge ve oynatıcıyla eşleştirmek gerekir. [W3C Media Source Extensions](https://www.w3.org/TR/media-source-2/)
- **Canlı HLS/DASH ve gerçek zamanlı medya.** Canlı HLS/DASH için ayrı bir kayıt görevi, kayan yayın penceresini ve durdurunca oluşan dosyayı yönetebilir. WebRTC, sonlu HTTP parça listesi sunmadığı için farklı bir kayıt modeline ihtiyaç duyar. [HLS standardı](https://www.rfc-editor.org/rfc/rfc8216) · [DASH-IF dinamik yayın modeli](https://dashif.org/Guidelines-TimingModel/#dynamic-presentations) · [W3C WebRTC](https://www.w3.org/TR/webrtc/)


## Opera ve Edge’de doğrulama

- **HLS.** hls.js demosu Mux’un Big Buck Bunny örneğini açar. Kısa bir deneme için 184p seçilebilir. [HLS oynatıcısı](https://hlsjs.video-dev.org/demo/) · [Mux test akışı](https://test-streams.mux.dev/x36xhzz/x36xhzz.m3u8)
- **DASH.** DASH-IF örneği Akamai Big Buck Bunny akışını açar. Kısa bir deneme için 180p seçilebilir. [DASH oynatıcısı](https://reference.dashif.org/dash.js/latest/samples/getting-started/load-with-url-params.html) · [Akamai test akışı](https://dash.akamaized.net/akamai/bbb_30fps/bbb_30fps.mpd)
- **Unified Streaming.** Ana sayfa ve özellik kataloğu ilk açılışta oynatıcı ve manifest isteği oluşturmuyor. Tears of Steel örneği, DASH-IF referans oynatıcısına verilince ayrı bir test olarak kullanılabilir. [Unified Tears of Steel manifesti](https://demo.unified-streaming.com/k8s/features/stable/video/tears-of-steel/tears-of-steel.ism/.mpd) · [DASH-IF referans oynatıcısı](https://reference.dashif.org/dash.js/latest/samples/dash-if-reference-player/index.html)
- **İndirme motoru.** Kartın kahverengi sağ kenarı Biyom yolunu, hızlı HLS kartlarında Biyom önceliğini gösterir. Açıklama araç ipucunda, indirmeyi gerçekten yapan motor ise masaüstü ilerleme penceresinde görünür. Erişilebilir ve desteklenen bir manifest bulunduğunda yerel yol, sitenin yt-dlp listesinde bulunmasından bağımsız olarak kullanılabilir. [yt-dlp’nin destek açıklaması](https://github.com/yt-dlp/yt-dlp/blob/master/supportedsites.md)
- **Kaynak kalitesi.** HLS ana listesinde çözünürlük isteğe bağlıdır. Doğrudan dosyada oynatıcı ile adres eşleşirse videonun gerçek piksel yüksekliği kullanılır. HLS ve DASH için manifestte yükseklik yoksa Biyom, uygun kaynakta küçük bir TS örneğini veya başlangıç parçasını ffprobe ile ölçer. Tek kaliteye ait bağımsız oynatma listesinde diğer varyantlar yer almayabilir. [HLS ana liste tanımı](https://www.rfc-editor.org/rfc/rfc8216#section-4.3.4.2) · [ffprobe belgeleri](https://ffmpeg.org/ffprobe.html)
- **Tahmini boyut ve süre.** Toplam boyut bilinmiyorsa tamamlanan parçalardan ses ve görüntü için ayrı tahmin yapılır. Tahmini boyut ilerleme penceresinde **Tahmini**, tahmini kalan süre **≈** ile gösterilir. Kesin boyut geldiğinde doğrudan kullanılır.
