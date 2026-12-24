using System.Collections.Generic;
using UnityEngine;

// TPS oyunu köprüsü: ajan çekirdeğinin "birim" kavramı.
// Oyuncu, düşmanlar, boss ve yoldaş çalışma anında bu bileşeni alır (TpsAgentBootstrap ekler).
public enum FactionType { Player, Enemy, Companion }

public class Unit : MonoBehaviour
{
    public static readonly List<Unit> All = new List<Unit>();

    public FactionType Faction;

    // Düşman türü: "grunt" ya da "boss". Ajanın dünya durumunda "type" olarak görünür.
    public string Kind = "grunt";

    private Health health;
    private string targetId;
    private static int enemyCounter;

    public Health Health
    {
        get
        {
            if (health == null) health = GetComponent<Health>();
            return health;
        }
    }

    // Ajanın hedef gösterirken kullandığı kısa, kararlı kimlik: enemy_1, enemy_2, boss
    public string TargetId
    {
        get
        {
            if (targetId == null)
            {
                if (Faction == FactionType.Enemy)
                    targetId = Kind == "boss" ? "boss" : "enemy_" + (++enemyCounter);
                else
                    targetId = Faction.ToString().ToLowerInvariant();
            }
            return targetId;
        }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        All.Clear();
        enemyCounter = 0;
    }

    private void OnEnable()
    {
        if (!All.Contains(this)) All.Add(this);
    }

    private void OnDisable()
    {
        All.Remove(this);
    }

    public static float FlatDistance(Vector3 a, Vector3 b)
    {
        a.y = 0f;
        b.y = 0f;
        return Vector3.Distance(a, b);
    }

    // Verilen takımdan, ölü olmayan en yakın birimi döndürür
    public static Unit FindNearest(Vector3 from, FactionType faction, float maxDistance)
    {
        Unit best = null;
        float bestDist = maxDistance;

        for (int i = 0; i < All.Count; i++)
        {
            Unit u = All[i];
            if (u == null || u.Faction != faction) continue;
            if (u.Health != null && u.Health.IsDead) continue;

            float d = FlatDistance(from, u.transform.position);
            if (d <= bestDist)
            {
                bestDist = d;
                best = u;
            }
        }
        return best;
    }
}
