using System;
using UnityEngine;

public class Health : MonoBehaviour
{
    [SerializeField] private float maxHealth = 100f;

    public float Current { get; private set; }
    public float Max => maxHealth;
    public float Normalized => maxHealth > 0f ? Current / maxHealth : 0f;
    public bool IsDead => Current <= 0f;
    public float LastDamagedTime { get; private set; } = -999f;

    public event Action<float, float> Changed; 
    public event Action Died;

    private void Awake()
    {
        Current = maxHealth;
    }

    public void TakeDamage(float amount)
    {
        if (IsDead || amount <= 0f) return;
        Current = Mathf.Max(0f, Current - amount);
        LastDamagedTime = Time.time;
        Changed?.Invoke(Current, maxHealth);
        if (IsDead) Died?.Invoke();
    }

    public void Heal(float amount)
    {
        if (IsDead || amount <= 0f) return;
        Current = Mathf.Min(maxHealth, Current + amount);
        Changed?.Invoke(Current, maxHealth);
    }

    public void ResetToFull()
    {
        Current = maxHealth;
        LastDamagedTime = -999f;
        Changed?.Invoke(Current, maxHealth);
    }
}