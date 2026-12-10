# TLD Mod Manager v1.0.0 release checklist

Statuses: Completed, Partially Completed, Not Started, Blocked. Individual items without specific verification start as Not Started. Section evidence records partial progress.

## 1. Mevcut durum ve çalışma başlangıç noktası

**Partially Completed** — Verified Steam baseline SHA-256 6D930389B7E799697EE5F5FE26917F0233F8BAFE8BAFCCD4CA3C5CADAC51BF0E and preserved the source and DLL under inspection/stable-baseline-0d046ca1eea34528a62e51c1af03da96. Full regression remains open.

- [Not Started] Şu anda Steam'de kurulu olan güncel Mod Manager DLL'sini oyun içerisinde test ettim ve çalıştığını doğruladım.
- [Not Started] Önceki oturumlarda kaynak kodun farklı kopyaları nedeniyle bazı karışıklıklar yaşandı. GitHub'daki kaynak koddan yapılan bir derleme, yerel geliştirmelerin tamamını içermiyordu. Bu durum sonrasında düzeltildi ve güncel yerel kaynak yeniden derlenerek Steam'e kuruldu.
- [Not Started] Bundan sonraki bütün geliştirmelerde şu anda çalışan DLL'nin üretildiği güncel yerel kaynak kodu esas al.
- [Not Started] Proje klasörü:
- [Not Started] `C:\TLD-Bearclawknife\TLDModManager`
- [Not Started] GitHub repository:
- [Not Started] https://github.com/gizlikodlar/TLDModManager
- [Not Started] Daha önce bilinen GitHub commit:
- [Not Started] `2ca02c4039f65b213074793957e9c4fc0ec86295`
- [Not Started] Öncelikle:
- [Completed] Güncel çalışan DLL'nin ve kaynak kodun güvenli bir yedeğini oluştur. **Kanıt:** Yedek: inspection/stable-baseline-0d046ca1eea34528a62e51c1af03da96 (src, assets, build script, DLL).
- [Completed] Kurulu DLL ile derleme çıktısının SHA-256 değerlerini doğrula. **Kanıt:** İki dosya da 6D930389B7E799697EE5F5FE26917F0233F8BAFE8BAFCCD4CA3C5CADAC51BF0E.
- [Not Started] Mevcut yerel kaynak kodu GitHub'daki eski kaynak kodla değiştirme.
- [Not Started] Önceki oturumlarda yapılan geliştirmeleri kaybetme.
- [Not Started] Tamamlanmış özellikleri gereksiz yere yeniden geliştirme.
- [Not Started] Önceki modellerin yaptığı değişiklikleri incele ve hatalı olanları düzelt.
- [Not Started] Mevcut çalışan sürümü regression testleri için referans kabul et.
- [Not Started] Amacımız projeyi sıfırdan yazmak değil, mevcut geliştirmeyi tamamlayarak güvenilir bir v1.0.0 stable sürümü yayımlamaktır.

## 2. GitHub bağlantısı ve kaynak kod geçmişi

**Partially Completed** — Main history preserved. Commit b7e5f101e048c1cd1b55a034f2aca3dbe8daafa8 built, pushed and independently verified through GitHub API. Final commits remain open.

- [Not Started] GitHub bağlantısı artık öncelikli konulardan biridir. Yapılan geliştirmelerin sürekli yerel bilgisayarda kalmasını istemiyorum.
- [Not Started] Önceki oturumda yerel klasörde `.git` bulunmadığı ve git/gh komutlarına erişilemediği bildirilmişti.
- [Not Started] Gerçek proje klasörünü ve GitHub repository geçmişini doğrula.
- [Not Started] Git ve GitHub erişim sorunlarını araştır ve çöz.
- [Completed] Gerekirse ayrı bir klasörde temiz GitHub checkout oluştur. **Kanıt:** inspection/manager-stable-git/checkout; ilk HEAD 2ca02c4039f65b213074793957e9c4fc0ec86295.
- [Not Started] Güncel yerel kaynak kodu mevcut Git geçmişiyle kontrollü şekilde birleştir.
- [Not Started] Yerel geliştirmeleri kaybetmeden dosya bazında karşılaştırma yap.
- [Completed] GitHub'daki geçmiş commit'leri koru. **Kanıt:** Normal push aralığı 59ca061..b7e5f10, geçmiş korundu.
- [Not Started] Yeni repository oluşturma.
- [Not Started] Force push yapma.
- [Not Started] Kimlik doğrulaması için kullanıcı müdahalesi gerekiyorsa açıkça bildir.
- [Not Started] Geçici test dosyalarını, kişisel bilgileri, erişim anahtarlarını ve yerel kullanıcı verilerini repository'ye gönderme.
- [Not Started] Doğrulanmış ve derlenebilir geliştirmeleri anlamlı commit'ler halinde GitHub main branch'e push et.
- [Not Started] Bütün geliştirmelerin tamamlanmasını veya stable release aşamasını beklemeden güvenli ara commit'ler oluşturabilirsin.
- [Completed] Push işleminin başarılı olduğunu uzak repository üzerinden doğrula. **Kanıt:** GitHub API main SHA: b7e5f101e048c1cd1b55a034f2aca3dbe8daafa8.

## 3. Önceki geliştirmelerin denetimi

**Partially Completed** — Local source compared and integrated. Full per-feature regression remains open.

- [Not Started] Özellikle aşağıdaki alanlarda yapılan son değişiklikleri incele:
- [Not Started] CatalogCompatibility.cs
- [Not Started] DllPackage.cs
- [Not Started] ReleaseChecks.cs
- [Not Started] ManagerMessages.cs
- [Not Started] ManagerMod.cs
- [Not Started] InstallUI.cs
- [Not Started] ApplyPackage.ps1
- [Not Started] GitHub rate-limit yönetimi
- [Not Started] README.md
- [Not Started] CHANGELOG.md
- [Not Started] TESTING.md
- [Not Started] ARCHITECTURE.md
- [Not Started] Önceki modellerin raporlarını doğrudan doğru kabul etme. Kaynak kodu, test kayıtlarını ve gerçek çalışma davranışını karşılaştır.
- [Not Started] Daha önce çalışan özelliklerin son değişiklikler nedeniyle bozulmadığını doğrula.
- [Not Started] Önceki test kayıtlarından yararlan:
- [Not Started] `C:\TLD-Bearclawknife\inspection\`
- [Not Started] Özellikle reinstall-qa, manager-final-qa, manager-third-qa ve manager-scroll-qa klasörlerindeki mevcut kayıtları incele.
- [Not Started] Daha önce başarılı şekilde tamamlanmış testleri gereksiz yere baştan geliştirme. Ancak son değişikliklerin etkilediği kritik işlemleri yeniden doğrula.

## 4. Self-update sistemi

**Partially Completed** — Official source matching in ReleaseChecks.cs and protected in-place replacement in ApplyPackage.ps1. Historical local update test: inspection/reinstall-qa/self-restart.log. New GitHub-to-recovery test remains open.

- [Not Started] Mod Manager'ın kendi güncellemelerini güvenli şekilde yapabilmesi önemli bir özelliktir.
- [Not Started] Önceki kontrollü test kaydı:
- [Not Started] `C:\TLD-Bearclawknife\inspection\reinstall-qa\self-restart.log`
- [Not Started] Bu kayıtta kontrollü Steam yeniden başlatmasından sonra Mod Manager v0.9.1'in yüklendiği doğrulandı.
- [Not Started] Ancak önceki test yerel aday DLL ile yapılmıştı. GitHub üzerinden güncelleme keşfi ve indirme işlemleri bu testin kapsamında değildi.
- [Not Started] Son oturumlarda ReleaseChecks.cs ve ApplyPackage.ps1 üzerinde self-update ile ilgili geliştirmeler yapıldı.
- [Not Started] Mevcut uygulamayı incele ve aşağıdaki akışın tamamını güvenli hale getir:
- [Not Started] Resmî TLDModManager GitHub repository'sinden yeni sürümün algılanması.
- [Not Started] Mevcut sürüm ile yeni sürümün karşılaştırılması.
- [Not Started] Update Available durumunun doğru gösterilmesi.
- [Not Started] Kullanıcıya güncelleme bilgilerinin sunulması.
- [Not Started] Doğru release asset'inin indirilmesi.
- [Not Started] SHA-256 ve DLL kimliğinin doğrulanması.
- [Not Started] Çalışan DLL'nin doğrudan değiştirilmemesi.
- [Not Started] Güncellemenin Pending Restart olarak hazırlanması.
- [Not Started] Oyun tamamen kapandıktan sonra bağımsız helper üzerinden uygulanması.
- [Not Started] Eski çalışan DLL'nin yedeklenmesi.
- [Not Started] Oyunun güvenli şekilde yeniden başlatılması.
- [Not Started] Yeni Mod Manager sürümünün gerçekten yüklenmesinin doğrulanması.
- [Not Started] Başarısız güncelleme durumunda recovery ve rollback yapılabilmesi.
- [Not Started] Repository bağlantıları, ayarlar, mod kayıtları, yedekler ve işlem geçmişi korunmalı.
- [Not Started] Mod Manager'ın normal bir mod gibi yanlışlıkla devre dışı bırakılması veya kaldırılması engellenmeye devam etmeli.
- [Not Started] Yayımlanmamış geliştirme DLL'lerinin resmî release hash'iyle eşleşmemesi nedeniyle self-update doğrulamasının nasıl çalıştığını değerlendir.
- [Not Started] Güvenlik kontrollerini gevşetmeden gerçek güncelleme senaryosunu test edebilecek kontrollü bir yöntem oluştur.
- [Not Started] Test için kullanıcıların göreceği sahte bir stable release yayımlama.
- [Not Started] Self-update özelliğini yalnızca dokümantasyondan kaldırarak sorunu çözülmüş kabul etme.
- [Not Started] Recovery mekanizması mümkün olduğunca oyundan bağımsız çalışabilmeli. Yeni DLL nedeniyle oyun veya MelonLoader hiç yüklenemiyorsa kullanıcı eski çalışan sürüme dönebilmelidir.
- [Not Started] Otomatik olarak tespit edilemeyen process crash senaryoları varsa bunları açıkça belgele.

## 5. Oyun başlangıcı ve siyah ekran sorunu

**Partially Completed** — Current candidate loaded in Steam log at 16:41:53. Earlier baseline visually passed. The same Steam session reported a completed metadata check at 16:43:31. Current visual result and original black-screen cause remain open.

- [Not Started] Önceki oturumlarda bir test DLL'si ile siyah ekran sorunu yaşanmıştı. Ancak şu anda güncel yerel kaynak koddan derlenen DLL oyun içerisinde çalışıyor.
- [Not Started] Bu nedenle çalışan sürümü gereksiz yere bozma.
- [Not Started] Önceki siyah ekranın nedenini mevcut loglar ve derleme farklılıkları üzerinden araştır.
- [Not Started] Gerekirse kontrollü karşılaştırma yap:
- [Not Started] Mod Manager olmadan oyun.
- [Not Started] Önceki bilinen çalışan DLL ile oyun.
- [Not Started] Güncel aday DLL ile oyun.
- [Not Started] MelonLoader loglarını, assembly yüklenmesini, main menu ve survival menu davranışlarını kontrol et.
- [Not Started] Siyah ekranın Mod Manager kaynaklı olduğu kanıtlanmadan rastgele kod değişiklikleri yapma.
- [Not Started] Kullanıcının mevcut modlarını, ayarlarını ve save dosyalarını koru.
- [Not Started] Test için yapılan geçici mod değişikliklerini test sonunda geri al.

## 6. Dinamik oyun sürümü ve compatibility sistemi

**Partially Completed** — CatalogCompatibility.cs builds and 18 isolated cases passed. Live labels and catalog overrides remain open.

- [Not Started] Uyumluluk değerlendirmesi çalışma anında algılanan gerçek oyun sürümüne bağlı olmalıdır.
- [Not Started] Browse Mods içerisinde aşağıdaki etiketler kullanılmalı:
- [Not Started] Working on TLD 2.61
- [Not Started] Still Working on TLD 2.61
- [Not Started] Not Tested on TLD 2.61
- [Not Started] Not Working on TLD 2.61
- [Not Started] Unknown
- [Not Started] Buradaki 2.61 yalnızca örnektir. Oyun sürümü sabit kodlanmamalıdır.
- [Not Started] `Tested:` yerine `Last Tested:` kullanılmalıdır.
- [Not Started] Oyun 2.62 veya daha yeni bir sürüme güncellendiğinde etiketler ve uyumluluk değerlendirmeleri otomatik olarak değişmelidir.
- [Not Started] Kurallar:
- [Not Started] Working: Mevcut oyun sürümünde çalıştığı doğrulanmış.
- [Not Started] Still Working: Katalog verisi mevcut oyun sürümünü açıkça kapsıyor.
- [Not Started] Not Tested: Mod katalogda mevcut ancak şu anki oyun sürümünde test edildiği doğrulanmamış.
- [Not Started] Not Working: Mevcut oyun sürümünde çalışmadığı doğrulanmış.
- [Not Started] Unknown: Yeterli katalog veya sürüm bilgisi bulunmuyor.
- [Not Started] Eski bir oyun sürümündeki Working veya Not Working durumu yeni sürüme otomatik olarak taşınmamalıdır.
- [Not Started] Geçersiz oyun sürümünde `Working on TLD Unknown` gibi anlamsız ifadeler gösterilmemelidir.
- [Not Started] Not Tested ve Unknown durumlarında uygun uyarı ile kuruluma izin verilebilir.
- [Not Started] Mevcut sürümde Not Working olduğu doğrulanmış modların kurulumu engellenmelidir.
- [Not Started] Update Available, compatibility durumundan bağımsız bir bilgidir.
- [Not Started] TLD Mods kataloğunun gerçek API verilerini kullan:
- [Not Started] https://tldmods.net/api.json?details
- [Not Started] Override bilgilerini gerektiğinde doğru şekilde değerlendir:
- [Not Started] https://raw.githubusercontent.com/TLD-Mods/ModLists/master/SiteData.json
- [Not Started] Katalogdaki `Status.working`, `TestedOn.tld`, `TestedOn.ml` ve geçerli sürüm override bilgilerini doğru yorumla.
- [Completed] Önceki 18 compatibility simülasyonunu koru, incele ve gerekirse genişlet. **Kanıt:** CompatibilityStatusTests.cs güncel CatalogCompatibility.cs ile derlendi: 18 compatibility cases passed.
- [Not Started] Gerçek oyun arayüzünde de etiketlerin doğru göründüğünü doğrula.

## 7. Manage Mod compatibility bilgileri

**Partially Completed** — ManagerDetails.cs contains current/tested fields. CatalogCompatibility.SameLoaderVersion normalizes trailing zeros separately from assembly identity. The source-built suite now passes 21 cases, including loader trailing-zero equivalence, nonzero revision mismatch and unknown loader handling. Live UI remains open.

- [Not Started] Manage Mod içerisinde aşağıdaki beş bilgi ayrı ayrı bulunmalı:
- [Not Started] Current Game Version
- [Not Started] Last Tested Game Version
- [Not Started] Current MelonLoader Version
- [Not Started] Last Tested MelonLoader Version
- [Not Started] Compatibility
- [Not Started] Eksik bilgiler Unknown olarak gösterilmeli. Tahmin yapılmamalı.
- [Not Started] MelonLoader 0.7.2 ile 0.7.2.0 gibi eşdeğer katalog sürüm gösterimleri doğru normalize edilmeli.
- [Not Started] Ancak gerçek DLL assembly identity doğrulamasında farklı assembly sürümlerini yanlışlıkla eşdeğer kabul etme.
- [Not Started] Katalog uyumluluğu ve gerçek runtime assembly uyumluluğu birbirinden ayrı değerlendirilmelidir.

## 8. GitHub API rate-limit ve offline cache

**Partially Completed** — DllPackage.cs persists cooldown and ReleaseChecks.cs retains verified cache. Cold restart and concurrent duplicate request behavior remain open.

- [Not Started] Önceki oturumlarda GitHub anonymous API kotasının dolması nedeniyle HTTP 403 hataları yaşandı.
- [Not Started] Rate-limit yönetimi için DllPackage.cs, ManagerMessages.cs ve ReleaseChecks.cs üzerinde yapılan güncel geliştirmeleri koru ve doğrula.
- [Not Started] Sistem:
- [Not Started] Aynı repository için gereksiz tekrar isteklerini önlemeli.
- [Not Started] Eşzamanlı aynı istekleri mümkün olduğunca birleştirmeli.
- [Not Started] Repository ve release bilgilerini cache üzerinden yönetmeli.
- [Not Started] Rate-limit reset zamanını response header üzerinden belirlemeli.
- [Not Started] Rate-limit bilgisini UserData altında kalıcı olarak saklamalı.
- [Not Started] Oyun yeniden başlatıldığında bu bilgiyi korumalı.
- [Not Started] Kota dolduğunda sürekli başarısız istek göndermemeli.
- [Not Started] Normal bağlantı hataları ile rate-limit hatalarını ayırt etmeli.
- [Not Started] Kullanıcıya anlaşılır hata ve bekleme bilgisi göstermeli.
- [Not Started] Son doğrulanmış cache verilerini bağlantı hatası nedeniyle silmemeli.
- [Not Started] Cache verisinin güncel olup olmadığını doğru göstermeli.
- [Not Started] Kota yenilendiğinde normal çalışma düzenine dönmeli.
- [Not Started] Offline veya geçici bağlantı hatasında bütün modların bilgileri gereksiz yere Unknown durumuna düşmemeli.
- [Not Started] Ancak eski cache verileri yeni bir release'in güvenli şekilde doğrulandığı anlamına gelmemelidir.
- [Not Started] Güvenli kurulum veya güncelleme için gerekli doğrulama yapılamıyorsa ilgili işlemi engelle ve nedenini göster.
- [Not Started] Gerçek rate-limit veya kontrollü simülasyon üzerinden yeniden başlatma sonrası kalıcılığı test et.

## 9. Browse Mods davranışları

**Partially Completed** — InstallUI.cs integrated from local source. Current live scrolling, filters and cancellation remain open.

- [Not Started] Browse Mods içerisinde kurulum butonları modun gerçek durumuna göre çalışmalıdır.
- [Not Started] Install: Yeşil ve aktif.
- [Not Started] Installed: Yeşil ancak pasif. Mod disabled olsa bile Installed olarak gösterilmeli.
- [Not Started] Install Pending: Sarı ve pasif.
- [Not Started] Not Working: Kırmızı ve pasif, yalnızca mevcut oyun sürümünde uyumsuzluk doğrulanmışsa.
- [Not Started] Unavailable: Gri ve pasif, nedeni anlaşılır şekilde gösterilmeli.
- [Not Started] Not Tested ve Unknown durumlarında uygun uyarı ile kurulum yapılabilmeli.
- [Not Started] Ayrı bir Manual Install butonu ekleme. Mevcut repository ve release resolver mekanizmasını kullan.
- [Not Started] Kurulum Review ekranından Cancel ile çıkıldığında Browse Mods ekranına dönülmeli ve önceki arama metni, filtreler ve scroll konumu mümkün olduğunca korunmalıdır.
- [Not Started] Mod kataloğunun tamamı erişilebilir olmalı.
- [Not Started] Scroll ile son moda kadar ulaşılabilmeli.

## 10. BetterFlasks ve çok dosyalı paket desteği

**Partially Completed** — GitHub release metadata examined. Authoritative complete package layout and live operations remain unverified. Keep the existing install gate.

- [Not Started] BetterFlasks v1.0.1 daha önce `This release requires multiple files` nedeniyle Unavailable olarak gösteriliyordu.
- [Not Started] Repository:
- [Not Started] https://github.com/hzb1130/BetterFlasks
- [Not Started] Güncel katalog verisini ve gerçek dağıtım dosyalarını incele.
- [Not Started] Birden fazla dosya içeren modlar için güvenli paket desteğinin mevcut durumunu değerlendir.
- [Not Started] Desteklenebilen paketlerde:
- [Not Started] Gerekli bütün dosyalar doğru şekilde belirlenmeli.
- [Not Started] Dosya kimlikleri ve bütünlükleri doğrulanmalı.
- [Not Started] Dosya yolları güvenli olmalı.
- [Not Started] ZIP path traversal ve geçersiz dosya yolları engellenmeli.
- [Not Started] Review Installation ekranında gerekli bütün dosyalar gösterilmeli.
- [Not Started] Kurulum yarıda kalırsa güvenli rollback yapılabilmeli.
- [Not Started] Update, Reinstall, Uninstall ve Restore paket bütünlüğünü korumalı.
- [Not Started] Kullanıcı tarafından oluşturulan ayarlar ve veriler yanlışlıkla silinmemeli.
- [Not Started] Başka modlara ait dosyalar değiştirilmemeli veya silinmemeli.
- [Not Started] BetterFlasks için güvenilir release asset'i, gerekli dosyalar veya doğrulama bilgileri bulunamıyorsa kurulum engelini koru.
- [Not Started] Sırf bu modu kurabilmek için SHA-256 veya paket güvenlik kontrollerini gevşetme.

## 11. Repository bağlantı sistemi

**Partially Completed** — Steam baseline log showed Smart Fire Starting disconnect/reconnect and refresh. Test Kit separation and persistence after restart remain open.

- [Not Started] GitHub bağlantı sistemi aşağıdaki senaryoları doğru desteklemeli:
- [Not Started] GitHub repository ana adresi.
- [Not Started] Doğrudan release adresi.
- [Not Started] Doğru DLL asset'inin bulunması.
- [Not Started] Aynı repository içerisindeki farklı modlar.
- [Not Started] Release tag prefix.
- [Not Started] Prerelease tercihi.
- [Not Started] Verify & Save.
- [Not Started] Disconnect Repository.
- [Not Started] Özellikle Smart Fire Starting ve Smart Fire Test Kit senaryosunu koru.
- [Not Started] Her ikisi aynı repository içerisinde bulunabilir:
- [Not Started] https://github.com/gizlikodlar/SmartFireStarting
- [Not Started] Ana mod:
- [Not Started] SmartFireStarting.dll
- [Not Started] Normal release akışı.
- [Not Started] Test Kit:
- [Not Started] SmartFireTestKit.dll
- [Not Started] `testkit-` tag prefix.
- [Not Started] Prerelease tercihi.
- [Not Started] Bir modun güncellemesi yanlışlıkla diğer modun DLL'sini indirmemeli.
- [Not Started] Disconnect Repository işlemi kalıcı olmalı.
- [Not Started] Ancak önceki repository adresi, DLL seçimi, tag prefix ve prerelease tercihi hatırlanmalı.
- [Not Started] Kullanıcı tekrar bağlantı kurmak istediğinde bu bilgiler otomatik doldurulabilir.
- [Not Started] Verify & Save yapılmadan bağlantı kendiliğinden yeniden etkinleştirilmemeli.

## 12. Dependency management

**Partially Completed** — DependencyGraph.cs and related UI exist. Current transitive, conflict and group tests remain open.

- [Not Started] Mevcut dependency sisteminin bütün davranışlarını koru ve doğrula.
- [Not Started] Kurulum sırasında:
- [Not Started] Eksik doğrudan ve dolaylı bağımlılıklar belirlenmeli.
- [Not Started] Gerekli bağımlılıklar kurulum planına eklenmeli.
- [Not Started] Disabled bağımlılıkların etkinleştirilmesi kullanıcıya sunulmalı.
- [Not Started] Aynı bağımlılık birden fazla kez kurulmamalı.
- [Not Started] Circular dependency tespit edilmeli.
- [Not Started] Dependency version conflict tespit edilmeli.
- [Not Started] Kurulum sırası bağımlılıklara uygun olmalı.
- [Not Started] Review Installation ekranında bütün plan gösterilmeli.
- [Not Started] Kullanıcı onayı olmadan bağımlılık işlemleri uygulanmamalı.
- [Not Started] Disable ve Uninstall sırasında:
- [Not Started] Aktif doğrudan ve dolaylı dependent modlar belirlenmeli.
- [Not Started] Kullanıcıya etkilenecek modlar gösterilmeli.
- [Not Started] Cancel veya uygun grup işlemi sunulmalı.
- [Not Started] Bağımlılık kaldırılırken dependent modlar sessizce silinmemeli.
- [Not Started] Gerekirse aktif dependent modlar disabled yapılmalı.
- [Not Started] Zaten disabled olan modların durumu gereksiz yere değiştirilmemeli.
- [Not Started] Grup işlemleri tutarlı şekilde iptal edilebilmeli.
- [Not Started] Bir bağımlılığı yeniden etkinleştirmek, bütün dependent modları otomatik olarak etkinleştirmemelidir.
- [Not Started] Bir dependent mod etkinleştirildiğinde yalnızca gerekli bağımlılıklar ve seçilen mod etkinleştirilmelidir.
- [Not Started] Required By bölümünde bütün bilinen dependent modlar ve Enabled/Disabled durumları gösterilmelidir.
- [Not Started] Önceki ModSettings, ArrowModRenewed, AnimalRespawnTimeMod ve DeveloperConsole testlerinden yararlan.

## 13. Update, Reinstall ve Version History

**Partially Completed** — Current source contains file update, transfer and version history paths. Targeted regression remains open.

- [Not Started] Update from File işlemi Windows'un gerçek Downloads klasörünü kullanabilmeli.
- [Not Started] DLL ve desteklenen ZIP paketleri güvenli şekilde işlenmeli.
- [Not Started] Yanlış mod DLL'si seçildiğinde işlem reddedilmeli.
- [Not Started] Mevcut kurulu dosyanın hash'i değişmemeli ve Pending Restart oluşturulmamalı.
- [Not Started] Doğru dosya seçildiğinde önceki hata mesajı temizlenmeli.
- [Not Started] Reinstall from GitHub:
- [Not Started] Mevcut kurulu sürümün aynısını indirmeli.
- [Not Started] Doğru repository, DLL asset, tag prefix ve prerelease tercihlerini kullanmalı.
- [Not Started] Mevcut sürüm bulunamıyorsa başka bir sürümü sessizce yüklememeli.
- [Not Started] Güvenli yedek oluşturmalı.
- [Not Started] Pending Restart mekanizmasını kullanmalı.
- [Not Started] Update All:
- [Not Started] Gerçekten güncellemesi bulunan uygun modları içermeli.
- [Not Started] Bağımlılık sırasını dikkate almalı.
- [Not Started] Circular dependency veya version conflict durumlarını güvenli şekilde yönetmeli.
- [Not Started] Kullanıcıya gerçek güncelleme planını göstermeli.
- [Not Started] Disabled mod güncellendiğinde disabled kalmalı.
- [Not Started] Version History:
- [Not Started] Mevcut sürüm doğru gösterilmeli.
- [Not Started] Local Backup ve GitHub release bilgileri doğru ayrılmalı.
- [Not Started] Eski sürüme dönme işlemi gerçek runtime compatibility kontrolünden geçmeli.
- [Not Started] En fazla beş görünür kayıt korunmalı.
- [Not Started] Daha fazla kayıt varsa mevcut scroll sistemi kullanılmalı.
- [Not Started] Başarısız restore işlemi mevcut çalışan DLL'yi değiştirmemeli.

## 14. Dosya güvenliği, backup ve rollback

**Partially Completed** — RejectSelf.ps1 passed. Isolated replacement verified old and new hashes. Package recovery and settings preservation tests remain open.

- [Not Started] Mevcut güvenlik mekanizmalarını denetle.
- [Not Started] Özellikle:
- [Not Started] SHA-256 doğrulaması.
- [Not Started] DLL assembly identity doğrulaması.
- [Not Started] Gerçek runtime assembly reference compatibility.
- [Not Started] Yanlış DLL reddi.
- [Not Started] Bozuk DLL reddi.
- [Not Started] Bozuk ZIP reddi.
- [Not Started] Güvensiz dosya yollarının reddi.
- [Not Started] Paket dosya çakışmaları.
- [Not Started] Eksik dependency.
- [Not Started] İşlem yarıda kesildiğinde recovery.
- [Not Started] Başarısız işlem sonrası rollback.
- [Not Started] Kullanıcı ayarlarının korunması.
- [Not Started] Eski çalışan dosyaların birebir yedeklenmesi.
- [Not Started] Runtime assembly compatibility kontrolü eski DLL'nin reference listesini körü körüne esas almamalı. Gerçek kurulu runtime ortamını değerlendirmeli.
- [Not Started] Önceki ModSettings 2.2.5, AnimalRespawnTimeMod 1.4.1, AbsoluteCinema ve AdaptiveArsenal testlerinden yararlan.
- [Not Started] Güvenlik nedeniyle engellenen işlemlerde kullanıcıya anlaşılır bir neden göster.
- [Not Started] View Error üzerinden ayrıntılı teknik bilgiye erişilebilmeli.
- [Not Started] Dismiss hata mesajını temizlemeli.
- [Not Started] Retry uygun işlemi yeniden denemeli.
- [Not Started] Hata mesajı başka bir modun işlem durumuna taşınmamalı.
- [Not Started] Hydrate gibi modların oluşturduğu JSON ayar dosyaları uninstall veya update işlemlerinde yanlışlıkla silinmemeli.
- [Not Started] Backup ve restore sırasında kullanıcı ayarlarının korunmasını gerçek dosya hash'leriyle doğrula.

## 15. Pending Restart ve işlem durumları

**Partially Completed** — Existing pending operations code preserved. Current UI and group cancellation remain open.

- [Not Started] Mevcut Pending Restart sistemi korunmalı.
- [Not Started] Aşağıdaki mesajlar uygun işlem için sarı renkte ve tek satır olarak gösterilmeli:
- [Not Started] Install Pending (Restart Required)
- [Not Started] Update Pending (Restart Required)
- [Not Started] Uninstall Pending (Restart Required)
- [Not Started] Enable Pending (Restart Required)
- [Not Started] Disable Pending (Restart Required)
- [Not Started] Restore Pending (Restart Required)
- [Not Started] Reinstall Pending (Restart Required)
- [Not Started] Metin küçültülerek okunamaz hale getirilmemeli veya gereksiz şekilde kırpılmamalı.
- [Not Started] Pending işlem sırasında çakışan Update, Reinstall veya diğer işlemler engellenmeli.
- [Not Started] Cancel Pending Operation gerçek işlem planını güvenli şekilde iptal etmeli.
- [Not Started] Grup işlemlerinde yalnızca bir kısmın iptal edilmesi nedeniyle tutarsız dependency durumu oluşmamalı.
- [Not Started] Enabled ve Disabled durumu ile Pending durumu birbirinden ayrı değerlendirilmelidir.
- [Not Started] Enabled yeşil, Disabled kırmızı gösterilmeli.
- [Not Started] Gereksiz Load Status satırı ekleme. Gerçek Load Failed durumu varsa kullanıcıya göster.
- [Not Started] Restart Game ve işlem uygulama mekanizması dosyaları oyun tamamen kapanmadan değiştirmemeli.

## 16. Kullanıcı arayüzü ve mevcut tasarımın korunması

**Partially Completed** — Existing UI sources and icons integrated. Current visual and resolution checks remain open.

- [Not Started] Mevcut UI üzerinde uzun süre çalıştık. Tasarımı baştan oluşturmanı istemiyorum.
- [Not Started] Aşağıdaki özellikleri koru:

### Ana ekran

- [Not Started] Mod listesinin alfabetik sıralaması.
- [Not Started] Mevcut ince scrollbar.
- [Not Started] Restart Game ve Update All butonlarının yuvarlatılmış, çerçeveli tasarımı.
- [Not Started] Installed, Updates Available ve Pending bilgileri.
- [Not Started] Durum renkleri.
- [Not Started] Mevcut yazı boyutları ve genel yerleşim.

### Scrollbar sistemi

- [Not Started] Daha önce bütün pencerelere ortak scrollbar uygulanması ciddi görsel ve işlevsel sorunlara neden olmuştu.
- [Not Started] Bu değişiklik geri alındı.
- [Not Started] Ana ekran kendi mevcut scrollbar sistemini kullanmalı.
- [Not Started] Browse Mods kendi mevcut scrollbar sistemini kullanmalı.
- [Not Started] Diğer pencereler mevcut scroll davranışlarını korumalı.
- [Not Started] Bütün pencerelere yeniden ortak scrollbar sistemi uygulama.
- [Not Started] İçerik pencereye sığıyorsa scrollbar gösterilmemeli.
- [Not Started] Mouse wheel ve scrollbar drag düzgün çalışmalı.

### Modal pencereler

- [Not Started] Modal açıldığında arka plan karartılmalı.
- [Not Started] Modal pencerenin ince ve belirgin çerçevesi korunmalı.
- [Not Started] Arka plandaki kontroller modal açıkken etkileşim almamalı.
- [Not Started] Modal içerik arka planla birbirine karışmamalı.
- [Not Started] Gereksiz boşluklar oluşmamalı.
- [Not Started] Sürekli yanıp sönen veya dikkat dağıtan animasyonlar ekleme.

### Add Mod

- [Not Started] Mevcut dört seçenek korunmalı:
- [Not Started] Browse Mods
- [Not Started] Install from File
- [Not Started] Install from GitHub
- [Not Started] Restore from Backup
- [Not Started] Pencere kompakt ve içeriğe uygun yükseklikte olmalı.
- [Not Started] İkonlar düzgün hizalanmalı.
- [Not Started] Sol tarafta uygun yeşil ikon, sağ tarafta gerçek chevron/ok bulunmalı.
- [Not Started] İkon çizgileri pencerenin veya butonun dışına taşmamalı.
- [Not Started] Gerekirse düzgün şeffaf ikon texture'ları kullan.
- [Not Started] Emoji kullanma.
- [Not Started] GitHub seçeneğinde mümkünse gerçek GitHub ikonunu kullan.

### Manage Mod

- [Not Started] Pencere içeriğe uygun dinamik yükseklikte olmalı.
- [Not Started] Ekranın kullanılabilir alanının yaklaşık %90'ını aşmamalı.
- [Not Started] İçerik sığmadığında mevcut scroll sistemi kullanılmalı.
- [Not Started] Header ve Close kontrolü erişilebilir kalmalı.
- [Not Started] Uninstall butonu alt bölümde ortalanmış ve kırmızı olmalı.
- [Not Started] Dependencies ve Required By bölümleri görsel olarak ayrılmalı.
- [Not Started] Repository bağlantısı arka plansız, yeşil ve tıklanabilir yazı olmalı.
- [Not Started] Release Asset etiketi korunmalı.
- [Not Started] Version History en fazla beş görünür kayıt göstermeli.
- [Not Started] Update from File ve Reinstall from GitHub butonları aynı boyut ve hizaya sahip olmalı.
- [Not Started] Update from File aktifken nötr gri arka plan ve beyaz yazı kullanılmalı.
- [Not Started] Aktif bir buton disabled gibi soluk görünmemeli.

### Review, Confirm ve Error pencereleri

- [Not Started] İçeriğe uygun pencere yüksekliği.
- [Not Started] Başlık ve bölümler arasında uygun divider.
- [Not Started] Sol tarafta bilgi etiketi, sağ tarafta gerçek değer.
- [Not Started] Gerçek işlem planı.
- [Not Started] Uygun warning ve error ikonları.
- [Not Started] Backup doğrulandıysa anlaşılır yeşil bilgi.
- [Not Started] Restart uyarısı sarı.
- [Not Started] Hatalar kırmızı.
- [Not Started] Cancel solda, işlem onayı sağda.
- [Not Started] Onay butonları yapılacak işlemi açıkça belirtmeli.
- [Not Started] Error ekranlarında Close ve uygun durumlarda Retry bulunmalı.
- [Not Started] Bütün ikonların gerçek oyun içerisinde düzgün çizildiğini kontrol et. Daha önce bazı ikonlarda pencere dışına taşan çizgiler oluşmuştu.
- [Not Started] Farklı çözünürlüklerde clipping, scroll, buton hizalaması, metin taşması ve modal davranışını kontrol et.
- [Not Started] Gerçek bir görsel sorun bulunmadıkça mevcut tasarımı değiştirme.

## 17. Uzun vadeli mimari ve gelecekteki TLD güncellemeleri

**Partially Completed** — External helper and catalog classification are separate from UI. Hook failure isolation and recovery architecture audit remain open.

- [Not Started] Bu Mod Manager'ın her The Long Dark güncellemesinde bozulmasını istemiyorum.
- [Not Started] Mimariyi ayrıntılı olarak değerlendir:
- [Not Started] Harmony patch bağımlılıkları.
- [Not Started] IL2CPP API bağımlılıkları.
- [Not Started] Unity API bağımlılıkları.
- [Not Started] MelonLoader sürüm bağımlılıkları.
- [Not Started] Oyun menüleri ve UI hook'ları.
- [Not Started] Sabit kodlanmış oyun sürümleri.
- [Not Started] Katalog API değişiklikleri.
- [Not Started] GitHub API değişiklikleri.
- [Not Started] Hata izolasyonu.
- [Not Started] Güvenli fallback davranışı.
- [Not Started] Self-update ve recovery sisteminin oyundan bağımsızlığı.
- [Not Started] Mümkün olduğunca aşağıdaki sistemleri değişken oyun API'lerinden bağımsız tut:
- [Not Started] Dosya yönetimi.
- [Not Started] Repository yönetimi.
- [Not Started] Dependency resolution.
- [Not Started] Paket doğrulama.
- [Not Started] Backup.
- [Not Started] Recovery.
- [Not Started] Update.
- [Not Started] Cache.
- [Not Started] Oyun menüsü veya UI hook değiştiğinde bütün sistemin veya oyunun çökmesini önlemeye çalış.
- [Not Started] Bir UI hook başarısız olursa güvenli şekilde devre dışı kalabilmeli ve hata loglanmalı.
- [Not Started] Oyun sürümü değiştiğinde compatibility değerlendirmesi otomatik olarak yenilenmeli.
- [Not Started] Sadece sürüm değişti diye daha önce kurulu bütün modları otomatik olarak disabled yapma.
- [Not Started] Gelecekteki oyun güncellemelerine dayanıklılığı artıracak düşük riskli mimari iyileştirmeleri uygula.
- [Not Started] Büyük ve riskli bir mimari değişiklik gerekiyorsa önce bana bildir.
- [Not Started] Gelecekteki bütün oyun sürümleriyle kesin uyumluluk garantisi verme. Gerçek teknik sınırlamaları ARCHITECTURE.md içerisinde açıkça belirt.

## 18. Kapsamlı regression testleri

**Partially Completed** — Fresh compatibility harness passed 18 cases. Historical restart test and isolated digest rejection recorded. Full live matrix remains open.

- [Not Started] Stable release öncesinde aşağıdaki özelliklerin mevcut durumunu denetle ve test et:
- [Not Started] Oyun başlangıcı ve Mod Manager yüklenmesi.
- [Not Started] Main Menu ve Survival Menu.
- [Not Started] Browse Mods.
- [Not Started] Katalog verilerinin güncellenmesi.
- [Not Started] Add Mod.
- [Not Started] Install from File.
- [Not Started] Install from GitHub.
- [Not Started] Restore from Backup.
- [Not Started] DLL kurulumu.
- [Not Started] ZIP kurulumu.
- [Not Started] Güvenli çok dosyalı paket kurulumu.
- [Not Started] Update from File.
- [Not Started] Update from GitHub.
- [Not Started] Update All.
- [Not Started] Reinstall from GitHub.
- [Not Started] Version History.
- [Not Started] Eski sürüme dönme.
- [Not Started] Enable ve Disable.
- [Not Started] Uninstall.
- [Not Started] Pending Restart.
- [Not Started] Cancel Pending Operation.
- [Not Started] Restart Game.
- [Not Started] Repository bağlantısı.
- [Not Started] Disconnect Repository.
- [Not Started] Repository bilgilerinin hatırlanması.
- [Not Started] Aynı repository içindeki farklı modların ayrılması.
- [Not Started] Tag prefix ve prerelease.
- [Not Started] Dependency resolution.
- [Not Started] Required By.
- [Not Started] Eksik dependency kurulumu.
- [Not Started] Disabled dependency etkinleştirme.
- [Not Started] Recursive dependency resolution.
- [Not Started] Circular dependency protection.
- [Not Started] Dependency version conflict protection.
- [Not Started] Dependency Disable ve Uninstall koruması.
- [Not Started] Grup işlemlerinin iptali.
- [Not Started] SHA-256 doğrulaması.
- [Not Started] Yanlış DLL reddi.
- [Not Started] Bozuk DLL ve ZIP reddi.
- [Not Started] Runtime assembly compatibility.
- [Not Started] Backup ve rollback.
- [Not Started] Kullanıcı ayarlarının korunması.
- [Not Started] Offline cache.
- [Not Started] GitHub rate-limit kalıcılığı.
- [Not Started] Dinamik oyun sürümü ve compatibility.
- [Not Started] Self-update.
- [Not Started] Başarısız self-update sonrası recovery.
- [Not Started] UI, scrollbar ve modal davranışları.
- [Not Started] Önceki başarılı testlerden yararlan ancak güncel aday DLL'yi etkileyen kritik işlemleri yeniden doğrula.
- [Not Started] Otomatik test, kontrollü simülasyon, izole dosya testi ve gerçek Steam oyun testi sonuçlarını birbirinden ayır.
- [Not Started] Yapılmayan bir testi başarılı olarak raporlama.
- [Not Started] Gerçek oyun içerisinde test edilmemiş bir özelliği tamamen doğrulanmış kabul etme.
- [Not Started] Test için oluşturulan geçici dosyaları ve modları temizle. Kullanıcının mevcut oyun ortamını koru.

## 19. Profesyonel İngilizce README ve kullanıcı dokümantasyonu

**Partially Completed** — Existing README and architecture are available. Stable documentation and verified claims remain open.

- [Not Started] GitHub sayfasını v1.0.0 stable sürümüne uygun, profesyonel ve anlaşılır hale getir.
- [Not Started] README İngilizce olmalı.
- [Not Started] Aşağıdaki konuları kapsamalı:
- [Not Started] Mod Manager'ın amacı.
- [Not Started] Temel özellikleri.
- [Not Started] Kurulum gereksinimleri.
- [Not Started] Gerçekten test edilmiş TLD ve MelonLoader sürümleri.
- [Not Started] Download ve installation.
- [Not Started] Quick Start.
- [Not Started] Ana ekran.
- [Not Started] Browse Mods.
- [Not Started] Compatibility durumlarının anlamları.
- [Not Started] Add Mod yöntemleri.
- [Not Started] Install from File.
- [Not Started] Install from GitHub.
- [Not Started] Restore from Backup.
- [Not Started] Repository bağlantıları.
- [Not Started] Tag prefix ve prerelease seçenekleri.
- [Not Started] Manage Mod.
- [Not Started] Dependency management.
- [Not Started] Required By.
- [Not Started] Update from File.
- [Not Started] Update from GitHub.
- [Not Started] Update All.
- [Not Started] Reinstall.
- [Not Started] Version History.
- [Not Started] Backup ve Restore.
- [Not Started] Enable ve Disable.
- [Not Started] Uninstall.
- [Not Started] Pending Restart.
- [Not Started] Self-update.
- [Not Started] Recovery.
- [Not Started] Dosya güvenliği ve SHA-256 doğrulaması.
- [Not Started] Offline cache ve GitHub rate-limit davranışı.
- [Not Started] Troubleshooting.
- [Not Started] FAQ.
- [Not Started] Credits.
- [Not Started] License.
- [Not Started] README çok fazla uzuyorsa ayrıntılı kullanıcı rehberini ayrı bir GUIDE.md dosyasına taşı.
- [Not Started] TLD Mods kataloğuna uygun kredi ver:
- [Not Started] https://tldmods.net/
- [Not Started] Mod Manager'ın resmî Hinterland ürünü olmadığını açıkça belirt.
- [Not Started] Yalnızca gerçekten mevcut ve doğrulanmış özellikleri destekleniyor olarak göster.
- [Not Started] Beta sürümünde bulunmayan geliştirmeleri mevcut public beta sürümünün özellikleri gibi sunma.
- [Not Started] README, CHANGELOG, TESTING ve ARCHITECTURE belgeleri gerçek kaynak kodla tutarlı olmalı.
- [Not Started] Önceki self-update dokümantasyonu ile kaynak kod arasındaki tutarsızlık tekrar yaşanmamalı.

## 20. GitHub görselleri ve badge'ler

**Not Started** — Fresh stable screenshots and final badges remain open.

- [Not Started] README içerisinde gerçek ve güncel oyun içi ekran görüntüleri kullanılmalı.
- [Not Started] Görselleri uygun şekilde `docs/images/` altında sakla.
- [Not Started] Mümkünse aşağıdaki ekranların görüntülerini oluştur:
- [Not Started] Ana Mod Manager ekranı.
- [Not Started] Browse Mods.
- [Not Started] Add Mod.
- [Not Started] Manage Mod.
- [Not Started] Repository bağlantı ekranı.
- [Not Started] Review Installation.
- [Not Started] Dependency management.
- [Not Started] Update All.
- [Not Started] Version History.
- [Not Started] Backup veya Restore.
- [Not Started] Pending Restart.
- [Not Started] Her ekranın görüntüsünü kullanmak zorunda değilsin. En açıklayıcı ve profesyonel olanları seç.
- [Not Started] README'nin üst bölümünde ana Mod Manager ekranının kaliteli bir görüntüsü bulunmalı.
- [Not Started] Eski beta ekran görüntülerini yeni stable sürümün görüntüleri olarak kullanma.
- [Not Started] Mockup veya sahte oyun ekranı oluşturma.
- [Not Started] Görsellerde kişisel bilgiler, özel dosya yolları veya erişim bilgileri bulunmamalı.
- [Not Started] Mevcut Star ve Watch badge tasarımlarını koru.
- [Not Started] Uygun şekilde şu badge'leri değerlendir:
- [Not Started] Latest Release.
- [Not Started] Total Downloads.
- [Not Started] MelonLoader.
- [Not Started] Tested TLD Version.
- [Not Started] Stars.
- [Not Started] Watchers.
- [Not Started] Badge bilgileri gerçek sürüm ve repository bilgileriyle uyumlu olmalı.

## 21. Final build ve GitHub v1.0.0 Stable Release

**Blocked** — Stable publication requires critical live tests and exact artifact verification. No stable tag or release created.

- [Not Started] Kritik güvenlik ve çalışma testleri başarılı olduğunda v1.0.0 stable sürümünü hazırla.
- [Not Started] Aşağıdaki sürüm bilgileri tutarlı olmalı:
- [Not Started] Assembly version.
- [Not Started] MelonInfo version.
- [Not Started] Oyun içi Mod Manager version.
- [Not Started] GitHub release version.
- [Not Started] README ve CHANGELOG.
- [Not Started] Temiz Release build oluştur.
- [Not Started] Mümkünse derleme uyarılarını hata olarak değerlendir.
- [Not Started] Geçici test kodlarını, debug araçlarını ve yalnızca QA amacıyla oluşturulmuş davranışları public release paketinden çıkar.
- [Not Started] Yayımlanacak DLL'yi gerçek Steam ortamında test et.
- [Not Started] Steam'de test edilen DLL ile GitHub'a yüklenecek DLL'nin SHA-256 değeri birebir aynı olmalı.
- [Not Started] Son testten sonra DLL'yi yeniden derleyerek doğrulanmış artifact'i değiştirme. Yeniden derleme gerekiyorsa yeni artifact'i tekrar doğrula.
- [Not Started] Son kaynak kodu commit et ve GitHub main branch'e push et.
- [Not Started] Push işlemini uzak repository üzerinden doğrula.
- [Not Started] Kritik testler başarılıysa:
- [Not Started] v1.0.0 tag oluştur.
- [Not Started] Public stable GitHub release oluştur.
- [Not Started] Doğrulanmış DLL'yi release asset olarak yükle.
- [Not Started] SHA-256 bilgisini yayımla.
- [Not Started] Profesyonel İngilizce release notes hazırla.
- [Not Started] README download bağlantılarını yeni stable release'e yönlendir.
- [Not Started] Release asset'inin gerçekten erişilebilir olduğunu doğrula.
- [Not Started] Mevcut v0.9.0 Beta release'ini silme veya değiştirme.
- [Not Started] Kritik testler başarılıysa stable release oluşturmak için ayrıca onay beklemene gerek yok. Yayın için yetki veriyorum.
- [Not Started] Ancak kritik güvenlik veya çalışma sorunu varsa stable release oluşturma.
- [Not Started] Stable release engellense bile doğrulanmış ve güvenli kaynak kod geliştirmelerini GitHub'a commit ve push et.

## 22. Çalışma prensibi ve final raporu

**Partially Completed** — No final report until statuses and evidence are reconciled. Missing tests remain open.

- [Not Started] Bu görevi yalnızca kaynak kod denetimi yaparak veya rapor hazırlayarak bitirme.
- [Not Started] Sorunları araştır, çöz, geliştir, derle, test et ve GitHub'a push et.
- [Not Started] Bir problemle karşılaştığında ilk başarısız denemeden sonra görevi sonlandırma. Alternatif çözüm yollarını araştır.
- [Not Started] Her küçük aşamadan sonra çalışmayı bitirip yeni prompt bekleme.
- [Not Started] Gerçekten kullanıcı müdahalesi gerektiren bir engel olmadığı sürece kalan görevleri tamamlamaya devam et.
- [Not Started] Kullanıcı müdahalesi gerekiyorsa tam olarak ne yapmam gerektiğini açıkça belirt.
- [Not Started] Mevcut çalışan sürümü koru.
- [Not Started] Kullanıcının save dosyalarını, modlarını, kişisel ayarlarını ve GitHub geçmişini koru.
- [Not Started] Yeni ve ilgisiz özellikler ekleme.
- [Not Started] Mod Conflict Detection gibi gelecekteki özellikler v1.1.0 sürümüne bırakılacak.
- [Not Started] Çalışmanın sonunda kapsamlı bir final raporu sun:
- [Not Started] Önceki modelin hangi değişiklikleri korundu?
- [Not Started] Hangi hatalı değişiklikler düzeltildi?
- [Not Started] Hangi yeni sorunlar çözüldü?
- [Not Started] Self-update tamamen çalışıyor mu?
- [Not Started] Self-update recovery doğrulandı mı?
- [Not Started] Siyah ekranın nedeni belirlendi mi?
- [Not Started] Dinamik compatibility sistemi doğrulandı mı?
- [Not Started] Rate-limit kalıcılığı çalışıyor mu?
- [Not Started] BetterFlasks için sonuç nedir?
- [Not Started] Hangi otomatik testler geçti?
- [Not Started] Hangi kontrollü dosya testleri geçti?
- [Not Started] Hangi gerçek Steam oyun testleri geçti?
- [Not Started] Hangi testler tamamlanamadı?
- [Not Started] UI ve scrollbar davranışları korundu mu?
- [Not Started] README ve diğer belgeler tamamlandı mı?
- [Not Started] Gerçek oyun ekran görüntüleri eklendi mi?
- [Not Started] GitHub commit ve push durumu nedir?
- [Not Started] Son commit hash'i nedir?
- [Not Started] Steam'de kurulu DLL'nin SHA-256 değeri nedir?
- [Not Started] Public release DLL'sinin SHA-256 değeri nedir?
- [Not Started] v1.0.0 stable yayımlandı mı?
- [Not Started] Yayımlandıysa release bağlantısı nedir?
- [Not Started] Yayımlanmadıysa kesin engel nedir?
- [Not Started] Önceliğimiz güvenilir, profesyonel, uzun vadede sürdürülebilir ve gerçekten çalışan bir TLD Mod Manager v1.0.0 sürümüdür.
- [Not Started] Şu anda çalışan güncel yerel kaynak kodu başlangıç noktası kabul et ve çalışmaya başla.
