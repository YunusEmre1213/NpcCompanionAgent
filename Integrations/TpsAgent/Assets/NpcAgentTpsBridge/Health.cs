using System;
using UnityEngine;

// TPS oyunu köprüsü: oyunun kendi can sistemi (CharacterStats) ile ajan çekirdeği arasındaki ince katman.
// - Oyuncu ve düşmanlarda: CharacterStats okunur/yazılır, oyunun kodu DEĞİŞMEZ.
// - Yoldaşta (CharacterStats yok): ölümsüz, sabit canlı bir birim gibi davranır.
public class Health : MonoBehaviour
{
    [Tooltip("CharacterStats olmayan birimler (yoldaş) için sabit can değeri")]
    [SerializeField] private float standaloneMax = 100f;

    private CharacterStats stats;
    private bool everAlive;
    private float lastValue = -1f;

    // (güncel can, azami can)
    public event Action<float, float> Changed;

    public float LastDamagedTime { get; private set; } = -999f;

    public float Current => stats != null ? stats.currentHealth : standaloneMax;
    public float Max => stats != null ? stats.maxHealth : standaloneMax;

    public float Normalized
    {
        get
        {
            if (stats != null && !everAlive) return 1f; // CharacterStats.Start henüz çalışmadı
            return Max > 0f ? Mathf.Clamp01(Current / Max) : 0f;
        }
    }

    public bool IsDead => stats != null && everAlive && stats.currentHealth <= 0f;

    private void Awake()
    {
        stats = GetComponent<CharacterStats>();
    }

    private void Update()
    {
        if (stats == null) return;

        float cur = stats.currentHealth;

        if (!everAlive)
        {
            // CharacterStats.Start() canı doldurana kadar bekle
            if (cur > 0f)
            {
                everAlive = true;
                lastValue = cur;
            }
            return;
        }

        if (!Mathf.Approximately(cur, lastValue))
        {
            if (cur < lastValue) LastDamagedTime = Time.time;
            lastValue = cur;
            Changed?.Invoke(cur, stats.maxHealth);
        }
    }

    public void Heal(float amount)
    {
        if (stats != null && amount > 0f) stats.ChangeHealth(amount);
    }

    public void TakeDamage(float amount)
    {
        if (stats != null && amount > 0f) stats.ChangeHealth(-amount);
    }
}
