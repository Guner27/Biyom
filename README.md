# Biyom

Biyom, Windows için dosya ve medya indirme yöneticisidir. İndirmeleri duraklatıp sürdürebilir, kuyruklara ayırabilir ve tarayıcı eklentisiyle dosya, görsel ve medya bağlantılarını masaüstü uygulamasına aktarabilirsiniz.

## Windows’a kurulum

[GitHub Sürümler](https://github.com/Guner27/Biyom/releases) sayfasındaki **Biyom-Setup.exe** dosyasını çalıştırın. Biyom, Windows 11 ve Windows 10 22H2’nin x64 sürümlerini destekler.

- Varsayılan kurulum klasörü `C:\Program Files\Biyom`. Kurulum sihirbazından farklı bir klasör seçebilirsiniz.
- İlk kurulumda internet bağlantısı gerekir. Kurucu yt-dlp, FFmpeg, FFprobe, Node.js ve CCExtractor’ı doğrulayarak Biyom’un `Araclar` klasörüne kurar. .NET çalışma zamanı ve tarayıcı köprüsü kurulum paketindedir.
- Ayarlar ve indirme geçmişi Windows kullanıcı profilinde tutulur. Eski bir kullanıcıya özel Biyom kurulumunuz varsa iki Windows kurulum kaydını önlemek için eski sürümü kaldırıp yeni kurulumu çalıştırabilirsiniz.
- Uygulama dilini **Ayarlar → Uygulama** bölümünden değiştirebilirsiniz. Aynı bölümde **Güncellemeleri denetle** ve yeni sürüm bulunduğunda **Güncelle** seçenekleri bulunur. Biyom kurulumu GitHub’dan indirir ve SHA-256 özetini doğrular. Windows’a kurulu sürümde kurulumdan sonra Biyom yeniden açılır.

## Tarayıcı eklentileri

Kurulum Biyom’un tarayıcı köprüsünü kaydeder. Eklentiyi tarayıcıda seçip onaylamak için son ekrandaki **Tarayıcı eklentisi kurulum kılavuzunu aç** seçeneğini kullanın. Kılavuz, seçtiğiniz kurulum klasöründeki `Eklenti\TarayiciEklentileri.html` dosyasında da bulunur.

| Tarayıcı | Normal kurulum |
| --- | --- |
| Firefox | [Firefox Add-ons’ta Biyom](https://addons.mozilla.org/tr/firefox/addon/biyom/) yayımlandığında **Firefox’a ekle** seçeneğini kullanın. Yerel kurulum için Mozilla imzalı XPI gerekir. |
| Chrome | Biyom’un imzalı Chrome Web Store sürümü yayımlandığında mağazadan ekleyin. |
| Edge | Biyom’un imzalı Microsoft Edge Add-ons sürümü yayımlandığında mağazadan ekleyin. |
| Opera | Biyom yayımlandığında Opera Add-ons veya uyumlu Chrome Web Store listesinden ekleyin. |

Kurulum arşivleri seçtiğiniz klasörün `Eklenti` alt klasöründedir. Mağazaya gönderim ve geliştirici testi için kullanılan ZIP dosyaları buradadır. Tarayıcıda eklentiyi etkinleştirdikten sonra eklenti menüsünde **Uygulama bağlantısını denetle** seçeneğini kullanın. Köprüyü **Ayarlar → Tarayıcı ve medya** bölümünden onarabilirsiniz.

## Kaynaktan derleme

Proje kökünde .NET 10 SDK ile `Derle.cmd` dosyasını kullanın. Windows kurulum paketi için Inno Setup 6.7 ile şu komutu çalıştırın:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File Kurulum/BuildWindows.ps1
```

Varsayılan çıktı `release/candidate` klasörüdür. Kurucu her derlemede aynı `Biyom-Setup.exe` yoluna yazılır. Gerekirse `-OutputDirectory` ile başka bir klasör seçebilirsiniz. Inno Setup başka bir dizindeyse `-InnoCompiler` parametresini verin. Authenticode imzası için güvenilir sertifika ve Windows SDK SignTool ile `-SigningThumbprint` ve gerekirse `-SignToolPath` kullanın.

GitHub sürümü yayımlarken `Biyom.csproj` sürümüyle eşleşen `vX.Y.Z` etiketi altında `Biyom-Setup.exe` dosyasını paylaşın. İndirilebilir sürüm hazır olduğunda aynı derlemenin `version.json` dosyasını `release/windows/version.json` olarak yayımlayın.

`EklentiyiKur.cmd` yerel geliştirme ve test içindir. Mağazaya eklenti yüklenirken tarayıcının verdiği kimliğin Biyom köprüsünde kayıtlı kimlikle eşleşmesi gerekir.

## Lisans

Biyom’un kaynak kodu **PolyForm Noncommercial 1.0.0** koşullarıyla erişilebilir. Ticari kullanım için ayrıca izin gerekir. Önceki sürümleri MIT lisansıyla edinmiş kullanıcıların bu sürümlere ilişkin hakları devam eder. Üçüncü taraf bileşenleri kendi lisanslarıyla dağıtılır. [Lisans metni](LICENSE)

## Destek ol

Biyom işine yarıyorsa [Buy Me a Coffee üzerinden destek olabilirsin](https://buymeacoffee.com/guner27).

[<img src=".github/biyom-donate-qr.png" width="160" alt="Biyom için Buy Me a Coffee bağış QR kodu">](https://buymeacoffee.com/guner27)
