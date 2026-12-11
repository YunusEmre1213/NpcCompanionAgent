using System.Collections.Generic;
using UnityEngine;

public enum FactionType { Player, Companion, Enemy }

[RequireComponent(typeof(Health))]
public class Unit : MonoBehaviour
{
    [SerializeField] private FactionType faction = FactionType.Enemy;

    public static readonly List<Unit> All = new List<Unit>();

    public FactionType Faction
    {
        get => faction;
        set => faction = value;
    }

    public Health Health { get; private set; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStatics()
    {
        All.Clear();
    }

    private void Awake()
    {
        Health = GetComponent<Health>();
    }

    private void OnEnable()
    {
        All.Add(this);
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

    public static Unit FindNearest(Vector3 from, FactionType faction, float maxDistance)
    {
        Unit best = null;
        float bestDist = maxDistance;

        for (int i = 0; i < All.Count; i++)
        {
            Unit u = All[i];
            if (u.faction != faction) continue;
            if (u.Health == null || u.Health.IsDead) continue;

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