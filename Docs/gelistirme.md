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
- YouTube kalite çözümlemesi için ayrı bir akış var. Diğer sitelerde bulunan HLS/DASH adresi yt-dlp’nin genel çözümleyicisine gidiyor. Yayını inceleme çağrısı adresi ve MIME türünü taşıyor. Tarayıcıda çalışan bir kaynak masaüstünde `403` verirse, eksik `Referer` araştırılacak nedenlerden biri. [Masaüstü köprüsü](Biyom.NativeHost/Program.cs) · [Medya çözümleyicisi](Biyom.Bridge/YoutubeTools.cs)

## Önerilen geliştirme sırası

1. [ ] **Kalite listesini kaynaktan çıkar.** HLS ana listesinden ve DASH manifestinden kalite ve ses seçeneklerini **İndir** menüsünde göster. Doğrudan oynatıcıda mevcut `<source>` adreslerini topla. Yalnızca seçili kalitesi görünür olan oynatıcılarda, yeni kaynaklar geldikçe menüyü güncelle. Çözünürlük bilgisi doğrulanabiliyorsa göster.
2. [ ] **Tam dosyayı ve yayın parçasını ayır.** Birlikte değerlendirilecek ipuçları arasında URL, `Content-Type`, `Content-Disposition`, toplam boyut ve oynatıcıyla eşleşme bulunuyor. Belirsiz adaylarda sınırlı içerik doğrulamasını değerlendir. İlk testler uzantısız MP4, genel MIME ile gelen manifest, `206 Partial Content` ile oynatılan tam MP4 ve `video/mp4` görünen tek CMAF segmentini kapsasın.
3. [ ] **HLS ve DASH’i araç çubuğunda da göster.** Oynatıcı üstüne düğme yerleştirilemeyen sayfalarda Biyom simgesinden kalite listesine erişilebilsin. Kaynağı sekme, çerçeve ve belge bilgisiyle ilişkilendir. Aynı sayfadaki birden fazla video ve reklamla karışma durumlarını test et.
4. [ ] **Bulunan kaynağın indirilememesini ayrı teşhis et.** Algılama, kalite çözümleme ve indirme hataları için ayrı durum mesajları göster. `403` vakasında önce oynatıcının ve masaüstü uygulamasının isteklerini karşılaştır. Gerektiği doğrulanırsa, seçilen kaynak için gerekli `Referer` gibi bilgilerin kullanımını incele. Süresi dolmuş adres ve DRM koruması için anlaşılır durum mesajları göster.

İlk geliştirme turunda aynı video üzerinde **ana listeden kalite çıkarma** ve **yayın parçalarının tam dosya olarak listelenmesini önleme** birlikte doğrulanabilir. Siteye özgü nedenleri, sorun gözlenen bir sayfanın ağ istekleriyle teyit etmek gerekir.
