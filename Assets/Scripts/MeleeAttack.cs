using UnityEngine;

public class MeleeAttack : MonoBehaviour
{
    [SerializeField] private float range = 1.8f;
    [SerializeField] private float damage = 10f;
    [SerializeField] private float cooldown = 1f;

    private float nextAttackTime;

    public float Range => range;
    public float Damage => damage;

    public bool InRange(Transform target)
    {
        return Unit.FlatDistance(transform.position, target.position) <= range;
    }

    public bool TryAttack(Health target)
    {
        if (target == null || target.IsDead) return false;
        if (Time.time < nextAttackTime) return false;
        if (!InRange(target.transform)) return false;

        nextAttackTime = Time.time + cooldown;
        target.TakeDamage(damage);
        return true;
    }
}