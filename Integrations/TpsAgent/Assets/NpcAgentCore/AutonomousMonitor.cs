using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(AgentBrain))]
public class AutonomousMonitor : MonoBehaviour
{
    [Header("Nabız (ajan seçmezse varsayılan; hoca örneği: 30 sn)")]
    [SerializeField] private float heartbeatSeconds = 30f;

    [Header("Ajanın seçtiği kontrol zamanı (v3) için sınırlar")]
    [SerializeField] private float agentCheckMin = 5f;
    [SerializeField] private float agentCheckMax = 60f;

    [Header("Olay eşikleri")]
    [SerializeField] private float lowHpRatio = 0.35f;
    [SerializeField] private float lowHpRepeatSeconds = 8f;
    [SerializeField] private int multipleEnemiesCount = 2;
    [SerializeField] private float multipleRepeatSeconds = 10f;
    [SerializeField] private float hitWindowSeconds = 4f;
    [SerializeField] private float hitLossThreshold = 15f;
    [SerializeField] private float hitEventCooldown = 8f;
    [SerializeField] private float pollInterval = 0.5f;

    public float HeartbeatSeconds
    {
        get => heartbeatSeconds;
        set
        {
            heartbeatSeconds = Mathf.Clamp(value, 5f, 120f);
            if (nextHeartbeat > Time.time + heartbeatSeconds)
                nextHeartbeat = Time.time + heartbeatSeconds;
        }
    }

    public float NextHeartbeatIn => timerRunning ? Mathf.Max(0f, nextHeartbeat - Time.time) : 0f;

    private AgentBrain brain;
    private Unit player;

    private bool timerRunning;
    private float nextHeartbeat;
    private float nextPoll;
    private float nextLowHpEvent;
    private float nextMultipleEvent;
    private float nextHitEvent;

    private readonly List<Vector2> hpHistory = new List<Vector2>(); // x = zaman, y = can

    private void Awake()
    {
        brain = GetComponent<AgentBrain>();
    }

    private void OnEnable()
    {
        brain.NextCheckChosen += OnAgentChoseNextCheck;
    }

    private void OnDisable()
    {
        if (brain != null) brain.NextCheckChosen -= OnAgentChoseNextCheck;
    }

    private void OnDestroy()
    {
        if (player != null && player.Health != null)
            player.Health.Changed -= OnPlayerHealthChanged;
    }

    // Ajan "X saniye sonra tekrar bakar�m" dedi: s�radaki nabz� ona g�re ayarla
    private void OnAgentChoseNextCheck(float seconds)
    {
        nextHeartbeat = Time.time + Mathf.Clamp(seconds, agentCheckMin, agentCheckMax);
    }

    private void Update()
    {
        if (!brain.ModelReady || !brain.AutonomyEnabled)
        {
            timerRunning = false;
            return;
        }

        EnsurePlayer();
        if (player == null || player.Health.IsDead) return;

        if (!timerRunning)
        {
            timerRunning = true;
            nextHeartbeat = Time.time + heartbeatSeconds;
        }

        if (Time.time >= nextHeartbeat)
        {
            nextHeartbeat = Time.time + heartbeatSeconds;
            brain.RequestTick("heartbeat");
        }

        if (Time.time >= nextPoll)
        {
            nextPoll = Time.time + pollInterval;
            CheckEvents();
        }
    }

    // Deney d�zene�i: zamanlay�c�lar� ve can ge�miçini s�f�rlar
    public void ResetForEpisode()
    {
        timerRunning = false;
        nextHeartbeat = 0f;
        nextPoll = 0f;
        nextLowHpEvent = 0f;
        nextMultipleEvent = 0f;
        nextHitEvent = 0f;
        hpHistory.Clear();
    }

    private void EnsurePlayer()
    {
        if (player != null) return;

        player = Unit.FindNearest(transform.position, FactionType.Player, 9999f);
        if (player != null) player.Health.Changed += OnPlayerHealthChanged;
    }

    private void CheckEvents()
    {
        float now = Time.time;

        if (player.Health.Normalized <= lowHpRatio && now >= nextLowHpEvent)
        {
            nextLowHpEvent = now + lowHpRepeatSeconds;
            brain.RequestTick("player_low_hp");
        }

        if (CountEnemiesTargetingPlayer() >= multipleEnemiesCount && now >= nextMultipleEvent)
        {
            nextMultipleEvent = now + multipleRepeatSeconds;
            brain.RequestTick("multiple_enemies");
        }
    }

    private int CountEnemiesTargetingPlayer()
    {
        int n = 0;
        for (int i = 0; i < Unit.All.Count; i++)
        {
            Unit u = Unit.All[i];
            if (u.Faction != FactionType.Enemy || u.Health.IsDead) continue;

            EnemyAI ai = u.GetComponent<EnemyAI>();
            if (ai != null && ai.CurrentTarget == player) n++;
        }
        return n;
    }

    // Can de�içince �a�r�l�r: k�sa s�rede �ok can kayb� = "player_hit" olay�
    private void OnPlayerHealthChanged(float current, float max)
    {
        // yolda� kapal�yken (yolda�s�z deney ko�ulu) olaylar� yok say
        if (!isActiveAndEnabled) return;

        float now = Time.time;
        hpHistory.Add(new Vector2(now, current));
        hpHistory.RemoveAll(p => now - p.x > hitWindowSeconds);

        float peak = current;
        for (int i = 0; i < hpHistory.Count; i++)
        {
            if (hpHistory[i].y > peak) peak = hpHistory[i].y;
        }

        if (peak - current >= hitLossThreshold && now >= nextHitEvent)
        {
            nextHitEvent = now + hitEventCooldown;
            brain.RequestTick("player_hit");
        }
    }
}