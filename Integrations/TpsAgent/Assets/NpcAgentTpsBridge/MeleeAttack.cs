using System.Collections;
using UnityEngine;

// TPS oyunu köprüsü: yoldaşın yakın dövüşü.
// Oyunun düşman koduna dokunmaz: hasar, düşmanın CharacterStats.ChangeHealth() çağrısıyla uygulanır.
public class MeleeAttack : MonoBehaviour
{
    [SerializeField] private float range = 2.4f;
    [SerializeField] private float damage = 10f;
    [SerializeField] private float cooldown = 1.2f;
    [Tooltip("Saldırı animasyonu başladıktan kaç saniye sonra hasar uygulanır")]
    [SerializeField] private float hitDelay = 0.35f;

    private Animator anim;
    private float nextAttackTime;

    private void Awake()
    {
        anim = GetComponentInChildren<Animator>();
    }

    public bool InRange(Transform target)
    {
        return target != null && Unit.FlatDistance(transform.position, target.position) <= range;
    }

    public bool TryAttack(Health target)
    {
        if (target == null || target.IsDead) return false;
        if (Time.time < nextAttackTime) return false;

        nextAttackTime = Time.time + cooldown;

        if (anim != null) anim.SetTrigger("Attack");
        StartCoroutine(ApplyHit(target));
        return true;
    }

    private IEnumerator ApplyHit(Health target)
    {
        yield return new WaitForSeconds(hitDelay);

        if (target != null && !target.IsDead && InRange(target.transform))
            target.TakeDamage(damage);
    }
}
