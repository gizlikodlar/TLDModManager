# TLD Mod Manager v1.4.4 · Yayın öncesi regresyon

## Aday ve yayın durumu

Manager dalı `work/v1.4.4`. Bear Claw düzeltmesi Manager `0a16eb1` ve katalog üreticisi `c74e127` commit’lerinde. Üretici canlı katalog ana dalında çalışıyor. Bu belgedeki ilk regresyon turu SHA-256 değeri `80B41BBD1DF03B2D575A40861CD0C17F3472E29E4CCDA08D2B46031854C7A421` olan birleşik adayla tamamlandı. Güncel yayın dosyaları ve sonraki kaynak doğrulama testleri bu bölümde yer alıyor. [Katalog Actions çalışması](https://github.com/gizlikodlar/TLDModCatalog/actions/runs/50140913886)

### Onaya sunulan final aday · Aynı satırda başarı tiki

Test DLL’si, Steam DLL’si ve dağıtım ZIP’indeki DLL’nin SHA-256 değeri `CC3803F6EBD058FF5A93FC80B3981187342625CFF3763F9F4F55F19591290908`. Dağıtım içeriği, checksum listesi, SharpCompress bildirimi ve bilinen hassas veri imzaları denetlendi. Offline Recovery ZIP’i izole geri yükleme testinden geçen ZIP ile birebir eşleşiyor. İşlem yardımcısının SHA-256 değeri önceki turdaki test edilen yardımcıyla aynı. [Final yayın dosyaları](../a144/tick-final/artifacts/) · [Paket denetimi](../a144/tick-final/artifact-verification.txt)

Steam’de gerçek Refresh sırasında **Verifying packages**, **Checking for updates** ve **Checking dependencies** başarıyla bittiğinde kendi satırlarında yeşil tik aldı. Başarı sonucu için ek satır açılmadı. Geçersiz yerel DLL reddedildi. Başlangıç satırı tik almadı, kırmızı hata kendi satırında gösterildi ve işlem kuyruğu boş kaldı. Üç nokta için sabit genişlik ve 450 ms geçiş korundu. Katalog, bağımlılık, güncelleme, indirme, doğrulama, Manager güncellemesi, restart hazırlığı, recovery, mod ayrıntıları ve repository işlemlerinin aynı başlangıç biçimini kullandığı koddan doğrulandı. Canlı test örnekleri ve izole zamanlama kontrolleri ayrı kaydedildi. [Başarılı Refresh](../a144/tick-final/live-refresh-check.png) · [Başarısız dosya](../a144/tick-final/live-error-no-check.png) · [Başlangıç çağrıları](../a144/tick-final/launcher-call-sites.txt)

21 animasyon ve 179 kaynak/kimlik kontrolü geçti. Aynı final DLL, gerçek fişle ComplexLogger yeniden bağlantısını test etti. Kontrollü 1.0.9 güncellemesi tespit edildi ve Update All dışında kaldı. Üretim kataloğu boş cache ile 1 JSON ve 0 GitHub REST isteğinde okundu. Steam ana menüye ulaştı. 138 korunan dosya karşılaştırmasındaki tek fark ModComponent’in eklediği altı geçici dosyaydı. Test dosyası Mods klasörüne girmedi, bekleyen paket planı bulunmadı. Aşağıdaki paket, recovery ve güvenlik denemeleri aynı işlem yardımcısını kapsıyor. Gerçek GitHub v1.4.4 self-update, yayımlanmamış hedef nedeniyle açık. Diğer doğrulanmamış senaryolar aşağıdaki matriste. [Kaynak testleri](../a144/tick-final/repository.txt) · [Katalog](../a144/tick-final/cold-catalog.txt) · [Steam dosyaları](../a144/tick-final/steam-integrity.txt)

### Önceki aday · Sabit nokta genişliği ve ortak geçmiş

Son DLL’nin SHA-256 değeri `C2E8326180C573BF1754A47F1FF5822BFA4FFFF98A350B4442BE364AB885998D`. Test DLL’si, dağıtım ZIP’indeki DLL ve Steam’de yüklü DLL aynı. ZIP içerikleri, lisanslar ve SHA-256 listesi doğrulandı. Paketlenmiş Offline Recovery izole profilde resmî v1.4.3 yedeğini geri yüklerken son v1.4.4’ü yedekledi ve ayarları korudu. Gömülü SharpCompress ile optional dependency bildirimi mevcut. Bilinen kimlik bilgisi, özel anahtar ve yerel derleme yolu imzaları bulunmadı. [Yayın dosyaları](../a144/release-final/artifacts/) · [Paket denetimi](../a144/release-final/artifact-verification.txt) · [Offline Recovery](../a144/release-final/offline-recovery.txt)

| Test | Sonuç |
| --- | --- |
| Launcher ve sabit nokta genişliği | **Canlı geçti.** Refresh sırasında beyaz **Verifying packages** üst satıra kaydı ve yeşil **Verified 31 packages** alttan yerleşti. **Checking for updates.** ve **Checking for updates...** aynı yatay hizayı korudu. Geçersiz yerel `.dll` ile beyaz **Loading mod details** üst satırda kalırken kırmızı hata mesajı alttan geldi. Paket reddedildi ve kuyruğa girmedi. Test bildirimi tek başına kapatıldı. [Refresh kareleri](../a144/release-final/final-success-transition.png) · [Reddedilen dosya](../a144/release-final/final-error-transition.png) |
| Kurulu kaynaklar ve Update All | **Canlı geçti** 36 modlu Steam profilinde. Architect 0.7.9 **Prerelease installed**, Bear Claw 0.9.30 **Update Available** ve ComplexLogger 1.0.8 **Up to date** gösterdi. Update All onayında yalnızca Bear Claw 1.0.0 yer aldı ve onay iptal edildi. ComplexLogger’da yalnızca sürüm takibi bağlantısı ve eksik SHA-256 uyarısı görüldü. Final DLL, canlı katalog verisi ve gerçek kurulum fişiyle yeniden bağlantıyı izole profilde kaydetti. Kontrollü ComplexLogger 1.0.9 tespit edildi ve Update All dışında kaldı. [Steam onayı](../a144/release-final/update-all-final.png) · [ComplexLogger](../a144/release-final/current-complexlogger.png) · [İzole kaynak testi](../a144/release-final/future-source-regression.jsonl) |
| Paket ve işlem denetimleri | **İzole geçti.** 179 kaynak ve kimlik, 23 uyumluluk, 17 launcher animasyonu, 67 transaction ve recovery, 56 paket yaşam döngüsü, 11 kaynak işlemi. Son görsel nokta düzeltmesi işlem yardımcısının SHA-256 değerini değiştirmedi. Gerçek 7z, RAR, ZIP ve `.modcomponent` örneklerinin hash ve staging kontrolleri, beş boyut sınırı kontrolü ve Smart Radial Menu’nün aynı sürümünü indiren Repair testi tamamlandı. Strong Fishing Line’da katalog görünen adıyla ilk deneme reddedildi, paketin doğrulanmış içerik kimliğiyle tekrar geçti. [Kaynak](../a144/release-final/repository.txt) · [Animasyon](../a144/release-final/transition.txt) · [Transaction](../a144/release-final/transaction-recovery.txt) · [Repair](../a144/release-final/repair.txt) · [İçerik kimliği](../a144/release-final/package-format-4-identity.txt) |
| Katalog istekleri | **Geçti.** Boş cache ile 345 mod ve 675 işlenen kayıt 1 JSON ve 0 GitHub REST isteğiyle okundu. Canlı manuel Refresh aynı bütçeyi kullandı. [Katalog ölçümü](../a144/release-final/cold-production.txt) |

Steam’de çalışan son sürüm ana menüde bırakıldı. 138 korunan mod, ayar ve save dosyası başlangıçtaki SHA-256 değerleriyle eşleşti. README görsel yolları, sürüm rozeti, CHANGELOG, What's New ve Release Notes kontrol edildi. Aşağıdaki önceki canlı test kanıtları ve açık kontroller ayrıca korunuyor. Yayımlanmış v1.4.4 hedefi olmadığı için gerçek GitHub self-update doğrulanamadı. Özgün Too Large ve Mismatch vakaları, ikinci hesapla OAuth yazma sınırı, gerçek başarısız Steam açılışı ve yüksek mod sayısında canlı FPS ölçümü açık. Push, tag ve release yapılmadı. [Steam dosya karşılaştırması](../a144/release-final/steam-final-integrity.txt)

### Önceki aday · Repository yeniden bağlanma düzeltmesi

Steam’deki bağlantı düzeltmesi adayının SHA-256 değeri `AC5DFA970B53BEEC345A81D3BFEFDDF9EC4DE914E5E307FEAC57EE397D604A81`. Önceki DLL yedeklendi. Final aday açılışta üretim kataloğunu 1 JSON isteğiyle okudu. Boş cache kullanan izole denetim 1 JSON, 0 GitHub REST isteğiyle 675 kayıt okudu. [Test DLL’si](../a144/connect-repository/TldModManager.dll) · [Katalog ölçümü](../a144/connect-repository/cold-production.txt)

**Canlı geçti.** ComplexLogger 1.0.8 için **Find Assets** yerel sahiplik ve canlı katalogdan doğru asset’i belirledi. Hazır URL ve asset ile doğrudan **Verify & Save** bağlantıyı kaydetti. **Manage Mod** bölümünde **Connected for version checks** ve **Catalog release SHA-256 · Unavailable**, listede **Up to date** görüldü. Bağlantı açık bırakıldı. Karşılaştırılan 148 dosyada yalnızca sekiz ModComponent geçici dosyası eklendi. [Find Assets](../a144/connect-repository/find-assets-catalog-match.png) · [Manage Mod](../a144/connect-repository/final-connected-evidence.png) · [Kurulu liste](../a144/connect-repository/final-list-up-to-date.png)

Testten sonra oyun günlüğü ComplexLogger dahil yedi paket için ayrı bir kaldırma oturumu kaydetti. Oyun kapandı ve ComplexLogger DLL’si Mods dizininden kaldırıldı. Kaydedilen repository bağlantısı duruyor.

**İzole geçti.** 179 kaynak ve regresyon kontrolü. Gerçek 1.0.8 fişi ve kurulu DLL ile aynı sürüm yeniden bağlanarak çözüldü. Kontrollü 1.0.9 kaydı yeni güncelleme hedefi olarak algılandı ve Update All filtresi bu kaydı dışarıda bıraktı. Kontrollü kayıt yalnızca izole denetimde kullanıldı. 1.0.9 satırının Unity’de çizimi veya gerçek GitHub kurulumu bu testin kapsamı dışında kaldı. [Test sonuçları](../a144/connect-repository/qa.txt) · [Sürüm çözümleme](../a144/connect-repository/future-update-policy.jsonl)

### Önceki aday · Sürüm tespiti ve kaynak güveni

Bu turun DLL SHA-256 değeri `B0312F62962F5234FD7A2AE1ECE5C66B70E0376A8253A7560C4C2BF9E2E77D70`. O turdaki izole test DLL’si, Steam DLL’si ve dağıtım ZIP’indeki DLL birebir eşleşti. ZIP içerikleri ve checksum listesi doğrulandı. Offline Recovery ZIP’i önceki izole geri yükleme testindeki ZIP ile birebir aynı. Gömülü SharpCompress ve optional dependency bildirimi bulundu. Bilinen token, özel anahtar başlığı ve kişisel derleme yolu imzaları bulunmadı. [DLL, ZIP’ler ve SHA-256 listesi](../a144/catalog-version-display/artifacts/) · [Paket kontrolü](../a144/catalog-version-display/artifact-verification.txt)

| Kapsam | Sonuç |
| --- | --- |
| Steam’de ilk otomatik kontrol | **Canlı geçti.** Üretim kataloğuyla, manuel Refresh veya Verify & Save kullanmadan Architect v0.7.9 **Prerelease installed**, Bear Claw v0.9.30 **Update Available** ve ComplexLogger v1.0.8 **Source disconnected** gösterdi. **Update All** onayında yalnızca Bear Claw v1.0.0 yer aldı. Onay penceresinden iptal ile çıkıldı, bekleyen işlem 0 kaldı. [Kurulu liste](docs/images/v1.4.4/installed-source-status.png) · [Update All incelemesi](../a144/catalog-version-display/live-update-all-review.png) |
| Mevcut Steam profili | **Canlı geçti** 42 modla ana menü ve liste. Aynı dosyalar ve fişler final DLL ile izole olarak satır satır denetlendi. Universal Tweaks v1.5.0 ayrı bir kaldırma işlemiyle bu turdan önce arşivlenmişti. Önceki 43 kayıt, doğrulanmış yedeği yalnızca izole kopyaya ekleyerek denetlendi. [Mevcut 42 kayıt](../a144/catalog-version-display/steam-profile-42-results.jsonl) · [Önceki 43 kayıt](../a144/catalog-version-display/original-43-results.jsonl) |
| ComplexLogger kimliği ve SHA-256 | **İzole geçti.** Gerçek v1.0.8 DLL ve fişiyle açıkça yeniden bağlanan kaynak **Up to date** için aynı katalog sürümünü döndürdü. SHA-256 uyarısı korundu. Yerel kontrollü v1.0.9 girdisi **Update Available** için daha yeni sürümü döndürdü ve otomatik plana girecek varlık üretmedi. Yayımlanmış SHA-256 ve doğrulanmış yeni kurulum fişi sağlandığında aynı sürüm tekrar güncel olarak tanındı. Kontrollü v1.0.9 için gerçek indirme veya canlı kurulum denenemedi. [Yeniden bağlantı](../a144/catalog-version-display/reconnected-results.jsonl) · [Kontrollü 1.0.9](../a144/catalog-version-display/future-results.jsonl) |
| Kaynak ve işlem regresyonları | **İzole geçti.** 174 kaynak ve kimlik, 67 transaction ve recovery, 56 paket yaşam döngüsü, 11 kaynak işlemi, 23 uyumluluk ve 12 durum animasyonu kontrolü. Eski ve yeni fişler, yanlış repository, ortak asset, içerik değişikliği, açık Disconnect, yeniden kurulum, geri yükleme ve rollback dahil. [Kaynak testleri](../a144/catalog-version-display/qa/repository-results.txt) · [Transaction ve recovery](../a144/catalog-version-display/transaction-recovery.txt) · [Yaşam döngüsü](../a144/catalog-version-display/lifecycle.txt) · [Kaynak işlemleri](../a144/catalog-version-display/source-operations.txt) |
| Katalog bütçesi | **İzole geçti.** Boş cache ile yayımdaki üretim kataloğu **1 JSON, 0 GitHub REST** isteğiyle okundu. 345 mod ve 675 giriş denetlendi. Canlı katalog şeması bu değişiklikten etkilenmedi. [Soğuk cache ölçümü](../a144/catalog-version-display/cold-production-catalog.txt) |

Oyun son adayla ana menüde açık bırakıldı. 148 korunan dosyanın SHA-256 karşılaştırmasında yalnızca ModComponent açılışında eklenen 11 geçici dosya görüldü. Kayıtlar, ayarlar ve kurulu diğer mod dosyaları eşleşti. Önceki turlardaki açık vakalar ve gerçek GitHub self-update doğrulaması aşağıdaki durumlarını koruyor. [Dosya karşılaştırması](../a144/catalog-version-display/steam-final/differences.csv)

### Önceki final turu · Architect kaynak fişi

Bu turdaki DLL’nin SHA-256 değeri `257B1C0EBE25784A0D94115AEDC6C8836DC3703868BCEAB790159FCBF677479F`. O turda Steam DLL’si, ZIP içindeki DLL ve test DLL’si eşleşti. Offline Recovery paketi izole kurulumda v1.4.3 yedeğini geri yükledi ve v1.4.4’ü doğru SHA-256 ile yedekledi. [Önceki turun dosyaları](../a144/source-warning-audit/artifacts/)

| Akış | Sonuç |
| --- | --- |
| Architect Reinstall ve Restart Game | **Canlı geçti.** Tam eşleşen v0.7.9-beta ZIP’i Manage Mod üzerinden indirildi, iki paket üyesi doğrulandı ve Steam yeniden başladı. İlk otomatik kontrolde **Prerelease installed** görüldü. Geçerli cache ile açılış 0 JSON ve 0 GitHub REST isteği yaptı. Boş cache kullanan izole final DLL, canlı kataloğu 1 JSON ve 0 GitHub REST isteğiyle okudu. [İlk otomatik kontrol](../a144/source-warning-audit/architect-first-automatic-check.log) · [Ekran görüntüsü](../a144/source-warning-audit/architect-first-automatic-check.png) · [İşlem günlüğü](../a144/source-warning-audit/architect-final-restart-journal.jsonl) · [Boş cache testi](../a144/source-warning-audit/cold-production-catalog.txt) |
| Kaynak doğrulama ve 44 mod | **İzole geçti.** Başlangıçtaki 44 modun birebir profil kopyasında 40 eşit sürüm, Architect prerelease, Bear Claw 1.0.0 güncellemesi, ComplexLogger güven engeli ve yayımlanmamış Manager adayı görüldü. Gerçek arayüzde Architect, Bear Claw ve ComplexLogger durumları karşılaştırıldı. Kullanıcı AutoResumeSurvival’ı kaldırmayı seçti. Canlı profil 43 modla devam etti. [44 modun sonucu](../a144/source-warning-audit/final-44-installed-sources.jsonl) |
| Kurulum fişleri, Install, Update, Reinstall, Restore ve Rollback | **İzole geçti.** 164 kaynak ve kimlik, 67 işlem ve recovery, 56 sürüm döngüsü ve ayrıca 11 kapsamlı kaynak işlemi kontrolü geçti. Eksik veya eski fiş, farklı canonical ID, repository ID, release ID, asset ID, SHA-256 ve kanal, değiştirilmiş sahiplik kaydı ve Disconnect senaryoları dahil edildi. [Kaynak testleri](../a144/source-warning-audit/new-candidate-tests/repository-results.txt) · [İşlem testleri](../a144/source-warning-audit/source-operations-log.txt) · [Rollback ve recovery](../a144/source-warning-audit/transaction-recovery-log.txt) · [Sürüm döngüleri](../a144/source-warning-audit/package-lifecycle-log.txt) |

Yeni adayın ilk açılışında AutoResumeSurvival mevcut Survival oturumunu yükledi. Canlı profil karşılaştırmasında bir Survival profil dosyası ve InterloperHudPro ayar dosyası değişti, ModData dosyası oluştu. Kullanıcının AutoResumeSurvival kaldırma işlemi, Architect ile aynı Restart Game işleminde uygulandı. Oyun final adayla ana menüde açık bırakıldı. [Canlı dosya karşılaştırması](../a144/source-warning-audit/steam-final/differences.csv) · [Son Steam oturumu](../a144/source-warning-audit/final-live-user-review.png)

Bu turda kaynak fişi ve kesin Reinstall düzeltmeleri doğrulandı. Ayrı sürüm tespiti tasarımı 345 canlı kayıt üzerinde değerlendirildi ve yukarıdaki final tura dahil edildi. [Mimari değerlendirme](BUG-AUDIT.md#güncelleme-tespiti-ve-kaynak-güveni-değerlendirmesi)

Sınıflar **Canlı geçti**, **İzole geçti**, **Beklenen güvenli engel**, **Başarısız** ve **Doğrulanamadı**. Kapsamı kısmen doğrulanan maddelerde eksik adım aynı satırda yazıyor.

## Canlı Steam ve temel işlemler

İlk regresyon turu Windows Steam, The Long Dark 2.61 ve MelonLoader 0.7.2 üzerinde gerçekleştirildi. Bu tur ana menüde ayrı bir mod profiliyle çalıştı.

| Senaryo | Sonuç ve kanıt |
| --- | --- |
| Normal ana menü, Quit ve Restart Game | **Canlı geçti.** Normal Quit bir onarımı uyguladı. Restart Game güncelleme işlemlerini doğruladı, Steam’i başlattı ve sonraki ana menüye ulaştı. |
| Community Mods ve yayıncı sekmesi, arama ve filtre | **Canlı geçti** başlangıç 1.4.4 derlemesinde. Son derlemede Community Mods araması, gerçek katalog 7z kurulumu ve yerel paket seçici tekrar kullanıldı. Tüm scroll ve filtre birleşimleri **doğrulanamadı**. |
| Kurulum, tek DLL, ZIP, RAR, 7z ve DLL’siz paketler | **Canlı geçti.** Son derlemede BetterFlasks yerel DLL, Retro Food yerel RAR ve katalog Ambient Lights 7z aynı profilde uygulandı. Watches ZIP, Cannery ZIP, Balta ZIP ve Strong Fishing Line DLL’siz içerik ilk birleşik derlemede canlı kuruldu ve son derleme açılışında kurulu halde okundu. |
| Yerel dosya ve güvenli engeller | **Beklenen güvenli engel.** Yerel Ambient Lights 7z, özel arşiv dizin planı yokken manuel kurulum istedi. Katalogdaki doğrulanmış arşiv planı geçti. MelonGame bildirimi olmayan ve yerel seçimde güvenilir kaynak eşleşmesi bulunmayan Fast Travel DLL’si kurulumdan önce durdu. |
| DLC ve çok dosyalı paketler | **Canlı geçti** Cannery Manufacturing 2.5.8 için DLC uyarısı ve çok üyeli kurulum ilk birleşik derlemede görüldü. Son derleme mevcut paketi tanıdı. Ayrı DLC’siz ve birden fazla arşiv varyantı seçimi **doğrulanamadı**. |
| Ortak ve dolaylı bağımlılık | **Canlı geçti.** İlk birleşik derlemede Balta Tools ve Camping Tools ortak ModComponent ile Gear Toolbox’u bir kez kuyruğa aldı ve kurulu ModSettings kullanıldı. Son derlemede Toolbox, Balta Tools, Camping Tools ve Watches ile devre dışı bırakıldı. Fire Pack’in kurulum planı devre dışı Toolbox için **Enable** sundu ve Restart Game sonrasında yükledi. |
| Restore Uninstalled Mods ve eski alpha yedeği | **Canlı geçti.** Save Backup 1.4.2-alpha.202611081505 yerel arşivinin resmi asset ve aday SHA-256 eşleşmesiyle onayı açıldı. Aynı DLL Restart Game sonrasında MelonLoader tarafından yüklendi. |
| Paket bütünlüğü ve onarım | **Canlı geçti.** Watches’un test kopyasından bir üyeyi geçici olarak ayırdıktan sonra Verify Packages eksik üyeyi gösterdi. Repair Package yalnızca bu üyeyi kuyruğa aldı ve normal Quit sonrası yayımlanmış SHA-256 geri geldi. |
| Yeni sürüm, toplu güncelleme ve eski fişler | **Canlı geçti, yerel katalog önizlemesiyle.** Bear Claw 0.9.30 → 1.0.0 ve BetterFlasks 1.0.1 → 1.0.2 aynı Update All işleminde güncellendi. Gerçek GitHub DLL’leri indirildi ve tam SHA-256 ile uygulandı. Bear Claw’ın önceki yayın kanıtı henüz canlı katalogda yok. |
| Stable ve Experimental | **Canlı geçti** ilk birleşik derlemede Save Backup 1.4.0 Recommended ve daha yeni alpha ayrı seçenek olarak gösterildi. Son derleme Restore sonrasında alpha sürümünü yükledi. Update All onayında Save Backup yer almadı. |
| Kaldırma ve yerel geçmiş | **Canlı geçti.** Tekil Save Backup Uninstall ve Restore uygulandı. Toolbox için iki kaldırma planı da doğru modları listeledi, onay vermeden dönüldü. BetterFlasks Version History’den 1.0.1’e döndürüldü ve tekil Update ile 1.0.2’ye yükseltildi. Selecting Bad, Update from File ile yerel 1.0.0 DLL’sine geçirildi. Expanded Trading Framework aynı resmî sürümden Reinstall edildi. Birleşik kaldırmanın fiziksel uygulaması final Steam’de **doğrulanamadı**. |
| Recovery ve yeniden başlatma sınırları | **İzole geçti.** Complete, Rollback, Cancel, ikinci retained plan ve başlatma durumu denetlendi. Erken manuel Steam açılışı ile gerçek Steam başlatma hatasının canlı denemesi **doğrulanamadı**. |
| GitHub kaynağı, OAuth ve Developer Tools | **Canlı geçti** Selecting Bad 1.0.0 üzerinde **Verify & Save**, kurulu sürümün kaynağını doğrulayıp 1.1.0 güncellemesini korudu. Mevcut bağlantı ve Developer Tools Bear Claw 1.0.0 için **Read & Write · New release** ve **Not Tested** gösterdi. İkinci GitHub hesabı, yeni cihaz yetkilendirmesi ve gerçek yayıncı yazması **doğrulanamadı**. |
| Global Settings, About, kar ve animasyon | **Canlı geçti** About sürüm etiketi, Effects üzerinden karın açılıp kapatılması, kurulum durum mesajları ve varsayılan tema ile Modern Dark, Hearth ve Glacier görünümü. Modern Green ve Custom için son oturumda ayrı render doğrulaması ve farklı çözünürlük/hızlı geçiş matrisi **doğrulanamadı**. Easing için 12 izole kontrol geçti. |

[Steam yükleme kanıtı](../a144/final-v144/logs/steam-final-loaded.txt) · [Fire Pack ve Enable sonrası yükleme](../a144/final-v144/logs/steam-final-enable.txt) · [Resmî Watches üyesinin onarımdan sonraki hash’i](../a144/final-v144/logs/steam-repaired-hash.txt) · [Kısa recovery](../a144/final-v144/logs/recovery-short.txt) · [Uzun recovery](../a144/final-v144/logs/recovery-long-retry.txt)

## Tester maddeleri

| Madde | Final doğrulama |
| --- | --- |
| 1 · Balta Tools kurulumu | **Canlı geçti** ilk birleşik adayda. Son aday modun gerçek kurulumunu tanıdı. |
| 2 · Toolbox’un otomatik kurulması | **Canlı geçti** ilk birleşik aday, Toolbox ortak kuyruğa girdi. Son aday iki sahibinden de Toolbox’u tanıdı. |
| 3 · Toolbox tek başına | **Doğrulanamadı** son adayda bağımsız temiz kurulum tekrar edilmedi. |
| 4 · Etkin Toolbox’un yeniden kullanılması | **Canlı geçti** ilk birleşik adayda mevcut veya planlanmış ortak paket yeniden hazırlanmadı. Etkin sağlayıcı son adayın açılış denetiminde kabul edildi. |
| 5 · Devre dışı Toolbox | **Canlı geçti.** Disable uygulandı. Fire Pack onayı Toolbox’u Enable planına ekledi ve Steam yeniden açıldığında yükledi. |
| 6 · Farklı hata ile aynı DLL adı | **İzole geçti** canonical sağlayıcı eşleştirmesi ve farklı paket/sahiplik çakışmalarının engellenmesi. |
| 7 · Aynı bağımlılığı kullanan paketler | **Canlı geçti** Camping Tools, Watches ve Fire Pack aynı Toolbox sağlayıcısını kullandı. Indoors Greenery son adayda **doğrulanamadı**. |
| 8 · Kurulumla çok dosyalı Enable | **Canlı geçti** gerçek Fire Pack kurulumuyla Toolbox’un DLL ve içerik üyeleri etkinleştirildi. |
| 9 · Otomatik kurulamayan bağımlılık | **Doğrulanamadı** özgün Keyboard Utilities uyarısının final canlı tekrarı eksik. |
| 10 · AudioCore Mods/Plugins kaynak çakışması | **İzole geçti** katalog üreticisi ve Manager plugin projeksiyon kontrolleri. AudioCore/AudioManager/Dynamic World birlikte canlı kurulum **doğrulanamadı**. |
| 11 · Release yayın sırası | **İzole geçti** aynı kanalın daha yüksek doğrulanmış sürüm önceliği ve paylaşılan kanal ayrımı. |
| 12 · Stack Manager ve ComplexLogger | **Beklenen güvenli engel** gerçek DLL ve izole loader kurallarında. 1.0.6’nın uyumlu alternatifinin final canlı tekrarı **doğrulanamadı**. |
| 13 · MelonLoader 0.7.3 gereksinimi | **Beklenen güvenli engel** 0.7.2’de. Gerçek 0.7.3 assembly’siyle ilgili paket denetimleri **izole geçti**. |
| 14 · Watches CI minimumu | **Canlı geçti** MelonLoader 0.7.2 üzerinde Watches 1.0.2 yükledi. |
| 15 · Çok dosyalı ve DLL’siz paket | **Canlı geçti** Watches, Cannery ve Strong Fishing Line örneklerinde. Özgün paketlerin tümü final DLL üzerinde yeniden kurulmadı. |
| 16 · Too Large | **İzole geçti** ilan edilen boyut sınırları. Testerın özgün dosyası hâlâ **doğrulanamadı**. |
| 17 · Var olan klasör ve ayarlar | **İzole geçti** yardımcının mevcut kullanıcı verisi testleri. Radial Scroll & Walk, Item Picker ve Save Backup için tüm varyantların final canlı tekrarı **doğrulanamadı**. |
| 18 · Map Manager | **Beklenen güvenli engel** hedef oyunu kesinleştirecek yayımlanmış kanıt eksik. Final canlı kurulum yapılmadı. |
| 19 · Geçerli arşiv klasörü | **İzole geçti** noktalı klasör kabulü ve güvenli hedef denetimi. Özgün Mismatch **doğrulanamadı**. |
| 20 · Belirsiz kurulum hataları | **Doğrulanamadı** testerın özgün mod ve hata bilgileri mevcut değil. |
| 21 · Unified Catalog ve Refresh | **Canlı geçti** bir JSON, sıfır GitHub REST ve cache tekrar kullanımı. İzole testte eşzamanlı yenileme ve Browse birleştirildi, HTTP hataları ve yarım yanıt ayrıldı. |
| 22 · İzin ve kilit hataları | **İzole geçti** erişim reddi, kilitli DLL, kilitli Sources ve salt okunur DLL. |
| 23 · Clothing Expanded | **Doğrulanamadı** son DLL üzerinde aynı eski kurulum fişiyle canlı tekrar eksik. |
| 24 · Forager’s Delight | **İzole geçti** gerçek 1.3.1 DLL ve aynı repository ID ile yeniden adlandırma kuralı. Özgün mod son adayda canlı kurulmadı. |
| 25 · Lithar’s Ridge | **Doğrulanamadı** özgün arşiv ve eski fiş son DLL ile canlı denenmedi. |
| 26 · Plant Harvest Tweaker | **İzole geçti** fork ve gerçek publisher ayrımı. Testerın yüklediği kaynak **doğrulanamadı**. |
| 27 · RnStripped | **Doğrulanamadı** özgün örneğin final canlı tekrarı eksik. |
| 28 · Community Mods kaynak ve sürüm korunması | **Canlı geçti** ilk birleşik aday Strong Fishing Line kurulumunda. Son aday kurulu 2.0.2 paketini ve sahipliğini okudu. Beş özgün kayıt için yukarıdaki sınıflar geçerli. |
| 29 · Browse ekranı açık kalsın | **Canlı geçti** ilk birleşik adayda onay sonrası aynı arama açık kaldı. Son aday katalog akışında Ambient Lights kuyruğa alındı. |
| 30 · Confirm sonrası görünür ilerleme | **Canlı geçti** kurulum hazırlığı ilk birleşik adayda ve son adayın Update All aşamasında gözlendi. |
| 31 · Başarı ve hata durumlarının doğru kapanması | **Canlı geçti** iki paket doğrulama onayı, kuyruk, restart ve yerel dosya engeli gösterildi. |
| 32 · Dismiss | **Canlı geçti** gerçek sonuç bildirimi kapatıldı. Aktif recovery bildiriminin korunması ayrıca **izole geçti**. |
| 33 · Backspace ve odak | **Canlı geçti** yazınca arama odağı iki listede. Backspace, açık modal ve farklı metin alanlarının her birleşimi **doğrulanamadı**. |
| 34 · Alpha otomatik düşürülmesin | **Canlı geçti** Save Backup alpha yüklenirken Update All yalnızca iki stable yükseltmeyi sundu. Elle stable geçişi son DLL ile tekrar yürütülmedi. |
| 35 · v1.4.1 manuel yükseltme | **Doğrulanamadı** v1.4.4 için yeni public hedef henüz yok. README manuel yöntemi açıkça içeriyor. |
| 36 · Temiz kurulum önerisi | **Doğrulanamadı** bağımsız bir ürün kusuru tanımlanmadı. |
| 37 · Item Picker ve Save Backup verisi | **İzole geçti** kullanıcı verisi koruma kuralları. Save Backup Restore canlı geçti. Item Picker özgün kullanıcı verisi senaryosu **doğrulanamadı**. |
| 38 · Katalog dışı özel mod | **Doğrulanamadı** bu sınıfın özgün canlı örneği son DLL’de tekrar edilmedi. |
| 39 · Uninstall JSON koruması | **İzole geçti** işlemin kullanıcı verisini koruması. Test profilinde Save Backup Uninstall ve Restore gerçek Quit/Restart ile uygulandı. |
| 40 · Stable/Experimental deneyimi | **Canlı geçti** Save Backup seçim ekranında. |
| 41 · MapIconFix | **Doğrulanamadı** final Steam profilinde kurulmadı. |
| 42 · Kalan paketlerin kurulabilmesi | **Canlı geçti** denenen gerçek çoklu paket grubunda. Testerın bütün mod listesi **doğrulanamadı**. |

## Performans

Ölçülen final DLL, izole sahiplik taramalarında 100, 150 ve 180 paketle çalıştı. Küçük sentetik DLL’lerle bir gerçek DLL kullanıldı. Değerler Windows süreç içi ölçümleridir.

| Paket | İlk tarama | Sıcak medyan | Tam tarama | Bağımlılık | Sıcak tahsis |
| --- | ---: | ---: | ---: | ---: | ---: |
| 100 | 123,7 ms | 83,6 ms | 65,0 ms | 34,8 ms | 1,90 MB |
| 150 | 89,5 ms | 84,9 ms | 83,8 ms | 18,0 ms | 2,72 MB |
| 180 | 104,4 ms | 99,2 ms | 100,1 ms | 24,5 ms | 3,26 MB |

İlk ölçümlerde işletim sistemi disk önbelleği temizlenmedi. İzole sonuçlar büyük gerçek arşivlerin sürelerini veya oyun FPS’sini temsil etmez. Steam’de Browse çizim süreleri ve bağımlılık taraması kaydedildi. 21 paketli canlı menü örneğinde toplam oyun süreci 2.526 MiB working set ve 5.265 MiB private memory kullandı. Bu değerlerden tek başına Manager payı çıkarılamaz. 100, 150 ve 180 gerçek modlu Steam FPS, frame time ve GC ölçümü **doğrulanamadı**. Bu ölçümlere dayanarak ek performans değişikliği yapılmadı. [Ölçekleme ölçümleri](../a144/final-v144/logs/scaling-final.txt) · [Steam süreç ölçümü](../a144/final-v144/logs/steam-memory.csv)

## Katalog, paketler ve yayın kapıları

- 145 Manager kimlik ve kaynak testi, 23 uyumluluk testi, 12 animasyon kontrolü ve 62 katalog üreticisi testi geçti. Kısa ve uzun test köklerinde işlem ve recovery denetimlerinin her biri 67 kontrolü tamamladı. İlk uzun yol denemesi, PowerShell testinin fixture yazıcısının sınırında durdu. Daha kısa bir test kökünde aynı uzun manifest senaryosu tamamlandı. [Manager denetimi](../a144/final-v144/logs/repository-final.txt) · [Üretici testleri](../a144/final-v144/logs/catalog-tests.txt)
- Smart Radial Menu ve Selecting Bad’in eski ve yeni gerçek DLL’leriyle dört tekrarın her birinde Install → Update → Uninstall → Restore → Update zinciri ve ayar dosyasının SHA-256 değeri izole yardımcı üzerinde doğrulandı. [Paket döngüsü](../a144/final-v144/logs/lifecycle-final.txt)
- Katalog şeması 1 olarak kaldı. Resmî v1.4.1, v1.4.2, v1.4.3 ve final v1.4.4 okuyucuları 345 kimliği ve 356 release kaydını hem canlı snapshot kopyasından hem Bear Claw kanıtı içeren yerel önizlemeden okudu. Son DLL ile yayımlanmış hash’leri eşleşen 34 gerçek DLL’nin yerel sürümü tespit edildi. Üçünde güncelleme kaynağı doğrulanmadı. [Geriye dönük katalog okuma](../a144/final-v144/logs/backward-catalog.txt) · [Gerçek paketler](../a144/final-v144/logs/catalog-real-matches.txt)
- Yayın sırası, katalog düzeltmelerini güncel canlı ana dalın üzerine entegre etmekle başlar. Normal üretimi saklanan canlı snapshot ile karşılaştır, aynı şemadaki üreticiyi yayımla ve Actions çıktısında sahiplik ile korunan kayıtları doğrula. Ardından dondurulmuş Manager paketini yayımla, normal katalog senkronizasyonunda 1.4.4 kaydını kontrol et ve gerçek v1.4.3 self-update testini çalıştır.
- Onaya sunulan dosyalar `TldModManager.dll`, `TLDModManager-v1.4.4.zip`, `TLDModManager-v1.4.4-offline-recovery.zip` ve `SHA256SUMS.txt`. İki ZIP’in girdileri beklenen dosya listesi ve girdi hash’leriyle doğrulandı. DLL’de gömülü SharpCompress ve MelonOptionalDependencies korunuyor. Bilinen GitHub token biçimi, özel anahtar veya kişisel derleme yolu taramasında eşleşme yok. [Paketler ve özetler](../a144/final-v144/artifacts/)
- Paketlenen offline recovery scripti **izole geçti**. Resmî v1.4.3 DLL’sini geri yükledi, birebir v1.4.4 DLL’sini yedekledi ve ayar hash’ini korudu. Yayımdaki v1.4.3 üzerinden v1.4.4’e gerçek GitHub self-update **doğrulanamadı**. Bu aşama yeni public hedef ve açık yayın onayı gerektirir. [Offline recovery](../a144/final-v144/logs/offline-recovery.txt) · [Self-update kontrolü](qa/SELF-UPDATE.md)
- Özgün Too Large ve Mismatch vakaları, Map Manager ve Tool Upgrade için eksik paket kanıtı, OAuth’un ikinci hesapla yazma sınırı ve gerçek başarısız Steam açılışı açık. Bu raporda **doğrulanamadı** olarak işaretlenen adımlar yayın onayında değerlendirilmelidir. Push, tag ve release yapılmadı.
- Orijinal Steam profili ve resmî v1.4.3 DLL’si geri yüklendi. Başlangıçtaki 30 mod dosyası, 41 yerel ve Steam Cloud profil/save dosyası ve orijinal Manager profilindeki her dosya SHA-256 düzeyinde eşleşti. Dört Unity log veya shader analitik dosyası normal oyun çalışmasında değişti. Geçici test dizinleri oyundan ayrıldı. [Steam bütünlüğü](../a144/final-v144/logs/steam-restored.txt)
