using UnityEngine;
using UnityEngine.AI;

[RequireComponent(typeof(NavMeshAgent))]
[RequireComponent(typeof(Health))]
[RequireComponent(typeof(MeleeAttack))]
[RequireComponent(typeof(Unit))]
public class EnemyAI : MonoBehaviour
{
    [SerializeField] private float detectionRange = 8f;
    [SerializeField] private float tickInterval = 0.25f;

    private NavMeshAgent agent;
    private Health health;
    private MeleeAttack attack;
    private Unit self;
    private Unit target;
    private float nextTick;
    public Unit CurrentTarget => target;

    private void Awake()
    {
        agent = GetComponent<NavMeshAgent>();
        health = GetComponent<Health>();
        attack = GetComponent<MeleeAttack>();
        self = GetComponent<Unit>();
        self.Faction = FactionType.Enemy;
        agent.stoppingDistance = attack.Range * 0.75f;
    }

    private void Start()
    {
        health.Died += OnDied;
    }

    private void OnDied()
    {
        Destroy(gameObject);
    }

    private void Update()
    {
        if (health.IsDead) return;

        if (Time.time >= nextTick)
        {
            nextTick = Time.time + tickInterval;
            target = FindTarget();

            if (target != null && !attack.InRange(target.transform))
                MoveTowards(target);
        }

        if (target == null || target.Health.IsDead)
        {
            target = null;
            return;
        }

        if (attack.InRange(target.transform))
        {
            if (agent.hasPath) agent.ResetPath();
            FaceTarget();
            attack.TryAttack(target.Health);
        }
    }

    private Unit FindTarget()
    {
        Vector3 pos = transform.position;
        Unit player = Unit.FindNearest(pos, FactionType.Player, detectionRange);
        Unit companion = Unit.FindNearest(pos, FactionType.Companion, detectionRange);

        if (player == null) return companion;
        if (companion == null) return player;

        float dp = Unit.FlatDistance(pos, player.transform.position);
        float dc = Unit.FlatDistance(pos, companion.transform.position);
        return dp <= dc ? player : companion;
    }

    private void MoveTowards(Unit u)
    {
        if (NavMesh.SamplePosition(u.transform.position, out NavMeshHit hit, 2f, NavMesh.AllAreas))
            agent.SetDestination(hit.position);
    }

    private void FaceTarget()
    {
        Vector3 dir = target.transform.position - transform.position;
        dir.y = 0f;
        if (dir.sqrMagnitude > 0.001f)
            transform.rotation = Quaternion.LookRotation(dir);
    }
}