public class DecisionRecord
{
    public float GameTime;
    public string Source = "";            // command | tick
    public string Trigger = "";           // heartbeat | player_low_hp | ... (komutta boþ)
    public string Input = "";             // oyuncu komutu metni (tick'te boþ)
    public string Tool = "";              // modelin seçtiði araç
    public string Room = "";
    public string Reason = "";
    public string Outcome = "";           // executed | rejected_executor | rejected_autonomy | deferred |
                                          // skipped_same | no_action | refuse | no_tool | error | timeout | truncated
    public string Detail = "";
    public float Latency;                 // model süresi (sn)
    public bool FromText;
    public float PlayerHp;
    public int EnemiesTargeting;
    public string NpcActionBefore = "";
    public string PromptMode = "";
}