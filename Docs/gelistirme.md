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

- Uzantı MP4, WebM, Ogg ve MKV dosyaları için URL, MIME ve sunucunun bildirdiği dosya adını birlikte değerlendirir. HLS ve DASH listeleri de bu sinyallerden tanınır. Uygun belirsiz yanıtlarda en çok 4 KiB incelenir ve doğrulanan tek CMAF parçaları kart oluşturmaz. [Medya sınıflandırması](../Eklenti/media.js) · [ISO BMFF medya segmentleri](https://www.w3.org/TR/mse-byte-stream-format-isobmff/)
- Oynatıcı menüsü seçili `currentSrc` ile aynı videonun `<source>` seçeneklerini kullanır. Birden fazla oynatıcı olup ağ kaynağı belirli bir videoyla ilişkilendirilemezse kaynak sekmenin araç çubuğu listesinden erişilebilir. [Oynatıcı menüsü](../Eklenti/content.js) · [Ağ gözlemi ve araç çubuğu listesi](../Eklenti/background.js)
- YouTube için sayfa bazlı kalite çözümleme kullanılır. Diğer sitelerde HLS/DASH kaliteleri için Biyom önce manifesti inceler ve gerektiğinde yt-dlp’ye başvurur. Aşağıdaki yerel motor bölümü hangi yayınların yt-dlp gerektirmediğini açıklar.

## Önerilen geliştirme sırası

1. [x] **Kalite listesini kaynaktan çıkar.** HLS ana listesi ve DASH manifestinden kalite ve ses seçenekleri okunur. Oynatıcının ilan ettiği doğrudan `<source>` seçenekleri ve eşleşen yeni ağ kaynakları, açık panelde sayfa yenilemeden güncellenir. Çözünürlük adresle eşleşen oynatıcıdan, manifestten veya desteklenen medya örneğinden alınır.
2. [x] **Tam dosyayı ve yayın parçasını ayır.** URL, `Content-Type` ve `Content-Disposition` birlikte değerlendirilir. `206 Partial Content` yanıtında tam boyut, geçerli `Content-Range` üzerinden alınır. Sınırlı içerik örneği HLS/DASH listelerini ve ayrı CMAF parçalarını ayırmaya yardımcı olur. Uzantısız MP4, genel MIME ile gelen manifest, tam MP4’ün 206 yanıtı ve tek CMAF segmenti testlerle doğrulanır.
3. [x] **HLS ve DASH’i araç çubuğunda da göster.** HLS/DASH kalite seçenekleri Biyom simgesinden açılan listede bulunur. Kaynak sekme, çerçeve ve belgeye bağlı kalır. Birden fazla video olduğunda, ilişkilendirilemeyen ağ kaynağı tek bir oynatıcıya atanmaz. Doğrulanmış eşleşmeler araç çubuğunda öne çıkar.
4. [x] **Bulunan kaynağın indirilememesini ayrı teşhis et.** Kaynak bulunamadığında, yayın listesi çözülemediğinde ve indirme sunucu tarafından reddedildiğinde ayrı mesajlar gösterilir. MP4’te yalnızca aynı belge ve adres için gözlenen başarılı isteğin `Referer` başlığı aktarılır. HTTP 403, süresi dolan adres ve şifreli/DRM korumalı yayınlar için doğrudan hata açıklaması verilir.

Bu bölümdeki dört madde tamamlandı. Canlı yayın kayıtları ve diğer protokol sağlayıcıları, aşağıdaki **Yeni protokoller ve geliştirme sırası** bölümünde izlenir.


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
- FFmpeg yereldeki parçaları okur ve uyumlu ses ile görüntüyü yeniden kodlamadan MP4 veya MKV’ye birleştirir. Eksiksiz parça listesi ve başarılı birleştirme tamamlanma koşuludur. Sonlu indirme ve canlı kayıt ayrı işlerdir. Korumalı içerik bu yolların kapsamı dışındadır. [FFmpeg Streamcopy](https://ffmpeg.org/ffmpeg.html#Streamcopy)
- Yerel motorun çözemediği manifest düzenleri için mevcut yt-dlp çözümleme yolu kullanılabilir. Panel her iki yolun seçeneklerini ortak kartlarda sunar.

### Diğer yayın biçimleri

- **CMAF / fMP4.** CMAF parçalı medya biçimidir ve parçalar HLS ya da DASH üzerinden sunulabilir. Tekil parçaların tam video sanılmasını önlemek için algılama tarafında başlangıç parçası, manifest ve oynatıcı ilişkisi doğrulanabilir. [CMAF ve HLS/DASH ilişkisi](https://lists.w3.org/Archives/Public/public-web-and-tv/2018Jun/att-0016/WAVE-CMAF_-_Draft_A.pdf)
- **Smooth Streaming.** Bir ISM manifesti gözlenirse ayrı bir çözümleyici ortak parça kuyruğuna bağlanabilir. [Microsoft Smooth Streaming belirtimi](https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-sstr/) · [N_m3u8DL-RE](https://github.com/nilaoda/N_m3u8DL-RE)
- **MSE ve blob adresleri.** Blob adresi oynatıcının bellekteki kaynağı olabilir. Doğrulanabilir manifest veya özgün medya isteklerini aynı sekme, belge ve oynatıcıyla eşleştirmek gerekir. [W3C Media Source Extensions](https://www.w3.org/TR/media-source-2/)
- **Canlı HLS/DASH ve gerçek zamanlı medya.** Canlı HLS/DASH için ayrı bir kayıt görevi, kayan yayın penceresini ve durdurunca oluşan dosyayı yönetebilir. WebRTC, sonlu HTTP parça listesi sunmadığı için farklı bir kayıt modeline ihtiyaç duyar. [HLS standardı](https://www.rfc-editor.org/rfc/rfc8216) · [DASH-IF dinamik yayın modeli](https://dashif.org/Guidelines-TimingModel/#dynamic-presentations) · [W3C WebRTC](https://www.w3.org/TR/webrtc/)


### Yeni protokoller ve geliştirme sırası

| Protokol | Biyom’daki yol |
| --- | --- |
| RTMP, RTMPS, SRT | **Bağlantı Ekle** üzerinden verilen doğrudan video adresi için süreli MKV kaydı. Biyom FFmpeg’in RTMP/RTMPS ve SRT alıcılarını kullanır, görüntü ve mevcut sesleri yeniden kodlamadan kaydeder ve süreyi FFprobe ile doğrular. RTMPS sertifikası doğrulanır. SRT istemci bağlantısı ve MPEG-TS desteklenir. URL’deki `mode=caller`, `streamid` ve `latency` seçenekleri kabul edilir. Eksik kayıt tamamlandı sayılmaz. [FFmpeg protokol belgeleri](https://ffmpeg.org/ffmpeg-protocols.html) |
| LL-HLS | Biyom kayan pencerede yayımlanmış tam segmentleri kaydeder. Tam segment sunan LL-HLS listelerinde de bu yol kullanılabilir. Daha düşük gecikme için kısmi segmentlerin, delta listelerinin ve beklemeli liste yenilemesinin takibi ayrı bir aşamadır. Bir parçayla onu kapsayan tam segment iki kez yazılmamalı. [Apple LL-HLS belgeleri](https://developer.apple.com/documentation/http-live-streaming/enabling-low-latency-http-live-streaming-hls) |
| LL-DASH | Canlı MPD yenilenmeli ve yayın saati ile DVR penceresi izlenmeli. Başlangıçta tamamlanmış segmentleri mevcut DASH çözümleyicisine bağlamak, sonraki aşamada `availabilityTimeOffset` ve `availabilityTimeComplete` bilgileriyle tam CMAF kutularını yayın sırasında almak mümkün. [DASH-IF oynatıcı belgeleri](https://dashif.org/dash.js/pages/usage/low-latency.html) · [DASH-IF zamanlama modeli](https://dashif.org/Guidelines-TimingModel/) |
| WebRTC | Kullanıcının tarayıcıda açıkça başlattığı oynatıcı kaydı veya yayıncının sunduğu WHEP adresinden bağlantı kurulması ayrı işler. Genel WebRTC oturumunun sinyalleşmesi siteye bağlıdır. Tarayıcı yolu için oynatıcının mevcut ses ve görüntü izleri kaydedilebilir. [W3C MediaStream Recording](https://www.w3.org/TR/mediastream-recording/) · [IETF WHEP taslağı](https://datatracker.ietf.org/doc/html/draft-ietf-wish-whep) |
| MoQ | Yayıncıyla uyumlu bir abonelik protokolü sürümü, akış kataloğu ve medya paketleme biçimi seçilmeli. Bir yayıncı ve istemci birlikte doğrulandıktan sonra izler yerel dosyaya yazılabilir. [IETF MoQ Transport çalışma belgesi](https://datatracker.ietf.org/doc/draft-ietf-moq-transport/) |
| MSS | `SmoothStreamingMedia` manifestindeki `StreamIndex`, kalite ve parça zamanlamasını çözümleyip uyumlu başlangıç verisini hazırlamak gerekir. Şifresiz isteğe bağlı bir örnekle N_m3u8DL-RE entegrasyonu veya yerel çözümleyici değerlendirilebilir. [Microsoft MSS manifesti](https://learn.microsoft.com/en-us/previous-versions/iis/smooth-streaming-client/iis-smooth-streaming-client-manifest-format) · [N_m3u8DL-RE](https://github.com/nilaoda/N_m3u8DL-RE) |
| HDS | `.f4m` ve bootstrap bilgisini çözümleyen, parçaları doğru sırada yeniden paketleyen ayrı bir sağlayıcı gerekir. FFmpeg’in `hds` bileşeni çıktı üretir. İlk destek, doğrulanabilir bir şifresiz test yayınına göre değerlendirilir. [Adobe HDS](https://helpx.adobe.com/primetime/psdk/dhls/PSDKs/psdk_glossary.html) · [FFmpeg HDS biçimi](https://ffmpeg.org/ffmpeg-formats.html#hds) |

### Canlı HLS kayıt yöntemlerinin karşılaştırması

| Araç | Biyom için çıkarım |
| --- | --- |
| Streamlink | Kayan listede canlı ucun birkaç parça gerisinden başlar. Varsayılan gecikme payı üç segmenttir. Manifest tekrarları ve eşzamanlı indirmeler yapılandırılabilir. Kısa bir tampon, henüz yayımlanmamış parçaları beklemeden başlangıç ve kalan parça penceresi için denge sağlar. [Streamlink HLS seçenekleri](https://streamlink.github.io/cli.html#hls-options) |
| yt-dlp | Yerel HLS yükleyicisi, kaynak canlı olarak işaretlendiyse FFmpeg yoluna geçer. FFmpeg ile kayıt geniş kapsam sağlar. Biyom’un kendi parça denetimi, bağlantı sınırları, sıra kontrolü ve eksik çıktıyı yayımlamama davranışı mevcut HTTP yoluyla korunabilir. [yt-dlp HLS kaynak kodu](https://github.com/yt-dlp/yt-dlp/blob/master/yt_dlp/downloader/hls.py) |
| N_m3u8DL-RE | Süreli canlı kayıt, anlık birleştirme ve VOD gibi kaydetme seçenekleri sunar. Biyom süre sınırını kullanır ve tam segmentleri doğruladıktan sonra bir kez birleştirir. [N_m3u8DL-RE kullanımı](https://github.com/nilaoda/N_m3u8DL-RE/blob/main/README.en.md) |

Biyom son iki tamamlanmış segmentten başlar. Yenilenen listelerde `EXT-X-MEDIA-SEQUENCE` ile ilerler ve aynı sırayı tekrar istemez. Dört bağlantıyı ve mevcut uygulama, site ve görev limitlerini aşmaz. Liste ilerlediğinde hedef parça süresini, ilerlemediğinde sürenin yarısını gözeterek yeniden sorgular. Kayan pencere beklenen sırayı geride bırakırsa veya yayın seçilen süreden önce biterse final dosyası yayımlanmaz. FFmpeg’e yalnızca yerel parçalar verilir ve MKV süresi yayımlamadan önce doğrulanır. [RFC 8216 oynatma listesi yenileme](https://www.rfc-editor.org/rfc/rfc8216#section-6.3.4)

## Opera ve Edge’de doğrulama

- **HLS.** hls.js demosu Mux’un Big Buck Bunny örneğini açar. Kısa bir deneme için 184p seçilebilir. [HLS oynatıcısı](https://hlsjs.video-dev.org/demo/) · [Mux test akışı](https://test-streams.mux.dev/x36xhzz/x36xhzz.m3u8)
- **DASH.** DASH-IF örneği Akamai Big Buck Bunny akışını açar. Kısa bir deneme için 180p seçilebilir. [DASH oynatıcısı](https://reference.dashif.org/dash.js/latest/samples/getting-started/load-with-url-params.html) · [Akamai test akışı](https://dash.akamaized.net/akamai/bbb_30fps/bbb_30fps.mpd)
- **Unified Streaming.** Ana sayfa ve özellik kataloğu ilk açılışta oynatıcı ve manifest isteği oluşturmuyor. Tears of Steel örneği, DASH-IF referans oynatıcısına verilince ayrı bir test olarak kullanılabilir. [Unified Tears of Steel manifesti](https://demo.unified-streaming.com/k8s/features/stable/video/tears-of-steel/tears-of-steel.ism/.mpd) · [DASH-IF referans oynatıcısı](https://reference.dashif.org/dash.js/latest/samples/dash-if-reference-player/index.html)
- **İndirme motoru.** Kartın kahverengi sağ kenarı Biyom yolunu, hızlı HLS kartlarında Biyom önceliğini gösterir. Açıklama araç ipucunda, indirmeyi gerçekten yapan motor ise masaüstü ilerleme penceresinde görünür. Erişilebilir ve desteklenen bir manifest bulunduğunda yerel yol, sitenin yt-dlp listesinde bulunmasından bağımsız olarak kullanılabilir. [yt-dlp’nin destek açıklaması](https://github.com/yt-dlp/yt-dlp/blob/master/supportedsites.md)
- **Kaynak kalitesi.** HLS ana listesinde çözünürlük isteğe bağlıdır. Doğrudan dosyada oynatıcı ile adres eşleşirse videonun gerçek piksel yüksekliği kullanılır. HLS ve DASH için manifestte yükseklik yoksa Biyom, uygun kaynakta küçük bir TS örneğini veya başlangıç parçasını ffprobe ile ölçer. Tek kaliteye ait bağımsız oynatma listesinde diğer varyantlar yer almayabilir. [HLS ana liste tanımı](https://www.rfc-editor.org/rfc/rfc8216#section-4.3.4.2) · [ffprobe belgeleri](https://ffmpeg.org/ffprobe.html)
- **Tahmini boyut ve süre.** Toplam boyut bilinmiyorsa tamamlanan parçalardan ses ve görüntü için ayrı tahmin yapılır. Tahmini boyut ilerleme penceresinde **Tahmini**, tahmini kalan süre **≈** ile gösterilir. Kesin boyut geldiğinde doğrudan kullanılır.
