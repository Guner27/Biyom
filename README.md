# Biyom

Biyom, Windows için dosya ve medya indirme yöneticisidir.

**[Windows kurulumunu indir](https://github.com/Guner27/Biyom/releases/latest/download/Biyom-Setup.exe)** · [Sürümler](https://github.com/Guner27/Biyom/releases)

Windows 11 veya Windows 10 22H2 için x64 kurulumunu çalıştırın. İlk ekranda Türkçe seçilidir. İsterseniz English’i seçip sihirbazın adımlarını izleyin. İlk kurulum, yt-dlp, FFmpeg ve Node.js paketlerini doğrulayarak Biyom’un klasörüne indirir. .NET çalışma zamanı ve tarayıcı köprüsü kurulum dosyasına dahildir. Windows’un yüklü uygulamalar listesinde bu paketler için tek bir **Biyom** kaydı kullanılır.

**Ayarlar → Uygulama** bölümünden dili değiştirebilirsiniz. Tercih, Biyom’u tamamen kapatıp yeniden açtığınızda uygulanır. Aynı bölümdeki **Güncellemeleri denetle** düğmesi yüklü sürümü GitHub’daki `release/windows/version.json` dosyasıyla karşılaştırır. Daha yeni bir sürüm varsa Windows kurulumunu açmak için bir indirme düğmesi gösterilir.

## Tarayıcı eklentileri

Windows kurulumu eklenti dosyalarını yükler ve geçerli Windows kullanıcısı için tarayıcı köprüsünü kaydeder. Etkinleştirme tarayıcı profilinde yapılır. Varsayılan kurulum yolu `%LOCALAPPDATA%\Programs\Biyom` dizinidir.

| Tarayıcı | Eklentiyi etkinleştirme |
| --- | --- |
| Chrome | `chrome://extensions` sayfasında geliştirici modunu açın ve **Paketlenmemiş öğe yükle** ile Biyom’un `Eklenti\Chromium` klasörünü seçin. |
| Edge | `edge://extensions` sayfasında geliştirici modunu açın ve **Paketlenmemiş yükle** ile `Eklenti\Chromium` klasörünü seçin. |
| Opera | `opera://extensions` sayfasında geliştirici modunu açın ve **Paketlenmemiş yükle** ile `Eklenti\Chromium` klasörünü seçin. |
| Firefox | Geliştirme testi için `about:debugging#/runtime/this-firefox` sayfasında **Geçici eklenti yükle** ile `Eklenti\Firefox\manifest.json` dosyasını seçin. Kalıcı kurulum için Firefox’un imzaladığı XPI gerekir. |
| Safari | Safari desteği için macOS veya iOS uygulaması içinde bir Safari Web Extension ve Apple’ın yerel mesajlaşma köprüsü gerekir. [Apple Safari Web Extensions](https://developer.apple.com/documentation/safariservices/safari-web-extensions) |

Chrome ve Edge’in normal dağıtımı mağaza üzerinden, Firefox’un kalıcı dağıtımı Mozilla imzasıyla tamamlanır. Opera, Chrome Web Store eklentilerinin kullanıcı onayıyla yüklenmesini destekler. [Chrome dağıtım belgeleri](https://developer.chrome.com/docs/extensions/how-to/distribute/install-extensions) · [Edge eklenti dağıtımı](https://learn.microsoft.com/en-us/microsoft-edge/extensions/developer-guide/alternate-distribution-options) · [Firefox dağıtım belgeleri](https://extensionworkshop.com/documentation/publish/distribute-for-desktop-apps/) · [Opera eklentileri](https://help.opera.com/en/get-started/)

Kurulumun ardından eklenti menüsünden **Uygulama bağlantısını denetle** seçeneğini kullanın. Köprü gerekirse **Ayarlar → Tarayıcı ve medya** bölümünden onarılabilir.

## Windows sürümü hazırlama

.NET 10 SDK ve Inno Setup 6.7 ile proje kökünde çalıştırın.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File Kurulum/BuildWindows.ps1
```

Komut `release/windows/Biyom-Setup.exe`, `release/windows/version.json` ve Mozilla’ya gönderilebilecek `release/windows/Biyom-Firefox.zip` dosyalarını üretir. Gerekirse derleyicinin konumunu `-InnoCompiler` ile verin. Yayıncı bilgisi `Biyom/Biyom.csproj` dosyasındaki `Company` alanından alınır.

Genel dağıtım için Windows SDK SignTool ve güvenilir Authenticode imza sertifikasını kullanın. Derleyiciye `-SigningThumbprint` ile sertifika parmak izini ve gerekirse `-SignToolPath` ile SignTool konumunu verin. Bu yol uygulamayı, köprüyü, kurulum dosyasını ve kaldırıcıyı imzalar. Yeni bir sürümde SmartScreen uyarısı dosyanın ve yayıncının itibarına da bağlıdır. [Microsoft SmartScreen ve kod imzası](https://learn.microsoft.com/windows/apps/package-and-deploy/smartscreen-reputation)

GitHub Releases’ta `Biyom.csproj` içindeki sürümle eşleşen `vX.Y.Z` etiketiyle sürüm oluşturup `Biyom-Setup.exe` dosyasını yükleyin. Dosya indirilebilir olduktan sonra aynı derlemenin `release/windows/version.json` dosyasını `main` dalına ekleyin. JSON dosyası kurulum paketinin SHA-256 özetini de içerir. README’deki indirme bağlantısı ilk yayınla etkinleşir.
