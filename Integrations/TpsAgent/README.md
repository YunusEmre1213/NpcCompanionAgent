# NPC Companion Agent - TPS-AI-Project entegrasyonu

Bu klasor, LLM tabanli NPC yoldas ajanimizin (Ollama + `nemotron-3-nano:4b`) baska bir ekibin
acik kaynak oyunu **TPS-AI-Project** icinde calistirilmasi icin gereken dosyalari icerir.

## Atif ve lisans
- Oyun: TPS-AI-Project (Group 37: Hamza Al Halabi, Emad Alabdulrahman, Turan Asgarli)
  https://github.com/Emad-itbme/TPS-AI-Project
- Oyunun kodu ve asset'leri bu repoda **YOKTUR**. Oyun icin kod lisansi belirtilmemistir, bu yuzden
  dagitilmamistir. Oyunu kendi adresinden indirin.
- Bu klasordeki dosyalar bize aittir: ajan cekirdegi (`NpcAgentCore`), oyuna baglanti katmani
  (`NpcAgentTpsBridge`) ve prompt/arac dosyalari (`StreamingAssets`).

## Kurulum (ozet)
1. Orijinal oyunu klonlayin ve Unity 6000.3.22f1 ile acin.
2. `Assets/` altindaki uc klasoru oyunun `Assets/` klasorune kopyalayin.
3. Ollama kurun, `ollama pull nemotron-3-nano:4b` calistirin. Ollama'yi **yalnizca localhost'ta**
   tutun (`OLLAMA_HOST=0.0.0.0` KULLANMAYIN).
4. Sahnede Companion nesnesini kurun (NavMeshAgent + Agent Chat Panel + Autonomous Monitor +
   Companion Animator + Tps Agent Bootstrap + Npc Speech Bubble + Agent Logger).
   Ayrintili sahne kurulumu: eklenecek.

## Guvenlik
- NPC yalnizca izinli eylem listesiyle calisir: go_to, attack_enemy, follow_player, heal_player,
  assist_player, hold. Spawn, teleport, oyuncuya saldiri gibi eylemler yoktur.
- Hedefi model degil kod dogrular (SpatialResolver).