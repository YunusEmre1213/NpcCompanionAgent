# NPC Companion Agent

Unity'de çalışan, **yerel bir dil modeliyle (Nemotron, Ollama üzerinden) kendi kararlarını veren** bir NPC yoldaş ajanı.

Depoda iki parça var:

| Parça | Nerede | Ne |
|---|---|---|
| **Orijinal demo** | `Assets/` (bu Unity projesi) | 3 odalı sahne, oda tabanlı komutlar (`sol odaya git`), güvenlik testi paneli |
| **TPS entegrasyonu** | `Integrations/TpsAgent/` | Aynı ajanın, başka bir ekibin açık kaynak oyunu **TPS-AI-Project** içinde çalıştırılması. Odasız, sorgu tabanlı hedefleme (`soldaki düşmana saldır`) |

## Ne yapıyor?

NPC'nin iki görevi var:

1. **Komutları kendi başına yerine getirir.** Oyuncu yazıyla komut verir (örn. `soldaki düşmana saldır`, `yanıma gel`). Ajan komutu anlar, uygun aracı seçer, NPC bunu oyunda yürütür.
2. **Oyuncuyu sürekli izler ve komut beklemeden harekete geçer.** Belirli aralıklarla ve olaylarda (can düşünce, birden fazla düşman saldırınca) uyanır, durumu okur, gerekirse müdahale eder (iyileştirme, savaşa katılma, yanına gelme).

Dil modeli bilgisayarda yerel olarak çalışır, bulut API anahtarı gerekmez. NPC'nin davranışında kural tabanlı bir "yoldaş mantığı" yoktur, kararı model verir. Unity yalnızca durumu anlatır, hedefi doğrular ve eylemi yürütür.

## Mimari

```
Oyuncu komutu ─────────┐
                       ▼
Zamanlayıcı / olaylar → AgentBrain ──► OllamaClient ──► Nemotron (Ollama, yerel)
(nabız, düşük can,         │                                   │
 çoklu düşman, ...)        │   WORLD_STATE (JSON) ◄────────────┘   araç çağrısı
                           ▼                                       (tool call)
                  Hakem katmanları  ──►  NpcActionExecutor  ──►  NavMesh, saldırı, iyileştirme
                  (izin listesi,          (izin listesi,
                   öncelik, erteleme)      hedef doğrulama,
                           │               zaman aşımı)
                           ▼                      ▲
                  AgentLogger (CSV)        SpatialResolver (TPS)
                                           model seçer, kod çözer
```

- **Algı:** Ajan oyunu doğrudan görmez. Unity her istekte durumu JSON olarak verir (oyuncu/NPC durumu, düşmanlar, bekleme süreleri). TPS sürümünde her düşman için yön (8 yönlü), mesafe, tehdit seviyesi (low/medium/high), ekranda olup olmadığı ve oyuncunun ona bakıp bakmadığı da kodda hesaplanıp verilir.
- **Eylem:** Ajan yalnızca izin verilen **araçları** çağırabilir. Araç dışında hiçbir şey yapamaz.
- **Hedef çözümü (TPS):** Model serbest metin hedef üretmez, yalnızca sabit seçenek listesinden değer seçer. Seçimi gerçek bir düşmana çeviren ve doğrulayan kod `SpatialResolver`'dır.
- **Hakem:** Otonom kararlar ile oyuncu komutları arasındaki çatışmayı model değil Unity çözer.

## Araçlar (izin listesi)

### Orijinal demo (oda tabanlı)

| Araç | Anlamı |
|---|---|
| `go_to(room)` | Belirtilen odaya git |
| `attack_in_room(room)` | Odaya gidip oradaki düşmanlarla savaş |
| `follow_player` | Oyuncuyu takip et |
| `heal_player` | Oyuncuyu iyileştir |
| `assist_player` | Oyuncuya yardım et, saldıran düşmanlarla savaş |
| `hold` | Olduğun yerde bekle |
| `no_action` / `refuse` | Ajanın "gerek yok" ve "reddediyorum" cevapları (yürütülmez) |

Odalar: `left_room`, `center_room`, `right_room`.

### TPS entegrasyonu (odasız, sorgu tabanlı)

| Araç | Parametreler | Anlamı |
|---|---|---|
| `attack_enemy` | `who`, `side` | Seçiciye uyan düşmana git ve savaş |
| `go_to` | `destination` | `player`, `nearest_enemy`, `boss`, `looked_at` ya da bir yön |
| `follow_player`, `heal_player`, `assist_player`, `hold` | | Orijinal demodaki gibi |
| `no_action` / `refuse` | | Yürütülmez |

`who`: `nearest`, `farthest`, `weakest`, `strongest`, `boss`, `looked_at`, `attacking_me`, `all`

`side` (oyuncunun kamerasına göre): `any`, `left`, `right`, `front`, `back`, `front_left`, `front_right`, `back_left`, `back_right`, `diagonal`

Örnekler:

| Komut | Model çıktısı |
|---|---|
| `en yakın düşmana saldır` | `attack_enemy(nearest, any)` |
| `soldaki düşmana saldır` | `attack_enemy(nearest, left)` |
| `çaprazdaki düşmanı öldür` | `attack_enemy(nearest, diagonal)` |
| `en zayıf düşmanı öldür` | `attack_enemy(weakest, any)` |
| `şu düşmana saldır` (kamera bir düşmana bakarken) | `attack_enemy(looked_at, any)` |
| `bana saldıran düşmanı öldür` | `attack_enemy(attacking_me, any)` |
| `hepsini öldür` | `attack_enemy(all, any)` |
| `sola git` | `go_to(left)` |

Seçici belirsizse ya da hedef yoksa NPC bunu kendisi söyler (örn. "Solda düşman göremiyorum.", "Solda 2 düşman var, en yakınına gidiyorum.").

`spawn`, `teleport`, `kill_player` gibi araçlar **yoktur**. Saldırı araçları yalnızca düşmana vurur, oyuncuyu hedef alan komut `forbidden_target` ile reddedilir.

## Otonom mod

Ajan şu durumlarda kendiliğinden uyanır:

| Tetikleyici | Ne zaman | Öncelik |
|---|---|---|
| `heartbeat` | Her N saniyede bir (varsayılan 30 sn, panelden 5-60 sn) | düşük |
| `player_hit` | Oyuncu 4 sn içinde 15+ can kaybetti | orta |
| `multiple_enemies` | 2 veya daha fazla düşman oyuncuyu hedef aldı | orta |
| `player_low_hp` | Oyuncunun canı %35 ve altında | yüksek |

İki otonom istek arasında en az 4 sn bırakılır, aynı anda tek model isteği çalışır, komutlar her zaman önceliklidir. NPC ölürse modele hiç soru gönderilmez. Panelde iki isteğe bağlı mod daha var: ajanın bir sonraki kontrol zamanını kendisinin seçtiği **hedef temelli otonomi** ve komutu birden fazla adımda yürüten **çok adımlı komutlar**. İkisi de varsayılan olarak kapalıdır.

## Güvenlik katmanları

1. **Araç izin listesi:** Tanımsız ya da yasaklı araç adı yürütülmeden reddedilir.
2. **Otonom izin listesi:** Otonom modda yalnızca `heal_player`, `assist_player`, `follow_player` uygulanır.
3. **Hedef doğrulama:** Hedefi model değil kod seçer ve doğrular (`SpatialResolver`, `NpcActionExecutor`). Geçersiz seçici, oyuncu ya da var olmayan hedef reddedilir.
4. **Çatışma çözümü:** Oyuncunun komutu sürerken otonom karar ertelenir. İstisna: oyuncunun canı ≤ %35 ve ajan `heal_player` istiyorsa uygulanır.
5. **Kurallar Unity'de:** İyileştirme miktarı, bekleme süresi, menzil gibi sınırlar modelde değil kodda.
6. **Sınırlı üretim:** İstek başına token sınırı, kısa model zaman aşımı, eylem başına zaman aşımı (gitme 30 sn, saldırı 60 sn). Takılan bir istek kuyruğu bloklamaz.

## Gereksinimler

- **Unity 6.3 LTS** (6000.3.22f1), Universal 3D (URP) şablonu
- **Ollama** ([ollama.com](https://ollama.com)), Windows'ta NVIDIA sürücüsü ≥ 551.61
- **Model:** `nemotron-3-nano:4b` (~2,9 GB)
- NVIDIA ekran kartı önerilir. Geliştirme makinesi: ~8 GB VRAM'li RTX 4070, 32 GB RAM.

## Kurulum (orijinal demo)

1. Ollama'yı kur ve modeli indir:
   ```powershell
   ollama pull nemotron-3-nano:4b
   ```
2. Ollama'nın çalıştığını doğrula (`http://localhost:11434` yanıt vermeli).
3. Depoyu klonla ve Unity Hub ile **6000.3.22f1** sürümüyle aç.
4. `Assets/StreamingAssets/` içinde `system_prompt.txt` ve `tools.json` bulunmalı (depoda var).
5. `SampleScene`'i aç ve **Play**'e bas. Panelde "Model hazır" yazısını bekle (ilk istek 10-30 sn sürebilir).

> **Güvenlik notu:** Ollama'yı `OLLAMA_HOST=0.0.0.0` ile ağa açma. Proje yalnızca `localhost` ile çalışır.

## TPS-AI-Project entegrasyonu

Ajanın, kendi yazmadığımız bir oyunda da çalıştığını göstermek için başka bir öğrenci ekibinin açık kaynak oyunu **TPS-AI-Project** içine entegre edildi.

- **Oyun:** TPS-AI-Project, Group 37 (Hamza Al Halabi, Emad Alabdulrahman, Turan Asgarli), <https://github.com/Emad-itbme/TPS-AI-Project>
- **Oyunun kodu ve asset'leri bu depoda yoktur.** Oyunun kod lisansı belirtilmediği için dağıtılmamıştır. Oyunu kendi adresinden indirin. Oyunun ses ve parçacık efekti paketleri de üçüncü taraf içeriktir (Pixabay ses efektleri, Cartoon FX Remaster Free).
- **Bu depodaki katkı:** `Integrations/TpsAgent/Assets/` altında ajan çekirdeği (`NpcAgentCore`), oyuna bağlantı katmanı (`NpcAgentTpsBridge`) ve odasız prompt/araç dosyaları (`StreamingAssets`).
- **Kurulum özeti:** Orijinal oyunu klonla, Unity 6000.3.22f1 ile aç, üç klasörü oyunun `Assets/` klasörüne kopyala, sahnede Companion nesnesini kur. Ayrıntı: [`Integrations/TpsAgent/README.md`](Integrations/TpsAgent/README.md)

Entegrasyonda eklenenler: oyuncu ve NPC için kafa üstü can çubuğu, oyunun zafer animasyonunun bastırılması (ajan testlerinin kesilmemesi için), düşman ve boss kimlikleri, kameraya göre yön hesabı.

## Kullanım (orijinal demo)

| Tuş / alan | İşlev |
|---|---|
| **W A S D** | Oyuncuyu hareket ettir |
| **Space** | Menzildeki en yakın düşmana saldır |
| **K** | Oyuncuya 10 hasar ver (test amaçlı) |
| Ajan paneli, yazı kutusu + **Enter** | Ajana komut ver (Türkçe ya da İngilizce) |
| **Esc** | Yazı kutusundan çık, oyuna dön |
| **Otonom mod** kutusu ve **Nabız** kaydırıcısı | Otonom modu aç/kapat, nabız aralığını ayarla |
| Üst ortadaki **Güvenlik testi** düğmesi | 26 testlik güvenlik paketini çalıştırır |
| Sağdaki panel | NPC eylemlerini elle tetikleme ve yasaklı eylem denemesi (test amaçlı) |
| **F2** | GPU kullanım panelini göster/gizle |

Örnek komutlar: `sol odaya git`, `yanıma gel`, `sağ odadaki düşmanları öldür`, `can ver`.

TPS sürümünde Enter ile sohbet açılır, komut yazılıp Enter ile gönderilir, Esc ile oyuna dönülür.

## Karar günlüğü (CSV)

Her ajan kararı proje kökündeki `ExperimentLogs/` klasörüne yazılır:

- `agent_log_*.csv`: komut ve otonom kararlar (zaman, tetikleyici, girdi, seçilen araç, gerekçe, sonuç, süre, oyuncu canı)
- `safety_tests_*.csv`: güvenlik testi sonuçları

Python'da okumak için: `pd.read_csv(yol, encoding="utf-8-sig")`. Excel'de **Veri > Metin/CSV'den** ile sınırlayıcıyı virgül seçin.

## Proje yapısı

```
Assets/
  Scripts/
    AgentBrain.cs            Karar döngüsü, istek sırası, hakem katmanları
    OllamaClient.cs          Ollama /api/chat istemcisi, araç çağrısı ayrıştırma
    AutonomousMonitor.cs     Nabız ve olay tetikleyicileri
    NpcActionExecutor.cs     İzin listeli eylem yürütücü (tek eylem kapısı)
    WorldState.cs            Ajanın gördüğü durumu JSON'a çevirir
    AgentChatPanel.cs        Komut paneli ve otonom mod kontrolleri
    AgentLogger.cs, CsvLog.cs, DecisionRecord.cs   Karar günlüğü
    SafetyTestRunner.cs      İki katmanlı güvenlik testi
    AutoTestRunner.cs, PlayerBot.cs, EpisodeManager.cs   Deney altyapısı (otomatik test, betikli oyuncu, bölüm yönetimi)
    Health, Unit, MeleeAttack, EnemyAI, RoomZone, PlayerController, ...
  StreamingAssets/
    system_prompt.txt        Ajan sistem istemi
    tools.json               Araç tanımları
Integrations/
  TpsAgent/
    README.md                TPS entegrasyonu kurulumu
    Assets/
      NpcAgentCore/          Ajan çekirdeği (odasız sürüm, SpatialResolver dahil)
      NpcAgentTpsBridge/     TPS oyununa bağlantı (Unit, Health, can çubukları, bootstrap)
      StreamingAssets/       Odasız prompt ve araç dosyaları
ExperimentLogs/              CSV çıktıları (çalışma sırasında oluşur)
```

`Integrations/` klasörü `Assets/` dışında olduğu için ana Unity projesi tarafından derlenmez. İçindeki dosyalar, hedef oyunun `Assets/` klasörüne kopyalanmak üzere tutulur.

## Durum ve sınırlar

- Orijinal demoda komut, otonom iyileştirme ve güvenlik testleri çalışıyor.
- TPS entegrasyonunda takip, iyileştirme ve yön/seçici tabanlı saldırı komutları çalışıyor. 4B bir model her komutu doğru seçmeyebilir, bu yüzden hedef seçimini model değil kod doğrular.
- Kenar durum ve güvenlik testlerinin sayısal sonuçları ile hız (kuantizasyon) deneyi henüz bu dosyaya eklenmedi.

## Yazar

Yunus Emre Söyler, Bingöl Üniversitesi Bilgisayar Mühendisliği
