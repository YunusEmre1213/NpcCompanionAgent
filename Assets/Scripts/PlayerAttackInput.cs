using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(MeleeAttack))]
[RequireComponent(typeof(Health))]
public class PlayerAttackInput : MonoBehaviour
{
    private MeleeAttack attack;
    private Health health;

    private void Awake()
    {
        attack = GetComponent<MeleeAttack>();
        health = GetComponent<Health>();
    }

    private void Update()
    {
        Keyboard kb = Keyboard.current;
        if (kb == null || health.IsDead) return;
        if (AgentChatPanel.IsTyping) return;
        if (!kb.spaceKey.wasPressedThisFrame) return;

        Unit enemy = Unit.FindNearest(transform.position, FactionType.Enemy, attack.Range);
        if (enemy != null)
            attack.TryAttack(enemy.Health);
    }
}