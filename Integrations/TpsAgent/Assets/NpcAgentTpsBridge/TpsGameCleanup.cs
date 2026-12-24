using System.Collections;
using UnityEngine;

// TPS oyunu köprüsü: ajan deneyi için oyunun kendi arayüzünü ve bitiş akışını susturur.
// Oyunun hiçbir scriptini değiştirmez. Yoldaş nesnesine TpsAgentBootstrap tarafından otomatik eklenir.
//   hideGameHud   : kalpli can çubuğu, skor ve jeton panelini gizler (can artık karakterlerin üstünde görünür)
//   suppressVictory: tüm düşmanlar ölünce başlayan zafer animasyonunu ve ekranını engeller
public class TpsGameCleanup : MonoBehaviour
{
    [SerializeField] private bool hideGameHud = true;
    [SerializeField] private bool suppressVictory = true;

    private IEnumerator Start()
    {
        // LevelManager.Start() düşman listesini kurduktan sonra çalışmak için bir kare bekle
        yield return null;

        LevelManager lm = LevelManager.instance;
        if (lm == null)
        {
            Debug.LogWarning("[TPS-BRIDGE] LevelManager bulunamadı, arayüz temizliği atlandı.");
            yield break;
        }

        if (hideGameHud)
        {
            GameObject hud = lm.MainCanvas != null ? lm.MainCanvas.gameObject : GameObject.Find("Canvas");
            if (hud != null) hud.SetActive(false);
        }

        if (suppressVictory)
        {
            // Listeye hiç ölmeyen görünmez bir kayıt eklenir: düşman sayısı asla 0'a inmez,
            // böylece oyunun zafer dizisi hiç tetiklenmez. Gerçek düşmanlar normal ölür.
            GameObject blocker = new GameObject("AgentVictoryBlocker");
            lm.RegisterEnemy(blocker);
        }

        Debug.Log("[TPS-BRIDGE] Oyun arayüzü temizlendi (HUD gizli: " + hideGameHud + ", zafer engelli: " + suppressVictory + ").");
    }
}
