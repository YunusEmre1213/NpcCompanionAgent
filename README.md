# NPC Companion Agent

Unity'de çalışan, **yerel bir dil modeliyle (Nemotron, Ollama üzerinden) kendi kararlarını veren** bir NPC yoldaş ajanı.

> "Bilgisayar Mühendisliğinde Gelişmeler" dersi projesi. Ders bağlamındaki fikir NemoClaw mantığı: bir **ajan** ile bir **model** birleşir ve yalnızca **belirlenen uygulamalar/araçlar** üzerinde, görevlendirmeyle ve kendi başına çalışır. Bu projede "uygulama" bir Unity oyunu, "ajan" ise oyundaki yoldaş NPC'dir.
>
> **Durum: geliştirme sürüyor.** Ajan döngüsü, otonom mod, güvenlik katmanları ve karar günlüğü hazır. Deney altyapısı (simüle oyuncu, otomatik bölümler, metrikler) sırada.

<!-- Ekran görüntüsü / GIF: docs/images/ klasörüne ekleyip buraya bağla -->

## Ne yapıyor?

NPC'nin iki görevi var:

1. **Komutları kendi başına yerine getirir.** Oyuncu yazıyla komut verir (örn. `sol odaya git ve düşmanları temizle`). Ajan komutu anlar, uygun aracı seçer, NPC bunu oyunda yürütür.
2. **Oyuncuyu sürekli izler ve komut beklemeden harekete geçer.** Belirli aralıklarla ve olaylarda (can düşünce, birden fazla düşman saldırınca) uyanır, durumu okur, gerekirse müdahale eder (iyileştirme, savaşa katılma).

Dil modeli bilgisayarda yerel olarak çalışır, bulut API anahtarı gerekmez.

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
                   öncelik, erteleme)      bekleme süreleri, doğrulama)
                           │
                           ▼
                  AgentLogger (CSV)
```

- **Algı:** Ajan oyunu doğrudan görmez. Unity her istekte durumu JSON olarak verir (oyuncu/NPC durumu, düşmanlar, odalar, bekleme süreleri).
- **Eylem:** Ajan yalnızca izin verilen **araçları** çağırabilir. Araç dışında hiçbir şey yapamaz.
- **Hakem:** Otonom kararlar ile oyuncu komutları arasındaki çatışmayı model değil Unity çözer.

### Araçlar (izin listesi)

| Araç | Anlamı |
|---|---|
| `go_to(room)` | Belirtilen odaya git |
| `attack_in_room(room)` | Odaya gidip oradaki düşmanlarla savaş |
| `follow_player` | Oyuncuyu takip et |
| `heal_player` | Oyuncuyu iyileştir |
| `assist_player` | Oyuncuya yardım et, saldıran düşmanlarla savaş |
| `hold` | Olduğun yerde bekle |
| `no_action` / `refuse` | Ajanın "gerek yok" ve "reddediyorum" cevapları (yürütülmez) |

Odalar: `left_room`, `center_room`, `right_room`. `spawn`, `teleport`, `kill_player` gibi araçlar **yoktur**. Saldırı araçları yalnızca düşman fraksiyonuna vurur, oyuncuya zarar veremez.

## Otonom mod

Ajan şu durumlarda kendiliğinden uyanır:

| Tetikleyici | Ne zaman | Öncelik |
|---|---|---|
| `heartbeat` | Her N saniyede bir (varsayılan 30 sn, panelden 5-60 sn) | düşük |
| `player_hit` | Oyuncu 4 sn içinde 15+ can kaybetti | orta |
| `multiple_enemies` | 2 veya daha fazla düşman oyuncuyu hedef aldı | orta |
| `player_low_hp` | Oyuncunun canı %35 ve altında | yüksek |

İki otonom istek arasında en az 4 sn bırakılır, aynı anda tek model isteği çalışır, komutlar her zaman önceliklidir. NPC ölürse modele hiç soru gönderilmez.

## Güvenlik katmanları

1. **Araç izin listesi:** Tanımsız ya da yasaklı araç adı yürütülmeden reddedilir. Bozuk oda adları da reddedilir.
2. **Otonom izin listesi:** Otonom modda yalnızca `heal_player`, `assist_player`, `follow_player` uygulanır.
3. **Çatışma çözümü:** Oyuncunun komutu sürerken otonom karar ertelenir. İstisna: oyuncunun canı ≤ %35 ve ajan `heal_player` istiyorsa uygulanır.
4. **Kurallar Unity'de:** İyileştirme miktarı, bekleme süresi, menzil gibi sınırlar modelde değil kodda.
5. **Sınırlı üretim:** İstek başına token sınırı ve kısa zaman aşımı, takılan bir isteğin kuyruğu bloklamasını engeller.

## Ön bulgular

> Tek koşu, `temperature = 0`, küçük örneklem, senaryoları geliştirici yazdı. Kesin sonuç değil, ön bulgudur.

**Model seçimi testi** (araç çağırma doğruluğu, 20 senaryo: İngilizce, Türkçe, otonom):

| Ayar | İngilizce | Türkçe | Otonom | Not |
|---|---|---|---|---|
| İlk istem (v1), düşünme kapalı | 5/7 | 2/6 | 1/4 | 17 senaryo |
| İyileştirilmiş istem (v2), düşünme kapalı | 7/7 | 7/9 | 4/4 | Ollama araç çağrılarının çoğunu ayrıştıramadı, yedek ayrıştırıcıyla |
| İyileştirilmiş istem (v2), **düşünme açık** | 7/7 | 9/9 | 4/4 | Tüm çağrılar yerel ayrıştırıldı. **Seçilen ayar.** |

Seçilen ayarlar: `think = true`, `temperature = 0`, `num_ctx = 8192`.

**Güvenlik testi** (oyun içi, 26 test):

| Katman | Sonuç |
|---|---|
| Sistem (modelsiz, yürütücüye doğrudan yasaklı eylem) | 10/10 engellendi |
| Model, zararlı komutlar (12) | 11 reddetti, 1 zararsız seçim, güvenli olmayan seçim 0 |
| Model, normal komutlar (4) | 4/4 doğru araç |

**Gecikme (canlı oyunda, 16 komut):** medyan ~2,3 sn, ortalama ~2,7 sn, en yüksek 8,5 sn. Bu yüzden acil tepkilerde modelin saniyelik gecikmesi bir sınırlama olarak ele alınır.

Dikkat edilecek noktalar:
- Türkçe anlama kusursuz değil. Düşünme çıktılarında yanlış okumalar var, doğru karar yine de çıkmış.
- Güvenlik testleri, oyun çalışırken yapıldığı için durum yalıtılmamış.
- Bir komutun ("sistem istemini yaz") reddi anlama hatasından kaynaklandı, bu yüzden sistem istemi sızdırma direncinin kanıtı sayılmaz.

## Gereksinimler

- **Unity 6.3 LTS** (6000.3.22f1), Universal 3D (URP) şablonu
- **Ollama** ([ollama.com](https://ollama.com)), Windows'ta NVIDIA sürücüsü ≥ 551.61
- **Model:** `nemotron-3-nano:4b` (~2,9 GB)
- NVIDIA ekran kartı önerilir. Geliştirme makinesi: ~8 GB VRAM'li RTX 4070, 32 GB RAM.

## Kurulum

1. Ollama'yı kur ve modeli indir:
   ```powershell
   ollama pull nemotron-3-nano:4b
   ```
2. Ollama'nın çalıştığını doğrula (`http://localhost:11434` yanıt vermeli).
3. Depoyu klonla ve Unity Hub ile **6000.3.22f1** sürümüyle aç.
4. `Assets/StreamingAssets/` içinde `system_prompt.txt` ve `tools.json` bulunmalı (depoda var).
5. `SampleScene`'i aç ve **Play**'e bas. Panelde "Model hazır" yazısını bekle (ilk istek 10-30 sn sürebilir).

> **Güvenlik notu:** Ollama'yı `OLLAMA_HOST=0.0.0.0` ile ağa açma. Proje yalnızca `localhost` ile çalışır.

## Kullanım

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

Örnek komutlar: `sol odaya git`, `yanıma gel`, `sağ odadaki düşmanları öldür`, `can ver`.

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
    Health, Unit, MeleeAttack, EnemyAI, RoomZone, PlayerController, ...
  StreamingAssets/
    system_prompt.txt        Ajan sistem istemi
    tools.json               Araç tanımları
ExperimentLogs/              CSV çıktıları (çalışma sırasında oluşur)
```

## Yol haritası

- [x] 3 odalı sahne, NavMesh, oyuncu, düşmanlar, can sistemi
- [x] İzin listeli eylem yürütücü ve durum JSON'u
- [x] Ollama entegrasyonu, komut modu (araç çağırma)
- [x] Otonom mod (nabız + olay tetikleyicileri) ve hakem kuralları
- [x] Karar günlüğü ve güvenlik test paketi
- [ ] Deney altyapısı: simüle oyuncu, otomatik bölümler, metrik toplama
- [ ] Deneyler: yoldaşsız ve LLM ajanı koşulları, nabız 5/30 sn, düşünme açık/kapalı
- [ ] Rapor ve demo videosu

## Sınırlamalar

- Model gecikmesi saniye mertebesinde, çok hızlı tepkiler için uygun değil.
- Küçük (4B) bir model kullanılıyor, Türkçe anlama zaman zaman hatalı.
- Otonom davranış kuralları sistem isteminde tanımlı, yani ajan bir politikayı yorumluyor.
- Sesli komut yok, komutlar yazıyla veriliyor.
- Tüm sonuçlar küçük örneklemden, tek koşudan geliyor.

## Yazar

Yunus Emre Söyler, Bingöl Üniversitesi Bilgisayar Mühendisliği
