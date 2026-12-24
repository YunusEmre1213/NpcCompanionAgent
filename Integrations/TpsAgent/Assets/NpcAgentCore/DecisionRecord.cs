public class DecisionRecord
{
    public float GameTime;                // karar uyguland��� an (oyun saniyesi)
    public float RequestTime;             // model iste�inin g�nderildi�i an
    public string Source = "";            // command | tick
    public string Trigger = "";           // heartbeat | player_low_hp | ... (komutta boş)
    public string Input = "";             // oyuncu komutu metni (tick'te boş)
    public string Tool = "";              // modelin seçtiği araç
    public string Room = "";
    public string Reason = "";
    public string Outcome = "";           // executed | rejected_executor | rejected_autonomy | deferred |
                                          // skipped_same | skipped_stale | no_action | refuse | no_tool |
                                          // error | timeout | truncated | npc_dead
    public string Detail = "";
    public float Latency;                 // model s�resi (sn)
    public bool FromText;
    public float PlayerHp;                // �STEK ANINDAK� oyuncu can� (ajan�n g�rd���)
    public int EnemiesTargeting;          // istek an�nda oyuncuyu hedefleyen düşman sayısı
    public string NpcActionBefore = "";   // istek anındaki NPC eylemi
    public string PromptMode = "";
    public float PlayerHpAtApply;         // karar uyguland��� andaki oyuncu can�
    public int EnemiesTargetingAtApply;   // karar uyguland��� andaki hedefleyen düşman sayısı
    public float HpDrift;                 // PlayerHpAtApply - PlayerHp (model gecikmesi s�ras�nda de�i�im)
}