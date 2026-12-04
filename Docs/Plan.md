# Biyom geliştirme planı

İşleri en önemli olandan opsiyonel olana doğru sıraladık. Bir madde ilgili kullanım akışında doğrulandıktan sonra kutusunu [x] olarak işaretleyeceğiz.
Tamamlanan yeteneklerin arayüzdeki erişim yolları ve ayarları [Skills.md](Skills.md) dosyasında tutulur.

## 1. Öncelikli — İndirme motoru ve güvenilirlik

- [x] **1. Otomatik yeniden deneme.** Bağlantı kopması, zaman aşımı ve geçici sunucu hatalarında bekleyip belirli sayıda yeniden dene. Sunucunun bildirdiği bekleme süresine uy.
- [x] **2. Güvenli devam ettirme.** Uygulama kapanınca veya çöktüğünde ilerleme bilgisini koru. Sunucudaki dosyanın aynı olduğunu doğrulayarak kaldığı yerden devam et.
- [x] **3. Çok bağlantılı parçalı indirme.** Destekleyen HTTP/HTTPS sunucularında tek dosyayı paralel parçalarla indir. Parça aralıklarını doğrula ve gerektiğinde tek bağlantıya dön.
- [x] **4. Dinamik parça dağıtımı.** Boşalan bağlantıları kalan büyük parçalara yönlendir. Sunucunun ve eşzamanlı indirme ayarlarının sınırlarına uy.
- [x] **5. Disk alanı ve geçici dosyalar.** İndirme ve medya birleştirme için alanı kontrol et. Aktif ve duraklatılmış görevlerin parçalarını koruyarak sahipsiz geçici dosyaları ve kurulum artıklarını temizle.
- [x] **6. Doğrulama ve hata ayrıntıları.** Eksik veya bozuk dosyayı tamamlandı sayma. Varsa sağlama toplamını doğrula ve hataları hassas bağlantı bilgilerini gizleyerek kaydet.

## 2. Yüksek öncelik — Tarayıcı, dosya türleri ve kuyruk

- [x] **7. Genel tarayıcı indirmelerini Biyom’a aktarma.** Mevcut elle bağlantı ekleme akışını ZIP, RAR, MP3, PDF, Office belgeleri, EXE, MSI ve diğer dosyalar için tarayıcı aktarımıyla tamamla. Opera ve Edge test profillerinde doğrulandı. Chrome uygulamasıyla ayrı test bekliyor.
- [x] **8. Dosya türüne göre kayıt klasörünü hatırlama.** Dosya türüne uygun kategoriyi ve klasörü seçili göster. Varsayılan olarak işaretli kutuyla seçilen klasörü kategori için hatırla.
- [x] **9. Dosya adı ve kayıt seçenekleri.** Sunucunun önerdiği dosya adını kullan. İndirme öncesinde adı ve klasörü değiştirmeye, hemen başlatmaya veya kuyruğa eklemeye izin ver.
- [x] **10. Süresi dolmuş bağlantıyı yenileme.** Yeni adresi mevcut göreve bağla. Dosyanın aynı olduğu doğrulanabiliyorsa indirilmiş parçaları kullan.
- [x] **11. Oturum gerektiren dosyalar.** Kullanıcının açık tarayıcı oturumuyla erişebildiği indirmelerde, yalnızca seçilen aktarım için gereken bilgileri kullan.
- [x] **12. Gelişmiş kuyruk.** Birden fazla kuyruk, sıra değiştirme, öncelik, toplu duraklatma/devam ve ayarlanabilir eşzamanlı indirme sınırları ekle.
- [x] **13. Hız ve bağlantı sınırları.** Uygulama geneli, dosya ve site için uygun hız ve bağlantı ayarları ekle.
- [x] **14. Toplu dosya ekleme.** Birden çok bağlantıyı yapıştırma, metin listesinden içe aktarma ve sayfadaki dosyaları seçerek kuyruğa ekleme desteği sağla.

## 3. Medya ve günlük kullanım

- [x] **15. YouTube’dan MP3 indirme.** Kalite menüsünde **MP3 · 320 kbps**, **MP3 · 256 kbps** ve **MP3 · 128 kbps** seçenekleri yt-dlp ve FFmpeg ile MP3 üretir. Bunlar çıktı bit hızıdır. Kaynak sesin kalitesi düşükse yeniden kodlama ayrıntıyı artırmaz.
- [x] **16. Video seçeneklerini genişletme.** Çözünürlük, MKV ve MP4 seçeneklerine FPS, codec, ses dili ve mevcutsa tahmini dosya boyutu ekle.
- [x] **17. Diğer sitelerde video desteği.** Desteklenen HLS ve DASH yayınlarında kalite seçimi ve ayrı ses ile görüntüyü birleştirme desteği geliştir.
- [x] **18. Medya indirme aşamaları.** Kaynak bilgisi alınıyor, görüntü indiriliyor, ses indiriliyor, birleştiriliyor ve MP3 oluşturuluyor gibi durumları ayrı göster.
- [x] **19. Araç güncelleme ve kurulum.** yt-dlp ve FFmpeg sürümlerini göster. Araçları ayrı güncellemeyi, başarısız güncellemeden geri dönmeyi ve tarayıcı köprüsünün kurulumunu kolaylaştır.
- [x] **20. Zamanlama.** Kuyruk için başlangıç ve duruş saati, tekrarlanan program ve kuyruk bitince bildirim ayarları ekle.
- [x] **21. Arka planda çalışma.** Sistem tepsisi, tamamlanma bildirimi ve ana pencere kapatıldığında indirmeye devam etme seçeneği ekle.

## 4. Arayüz — Motor ve temel yetenekler oturduktan sonra

- [x] **22. Ayrı indirme pencereleri.** Onay penceresi kullanıcı kararına kadar açık kalır. Bağımsız ilerleme penceresi açılışta öne gelir. Son dosya kaydedildiğinde ilerleme kapanır ve tercih açıksa dosya boyutu, kaynak, kayıt yolu ve açma eylemlerini içeren tamamlanma penceresi görünür.
- [x] **23. Ekranda parça ilerlemesi.** HTTP parçalarının bayt aralıklarını, ilerlemesini ve bağlantı durumunu göster. Medya akışlarında toplam ilerlemeyi, kaynak bölüm sayısını ve birleştirme aşamasını eldeki veriye göre göster.
- [x] **24. Tarayıcı indirme butonu.** İndir düğmesi oynatıcının üst kenarının dışına hizalanır. Menüde önizleme, başlık ve gruplandırılmış kalite kartları bulunur.
- [x] **25. Uygulama logosu.** Kullanıcının seçtiği B İlerleme Halkası tasarımı pencere, görev çubuğu, tepsi, uygulama simgesi ve tarayıcı uzantısında kullanılır. İndir düğmesinde C Ok ve Tepsi ikonu vardır.
- [x] **26. Modern ve anlaşılır ana arayüz.** Yuvarlak ana pencerede üst arama alanı, tek satırda işlem ve kuyruk denetimleri, duruma göre pasifleşen komutlar ve çoklu seçim vardır. Dosya işlemleri gruplu sağ tık menüsünden açılır.

## 5. Opsiyonel — Kullanım ihtiyacına göre

- [ ] **27. Proxy ve site giriş ayarları.** Gerekli olduğunda proxy yapılandırması ve site kimlik doğrulaması desteği ekle.
- [ ] **28. YouTube oynatma listesi ve altyazı.** Listeden seçili videoları topluca kuyruğa ekleme ve altyazı indirme seçenekleri geliştir.
- [ ] **29. Site dosyalarını filtreleyerek toplama.** Dosya türü ve site kapsamı seçilerek uygun bağlantıları listeleme özelliği ekle.
- [ ] **30. Ek protokoller.** Kullanım ihtiyacı oluşursa FTP gibi ek indirme protokollerini değerlendir.
- [ ] **31. Tamamlanma sonrası işlemler.** İsteğe bağlı antivirüs taraması ve kuyruk bitişinde seçilen sistem işlemlerini destekle.
- [ ] **32. Hız testi ve otomatik bağlantı ayarı.** **Ayarlar → Ağ** bölümüne isteğe bağlı bir genel hız testi ekle. Otomatik ayar için gerçek indirme sunucusundan son birkaç saniyede alınan baytları ölç. Bağlantı sayısını uygulama, site ve dosya sınırları içinde birer birer artır. Hız artışı durursa veya sunucu HTTP 429 ile fazla istek bildirirse bağlantı sayısını azalt ve varsa `Retry-After` süresine uy. Önce bağlantı sayısını, gerekirse HTTP isteklerinin bayt aralığını ayarla. Duraklatıp devam etmek için kullanılan disk kontrol noktalarını koru.
