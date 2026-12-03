# Biyom’un mevcut yetenekleri

Bu dosya, bir arayüz değişikliğinden sonra da kullanıcıların erişebilmesi gereken işlevleri kaydeder. Tamamlanan her yeni yeteneği kullanım yeri ve varsa ayarıyla birlikte buraya ekle. Geliştirme sırası [Plan.md](Plan.md) dosyasında tutulur.

## İndirme motoru ve güvenilirlik

| Yetenek | Mevcut davranış ve erişim |
| --- | --- |
| İndirme öncesi onay | **Bağlantı Ekle** ve tarayıcıdan gelen dosya, video veya ses seçimleri ilk açılışta öne gelen ayrı bir pencere açar. Dosya adı, URL, kategori, kayıt klasörü ve seçilen medya biçimi görülebilir. Tarayıcı URL’si metin olarak gösterilir ve kopyalanabilir. Pencere kullanıcı kararına kadar açık kalır. Yeni iş seçili kuyruğa veya Genel’e eklenir. |
| Kategoriye göre kayıt klasörü | Video, Müzik, Belge, Arşiv, Görüntü, APK, Program, Disk Kalıbı ve Diğer için klasörler vardır. Kayıt penceresinde dosya türüyle eşleşen kategori simgesiyle birlikte seçili açılır. Varsayılan olarak işaretli hatırlama kutusu, klasörü seçili kategorinin sonraki indirmeleri için kaydeder. Kutuyu kaldırınca seçilen klasör yalnızca o görev için kullanılır. |
| İndirme listesi | Dosya adı, boyut, durum, ilerleme, hız, listeye eklenme tarihi, kalan süre ve kuyruk simgesi görünür. Hız ve kalan süre yaklaşık saniyede bir, son beş saniyedeki veri miktarıyla güncellenir. Sütunlar sürüklenerek yeniden sıralanabilir. Dosya önizlemesi varsa tamamlanmış dosyanın küçük resmi, diğer durumlarda kategori simgesi gösterilir. Kuyruğun adı simgenin araç ipucunda okunur. Tümü, devam edenler, tamamlananlar ve durdurulanlar filtrelenebilir. Dosyanın klasörü ve varsa kaynak sayfası açılabilir. |
| Görev yönetimi | Seçili görevler duraklatılabilir, sürdürülebilir, iptal edilebilir veya listeden kaldırılabilir. Çoklu seçim desteklenir. |
| Otomatik yeniden deneme | Geçici bağlantı ve sunucu hataları beklemeli olarak yeniden denenir. Sunucunun `Retry-After` süresi dikkate alınır. |
| Güvenli devam etme | Kayıtlı ilerleme, kapanıştan veya kesintiden sonra sunucu doğrulayıcılarıyla kontrol edilir. Geçerli parçalar tekrar kullanılır. |
| Parçalı indirme | Uygun HTTP/HTTPS kaynaklarında eksik baytlar dosya, site ve uygulama bağlantı sınırlarına göre uzun aralıklara bölünür. Boşa çıkan bağlantı, etkin bir aralıkta yeterince veri kaldığında henüz başlanmamış son kısmın bir bölümünü devralır. Diskte doğrulanan bloklar HTTP aralıklarından bağımsızdır ve devamda tekrar kullanılabilir. Gerekirse motor tek bağlantıya döner. |
| Bütünlük, disk ve hata kontrolü | Disk alanı ve dosya uzunluğu kontrol edilir. Sunucu desteklenen bir özet sağlarsa doğrulanır. Yeni indirmelerin parçaları ve yayın kayıtları ayrı çalışma klasöründe tutulur. Hedef farklı diskteyse çalışma klasörü aynı hedef diskte açılır. Listeye kaydedilen tamamlanmış işin geçici dosyaları temizlenir. Duraklatılmış görevlerin parçaları devam için saklanır. Kullanıcı görev hatasını listede görebilir. Hata günlüğü hassas bağlantı bilgilerini içermez. |
| Süresi dolmuş bağlantıyı yenileme | Görevin sağ tık menüsünde **Bağlantıyı yenile…** ve **Tarayıcıdan yeni bağlantı bekle** bulunur. Aynı dosya doğrulanırsa ilerleme korunur. Baştan başlamak gerekiyorsa kullanıcıdan onay alınır. |

## Kuyruk ve ağ

| Yetenek | Mevcut davranış ve erişim |
| --- | --- |
| Gelişmiş kuyruk | **Kuyruk Ayarları** birden fazla kuyruk ve uygulama geneli ile kuyruk başına eşzamanlı dosya sınırı sunar. Seçili kuyruk başlatılabilir veya duraklatılabilir. Sağ tık menüsünden görevler başka kuyruğa taşınabilir, sıraları ve öncelikleri değiştirilebilir. |
| Kuyruk zamanlama | **Ayarlar → Kuyruk → Kuyruk Ayarları** üzerinden haftanın günleri, başlangıç, duruş ve bitiş bildirimi seçilir. Gece yarısını aşan programlar desteklenir. Elle durdurulan kuyruk tekrar başlatılana kadar bekler. |
| Hız ve bağlantı sınırları | **Ağ Sınırları** uygulama ve alan adı ayarlarını, dosya sağ tık menüsündeki **Bağlantı → Bu dosyanın ağ sınırları…** dosyaya özel ayarları açar. HTTP/HTTPS bağlantı sınırı 1–32 arasında seçilir. Hız için `0` sınırsızdır. |
| Toplu dosya ekleme | **Toplu Ekle** ekranına bağlantılar yapıştırılabilir, `.txt` dosyası açılabilir veya tarayıcıdan **Sayfadaki Dosyaları Seç…** kullanılabilir. Benzersiz bağlantılar arasından en fazla 100 dosya seçilip kuyruğa eklenebilir veya başlatılabilir. |

## Tarayıcı ve medya

| Yetenek | Mevcut davranış ve erişim |
| --- | --- |
| Oynatıcıda açılan altyazı | Tarayıcıda etkinleştirilen altyazı, aynı videoyla ilişkilendirilebilen tamamlanmış WebVTT, SRT veya TTML isteği bulunduğunda panelin altındaki **Altyazılar** bölümünde SRT olarak sunulur. |
| Gömülü altyazı | HLS ve DASH yayın listesinde kanal kimliğiyle bildirilen CEA-608/708 altyazıları **Altyazılar** altında ayrı SRT olarak sunulur. Medya araçları CCExtractor’ı kurar. Seçilen kanalda satır bulunamazsa çıktı yayımlanmaz. |
| Ayrı ses ve altyazı indirme | Biyom sağlayıcısının HLS/DASH için gösterdiği sesler MKA, altyazılar SRT olarak ayrı indirilebilir. Panelde Ses ve Altyazılar bölümlerinde listelenir. |
| Yayın sağlayıcısı seçimi | Aynı HLS veya DASH kaynak adresini Biyom ve yt-dlp çözebildiğinde panelde her sağlayıcının kendi kartı görünür. Biyom kartları kahverengi sağ kenarla belirtilir. Araç çubuğundaki uzantı penceresi, yalnız yt-dlp kartları görünüyorsa Biyom’un kaynak arama, yayın listesi veya biçim durumunu gösterir. |
| Videoya ses ve altyazı ekleme | Video kartındaki **Ses ve altyazı** alanında seçilen diller seçilen MP4 ya da MKV biçiminde tek dosyaya eklenir. HLS için oynatıcıya doğrudan bağlanan altyazılar da listelenebilir. YouTube otomatik altyazıları ayrıca etiketlenir. DRM’siz HLS WebVTT ve DASH WebVTT, SRT, temel TTML ve MP4 timed text altyazıları desteklenir. Seçilen bir parça eksikse çıktı tamamlandı sayılmaz. |
| Sağ tıkla görsel indirme | **Görseli Biyom ile indir…** menüsü HTTP/HTTPS, blob ve data görsellerinde çalışır. Onay penceresi Görüntü kategorisiyle açılır ve bilinen biçime göre uzantı önerir. Blob ve data görselleri tarayıcıdan en fazla 16 MiB olarak aktarılır. Görsel baytları değiştirilmeden kaydedilir. |
| Otomatik dosya aktarımı | Windows köprüsü kayıtlıyken Opera ve Edge’de uygun tarayıcı indirmeleri Biyom’un kayıt penceresini açar. **Tarayıcıdaki dosya indirmelerini Biyom’a öner** tercihi uzantı menüsünde ve seçeneklerinde bulunur. Varsayılan açıktır ve tarayıcı profilinde saklanır. Opera’nın uzantı kartında gizli mod izni verilince bu aktarım gizli pencerelerde de çalışır. Biyom kabul edince tarayıcıdaki indirme iptal edilir. Biyom onayı kapatılırsa tarayıcı indirmesi sürdürülür. |
| Elle dosya aktarımı ve son indirmeler | Bağlantıya sağ tıklayınca **Biyom ile indir…** seçilebilir. Uzantı menüsündeki son tarayıcı indirmeleri de elle aktarılabilir. **Uygulama bağlantısını denetle** köprünün durumunu gösterir. |
| Doğrudan MP4 isteği | Oynatıcıda gözlenen başarılı MP4 isteğine ait `Referer` yalnızca aynı medya adresi için masaüstü görevine taşınır. Bu bilgi görev sırasında bellekte tutulur. |
| Oturumla indirme ve yenileme | Bağlantının sağ tık menüsünden **Tarayıcı oturumuyla Biyom’a gönder…** ve **Oturumla yenileme bağlantısı gönder** kullanılabilir. İzin kullanıcı işlemiyle istenir. Çerezler yalnızca seçilen aynı HTTPS sitesi ve görev için bellekte kullanılır. |
| Video indirme menüsü | **İndir** düğmesi, üstte yer olduğunda oynatıcı alanının hemen dışında sağ üst kenara hizalanır. Menüde önizleme, başlık ve gruplandırılmış kartlar vardır. Menü aynı düğmeyle, menüdeki kapatma düğmesiyle, dışarı tıklamayla veya Escape ile kapanır. Gözlenen yeni kaynaklar açık listeye eklenir. |
| Medya indirme kartları | Oynatıcı paneli ve uzantı menüsü video ve ses seçeneklerini aynı kart düzeninde sunar. Üst satırda çıktı biçimi, kalite, varsa boyut ve kare hızı görünür. Codec ve varsa ses dili alt satırdadır. Doğrudan dosya ve akış seçenekleri aynı biçim seçicisinde birleşir. Biyom yolu kahverengi sağ kenarla işaretlenir. Etkin sağlayıcı indirme ilerleme penceresinde görünür. |
| Kaliteleri önceden hazırlama | YouTube videosu açıldığında ve diğer sitelerde HLS/DASH adresi gözlendiğinde kalite sorgusu arka planda başlar. Panel ve uzantı menüsü hazır sonucu kullanır veya devam eden sorguya katılır. Aynı anda tek bir arka plan yt-dlp sorgusu çalışır ve sonuçlar tarayıcı oturumunda kısa süre saklanır. |
| YouTube video | Menüde çözünürlük, varsa FPS, codec, ses dili ve boyut tahmini listelenir. **Video biçimi** ile MKV veya MP4 seçilir. Seçim belirtilen ses ve görüntü parçalarını kullanır. |
| Doğrudan canlı yayın kaydı | **Bağlantı Ekle** penceresine RTMP, RTMPS veya SRT adresi yapıştırıldığında 5–3600 saniye arasında MKV kaydı başlatılabilir. SRT için gönderenin bağlantı kabul ettiği MPEG-TS akışı gerekir. Kayıt erken kesilirse final dosyası yayımlanmaz. |
| Canlı HLS kaydı | **Bağlantı Ekle** penceresinde `.m3u8` veya `.m3u` adresi için **Canlı HLS yayını olarak kaydet** seçilince Biyom yayımlanmış TS veya fMP4 parçalarını sıra numarasıyla izleyip süreli MKV kaydı üretir. Ses ve görüntü aynı listeden alınır. Eksik sıra, şifreli liste veya kayıt ortasında zaman çizelgesi değişikliği durumunda final dosyası yayımlanmaz. |
| HLS ve DASH | Kalite seçenekleri oynatıcı paneli ve uzantı menüsünde gösterilir. Biyom şifresiz ve sonlu HLS (TS/fMP4) ile desteklenen DASH (SegmentTemplate/SegmentList) yayınlarını yt-dlp olmadan indirir. FFmpeg ses ve görüntüyü yeniden kodlamadan MP4 veya MKV’ye birleştirir. |
| Video codec seçenekleri | Her çözünürlük için bir birincil seçenek gösterilir. Sesli seçenekler ve H.264 önceliklidir. AV1, VP9, diğer kare hızları veya ses seçenekleri **Diğer sürümler** altında seçilebilir. |
| Parça haritası | İndirme penceresinin ayrıntıları altında tamamlanan parçalar yeşil, etkin parçalar mavi, bekleyen parçalar nötr renkte görünür. HTTP parçaları gerçek bayt konumlarına göre, yerel HLS ve DASH parçaları ise akış sırasına göre çizilir. Ayrı ses ve görüntü kendi satırlarında izlenir. |
| Parçalı medya devamı | Parça istekleri genel, site ve dosya bağlantı sınırlarına uyar. Eksik parça varsa çıktı yayımlanmaz. Aynı manifestle devam edilirken tamamlanan parçalar tekrar istenmez. Kesin boyut bulunmuyorsa, yeterli örnekten sonra toplam boyut ve kalan süre tahmini gösterilir. Yerel birleştirme sırasında aynı ilerleme çubuğu FFmpeg’den gelen medya süresini gösterir. |
| YouTube MP3 | Uygun ses kaynağı bulunduğunda **MP3 · 320 kbps** ve **MP3 · 256 kbps** bağımsız seçimler olarak görünür. yt-dlp sesi alır ve FFmpeg seçilen MP3 çıktı bit hızında kodlar. Dosya **Müzik** kategorisinin kayıt klasörüne gönderilir. |
| Windows köprüsü ve medya araçları | Biyom kapalıyken uzantı yerel köprü üzerinden uygulamayı açabilir. **Ayarlar → Tarayıcı ve medya** sürümleri, köprü kurulumunu ve onarımını, ayrı ayrı araç güncellemesini ve öncekine dönmeyi içerir. Kurulum komut dosyaları da kullanılabilir. |

## Masaüstü ve günlük kullanım

| Yetenek | Mevcut davranış ve erişim |
| --- | --- |
| İndirme ayrıntıları | **İlerleme** veya satırın sağ tık menüsünden **İlerlemeyi aç**. Duraklatma, devam ve iptal ilgili göreve uygulanır. **Ayarlar → İndirme ve kayıt** otomatik açılışı kontrol eder. |
| Parçalı ilerleme | Bağımsız ilerleme penceresi ilk açılışta öne gelir. Uygun HTTP indirmelerinde disk parçalarının durumu, bayt aralıkları ve ilerleme gösterilir. |
| Medya aşamaları | Ses ve görüntü akışlarının indirilen baytları birlikte hesaplanır. Kaynak bildirirse bölüm sayacı görünür. Birleştirme veya MP3 oluşturma ayrı aşama olarak gösterilir. |
| Hata günlüğü | Başarısız işlemler uygulamanın yerel veri klasöründeki download-errors.log dosyasına yazılır. FFmpeg ve yt-dlp için çıkış kodu ve tanınan hata nedeni kaydedilir. Günlük 512 KiB sınırında döndürülür. |
| İndirme tamamlandı | Çıktı kaydedilince ilerleme penceresi kapanır. Varsayılan olarak açık olan tamamlanma penceresinde boyut, kaynak, kayıt yolu ve dosya eylemleri vardır. **İndirme tamamlandı iletişim kutusunu göster** tercihi ilerleme penceresinde ve **Ayarlar → İndirme ve kayıt** bölümündedir. |
| Sistem tepsisi ve bildirimler | **Ayarlar → Arka plan** pencereden çıkınca indirmeyi sürdürmeyi ve dosya bildirimini kontrol eder. Tepsi simgesine sol tık ana pencereyi açar. Sağ tık menüsünden pencere açılabilir veya uygulamadan çıkılabilir. Kuyruk bitiş bildirimleri kuyruk başına ayarlanır. |
| Tarayıcı uzantısı görünümü | Uzantıdaki **Ayarlar → Görünüm** bölümünde Açık, Koyu ve Sistem temaları ile video düğmesinin ikon, ikon + İndir ve ikon + Biyom ile indir görünümleri seçilebilir. Düğme tasarımı olarak Petrol, Bakır, Buzlu Mavi, Gül, Grafit, Safir, Adaçayı, Kum, Mercan ve Mürekkep seçilebilir. Varsayılan tasarım Bakır’dır. Tasarım önizlemeleri, seçilen ikon veya yazı görünümünü anında yansıtır. Video düğmesinin yanındaki kapatma simgesi, sayfa yenilenene kadar yalnızca o videonun düğmesini gizler. |
| Uygulama teması | **Ayarlar → Görünüm** bölümünde Açık, Koyu ve Sistem seçilebilir. Tema anında uygulanır ve yeniden açılışta hatırlanır. Varsayılan Sistem seçeneği Windows’un uygulama temasını izler. |
| Uygulama dili ve güncellemeler | Windows kurulumu Türkçe veya İngilizce çalışır ve seçilen dil ilk açılışta kullanılır. Tercih **Ayarlar → Uygulama** bölümünden değiştirilip sonraki açılışta uygulanır. **Güncellemeleri denetle** GitHub’daki Windows sürüm bilgisini okur ve yeni kurulum dosyasının bağlantısını gösterir. |
| Windows kurulumu | `Biyom-Setup.exe` Biyom’u, .NET çalışma zamanını, tarayıcı köprüsünü, tarayıcı eklenti dosyalarını ve ilk kurulumda internetten doğrulanan medya araçlarını tek sihirbazla kurar. Windows yüklü uygulamalar listesinde Biyom görünür. Tarayıcı eklentisi profil düzeyinde etkinleştirilir. |
| Tasarım ve logo | Ana pencerede ikonlu dosya türü filtreleri, dosya adı araması ve ikonlu işlem düğmeleri vardır. **B İlerleme Halkası** simgesi uygulama, görev çubuğu, tepsi ve uzantıda kullanılır. Oynatıcıdaki **İndir** düğmesi **C Ok ve Tepsi** simgesini kullanır. |
| Ana liste ve çoklu işlem | Satırlar sürükleme çerçevesiyle veya Ctrl ve Shift ile seçilebilir. Türler dosya simgeleriyle gösterilir. Sil, Devam Et, Duraklat ve İptal Et uygun kayıtlara uygulanır. Delete ve Listeden Sil aynı Biyom onay penceresini açar. Tamamlanmamış görevi silmek geçici dosyalarını da temizler. Tamamlanmış görevde varsayılan listeden silmedir. **Diskten de sil** işaretlenip onaylandığında seçili tamamlanmış dosyalar kalıcı olarak silinir. |
| Dosya işlemleri | Sağ tık menüsünde duruma göre Aç, Birlikte Aç, Klasörü Aç, Yeniden Adlandır ve Tekrar İndir bulunur. Tekrar indirme ayrı kayıt ve dosya oluşturur. Bağlantı, kuyruk ve öncelik seçeneklerine alt menülerden erişilir. |

## Yeni arayüzlerde erişim

- Yeni **Ayarlar** penceresinde **İndirme ve kayıt**, **Kuyruk**, **Ağ**, **Tarayıcı ve medya** ve **Görünüm** bölümlerinden ilgili tercihlere erişim sağla. Kategori klasörleri, kuyruk limitleri, genel ve site sınırları, tarayıcı aktarımı ve tema seçimi bu bölümlerden bulunabilmeli.
- Tarayıcı profilinde saklanan tercih için uzantıdaki ayar yolunu göster. Ana pencere, görev menüsü ve oynatıcı menüsünde sık kullanılan eylemlere doğrudan erişim sağla. Dosyaya özel sınırlar ve bağlantı yenileme görevle, çözünürlük ve çıktı biçimi oynatılan videoyla birlikte erişilebilir olmalı.
- Tasarım geçişinde kayıtlı kuyrukları, görevleri, duraklatılmış ilerlemeyi, klasörleri, sınırları ve tarayıcı tercihlerini koru. Kaydedilmiş ayarın yeniden açılışta okunduğunu ve kullanıcı değiştirince ilgili işlevin davranışına yansıdığını denetle.
- Yayından önce bu listedeki etkilenen işlevleri yeni erişim yollarıyla çalıştır. Toplu ekleme, görev duraklatma ve sürdürme, tarayıcı dosya aktarımı, ağ sınırlarını uygulama ve YouTube MKV, MP4 ve MP3 seçimleri ilgili pencereden veya menüden doğrulanmalı. Bir giriş taşındığında bu dosyadaki kullanım yolunu güncelle.

## Planlanan geliştirmeler

- [ ] **Hız testi ve otomatik bağlantı ayarı.** Genel hız testi **Ayarlar → Ağ** bölümünden isteğe bağlı çalıştırılabilecek. Otomatik ayar, indirme sunucusuna ait aktarım ölçümlerini kullanacak. Uygulama ve doğrulama tamamlandığında erişim yolunu ve ayarlarını **Kuyruk ve ağ** bölümüne ekle. [Plan.md’de 32. madde](Plan.md)
