public class DecisionRecord
{
    public float GameTime;                // karar uygulandýðý an (oyun saniyesi)
    public float RequestTime;             // model isteðinin gönderildiði an
    public string Source = "";            // command | tick
    public string Trigger = "";           // heartbeat | player_low_hp | ... (komutta boþ)
    public string Input = "";             // oyuncu komutu metni (tick'te boþ)
    public string Tool = "";              // modelin seçtiði araç
    public string Room = "";
    public string Reason = "";
    public string Outcome = "";           // executed | rejected_executor | rejected_autonomy | deferred |
                                          // skipped_same | skipped_stale | no_action | refuse | no_tool |
                                          // error | timeout | truncated | npc_dead
    public string Detail = "";
    public float Latency;                 // model süresi (sn)
    public bool FromText;
    public float PlayerHp;                // ÝSTEK ANINDAKÝ oyuncu caný (ajanýn gördüðü)
    public int EnemiesTargeting;          // istek anýnda oyuncuyu hedefleyen düþman sayýsý
    public string NpcActionBefore = "";   // istek anýndaki NPC eylemi
    public string PromptMode = "";
    public float PlayerHpAtApply;         // karar uygulandýðý andaki oyuncu caný
    public int EnemiesTargetingAtApply;   // karar uygulandýðý andaki hedefleyen düþman sayýsý
    public float HpDrift;                 // PlayerHpAtApply - PlayerHp (model gecikmesi sýrasýnda deðiþim)
}