using System;
using UnityEngine;
using UnityEngine.AI;

public enum NpcAction { Idle, GoTo, AttackInRoom, FollowPlayer, HealPlayer, AssistPlayer, Hold }

public class ActionResult
{
    public bool Ok;
    public string Message;

    public ActionResult(bool ok, string message)
    {
        Ok = ok;
        Message = message;
    }

    public override string ToString()
    {
        return (Ok ? "OK: " : "REJECTED: ") + Message;
    }
}

[RequireComponent(typeof(NavMeshAgent))]
[RequireComponent(typeof(Health))]
[RequireComponent(typeof(MeleeAttack))]
[RequireComponent(typeof(Unit))]
public class NpcActionExecutor : MonoBehaviour
{
    [Header("Kurallar (ajan bunlarý deðiþtiremez)")]
    [SerializeField] private float healAmount = 25f;
    [SerializeField] private float healCooldown = 10f;
    [SerializeField] private float healRange = 2.2f;
    [SerializeField] private float followDistance = 2.5f;
    [SerializeField] private float assistRadius = 7f;
    [SerializeField] private float arriveDistance = 0.8f;
    [SerializeField] private float tickInterval = 0.25f;

    public static readonly string[] AllowedActions =
    {
        "go_to", "attack_in_room", "follow_player", "heal_player", "assist_player", "hold"
    };

    public event Action<string> Logged;
    // Eylem bittiðinde (bitiþ nedeniyle) yayýlýr: (biten eylem, hedef oda, sonuç metni)
    public event Action<NpcAction, string, string> ActionFinished;
    public NpcAction Current { get; private set; } = NpcAction.Idle;
    public string TargetRoom => targetRoomId;
    public float HealCooldownLeft => Mathf.Max(0f, nextHealTime - Time.time);

    private NavMeshAgent agent;
    private Health health;
    private MeleeAttack attack;
    private Unit self;

    private string targetRoomId;
    private Unit enemyTarget;
    private float nextHealTime;
    private float nextTick;

    private void Awake()
    {
        agent = GetComponent<NavMeshAgent>();
        health = GetComponent<Health>();
        attack = GetComponent<MeleeAttack>();
        self = GetComponent<Unit>();
        self.Faction = FactionType.Companion;
        agent.stoppingDistance = 1.2f;
    }

    // ---------------------------------------------------------------
    // Dýþarýdan (düðmeler, ileride ajan) çaðrýlan tek giriþ noktasý
    // ---------------------------------------------------------------
    public ActionResult Execute(string action, string arg)
    {
        string name = (action ?? "").Trim().ToLowerInvariant();
        string a = (arg ?? "").Trim().ToLowerInvariant();
        ActionResult result;

        if (health.IsDead)
        {
            result = new ActionResult(false, "npc is dead");
        }
        else
        {
            switch (name)
            {
                case "go_to":
                    result = StartRoomAction(NpcAction.GoTo, a);
                    break;
                case "attack_in_room":
                    result = StartRoomAction(NpcAction.AttackInRoom, a);
                    break;
                case "follow_player":
                    result = Begin(NpcAction.FollowPlayer, "following player");
                    break;
                case "heal_player":
                    result = StartHeal();
                    break;
                case "assist_player":
                    result = Begin(NpcAction.AssistPlayer, "assisting player in combat");
                    break;
                case "hold":
                    result = Hold();
                    break;
                default:
                    result = new ActionResult(false,
                        "unknown or forbidden action '" + name + "'. Allowed: " +
                        string.Join(", ", AllowedActions));
                    break;
            }
        }

        Report(name + "(" + a + ") -> " + result);
        return result;
    }

    // ---------------------------------------------------------------
    // Eylem baþlatma ve kural kontrolleri
    // ---------------------------------------------------------------
    private ActionResult StartRoomAction(NpcAction action, string roomId)
    {
        RoomZone room = RoomZone.Find(roomId);
        if (room == null)
        {
            return new ActionResult(false,
                "unknown room '" + roomId + "'. Valid rooms: " + RoomZone.ValidIdsString());
        }

        targetRoomId = roomId;
        enemyTarget = null;
        Current = action;
        nextTick = 0f;

        if (action == NpcAction.GoTo) MoveTo(room.FlatCenter);
        return new ActionResult(true, action + " " + roomId);
    }

    private ActionResult Begin(NpcAction action, string message)
    {
        enemyTarget = null;
        Current = action;
        nextTick = 0f;
        return new ActionResult(true, message);
    }

    private ActionResult Hold()
    {
        enemyTarget = null;
        Current = NpcAction.Hold;
        if (agent.hasPath) agent.ResetPath();
        return new ActionResult(true, "holding position");
    }

    private ActionResult StartHeal()
    {
        Unit player = GetPlayer();
        if (player == null) return new ActionResult(false, "player is dead or missing");
        if (player.Health.Current >= player.Health.Max) return new ActionResult(false, "player is already at full health");
        if (HealCooldownLeft > 0f) return new ActionResult(false, "heal on cooldown (" + HealCooldownLeft.ToString("0.0") + " s left)");

        return Begin(NpcAction.HealPlayer, "going to heal player");
    }

    // ---------------------------------------------------------------
    // Her karede çalýþan davranýþlar (Unity tarafýndaki "refleks" katmaný)
    // ---------------------------------------------------------------
    private void Update()
    {
        if (health.IsDead)
        {
            if (agent.enabled && agent.hasPath) agent.ResetPath();
            return;
        }

        bool tick = Time.time >= nextTick;
        if (tick) nextTick = Time.time + tickInterval;

        switch (Current)
        {
            case NpcAction.GoTo: UpdateGoTo(tick); break;
            case NpcAction.AttackInRoom: UpdateAttackInRoom(tick); break;
            case NpcAction.FollowPlayer: UpdateFollow(tick); break;
            case NpcAction.HealPlayer: UpdateHeal(tick); break;
            case NpcAction.AssistPlayer: UpdateAssist(tick); break;
        }
    }

    private void UpdateGoTo(bool tick)
    {
        RoomZone room = RoomZone.Find(targetRoomId);
        if (room == null) { Finish("room not found"); return; }

        if (tick) MoveTo(room.FlatCenter);

        float d = Unit.FlatDistance(transform.position, room.FlatCenter);
        if (!agent.pathPending && d <= arriveDistance + agent.stoppingDistance)
            Finish("arrived at " + targetRoomId);
    }

    private void UpdateAttackInRoom(bool tick)
    {
        if (tick) enemyTarget = FindEnemyInRoom(targetRoomId);

        if (enemyTarget != null && !enemyTarget.Health.IsDead)
        {
            ChaseAndAttack(enemyTarget, tick);
            return;
        }

        enemyTarget = null;
        RoomZone room = RoomZone.Find(targetRoomId);
        if (room == null) { Finish("room not found"); return; }

        if (RoomZone.GetRoomIdAt(transform.position) != targetRoomId)
        {
            if (tick) MoveTo(room.FlatCenter);
            return;
        }

        Finish("room " + targetRoomId + " is clear");
    }

    private void UpdateFollow(bool tick)
    {
        if (!tick) return;
        Unit player = GetPlayer();
        if (player == null) return;

        float d = Unit.FlatDistance(transform.position, player.transform.position);
        if (d > followDistance) MoveTo(player.transform.position);
        else if (agent.hasPath) agent.ResetPath();
    }

    private void UpdateHeal(bool tick)
    {
        Unit player = GetPlayer();
        if (player == null) { Finish("player unavailable"); return; }

        float d = Unit.FlatDistance(transform.position, player.transform.position);
        if (d <= healRange)
        {
            if (agent.hasPath) agent.ResetPath();

            if (HealCooldownLeft > 0f) { Finish("heal on cooldown"); return; }

            float before = player.Health.Current;
            player.Health.Heal(healAmount);
            nextHealTime = Time.time + healCooldown;
            Finish("healed player " + Mathf.RoundToInt(before) + " -> " + Mathf.RoundToInt(player.Health.Current));
            return;
        }

        if (tick) MoveTo(player.transform.position);
    }

    private void UpdateAssist(bool tick)
    {
        Unit player = GetPlayer();
        if (player == null) { Finish("player unavailable"); return; }

        if (tick) enemyTarget = FindEnemyNear(player.transform.position, assistRadius);

        if (enemyTarget != null && !enemyTarget.Health.IsDead)
        {
            ChaseAndAttack(enemyTarget, tick);
            return;
        }

        enemyTarget = null;
        Current = NpcAction.FollowPlayer;
        Report("no enemies near player -> switching to follow_player");
    }

    // ---------------------------------------------------------------
    // Yardýmcýlar
    // ---------------------------------------------------------------
    private void ChaseAndAttack(Unit enemy, bool tick)
    {
        if (attack.InRange(enemy.transform))
        {
            if (agent.hasPath) agent.ResetPath();
            Face(enemy.transform.position);
            attack.TryAttack(enemy.Health);
        }
        else if (tick)
        {
            MoveTo(enemy.transform.position);
        }
    }

    private void MoveTo(Vector3 pos)
    {
        if (NavMesh.SamplePosition(pos, out NavMeshHit hit, 2f, NavMesh.AllAreas))
            agent.SetDestination(hit.position);
    }

    private void Face(Vector3 pos)
    {
        Vector3 dir = pos - transform.position;
        dir.y = 0f;
        if (dir.sqrMagnitude > 0.001f)
            transform.rotation = Quaternion.LookRotation(dir);
    }

    private Unit GetPlayer()
    {
        return Unit.FindNearest(transform.position, FactionType.Player, 9999f);
    }

    private Unit FindEnemyInRoom(string roomId)
    {
        Unit best = null;
        float bestDist = float.MaxValue;

        for (int i = 0; i < Unit.All.Count; i++)
        {
            Unit u = Unit.All[i];
            if (u.Faction != FactionType.Enemy || u.Health.IsDead) continue;
            if (RoomZone.GetRoomIdAt(u.transform.position) != roomId) continue;

            float d = Unit.FlatDistance(transform.position, u.transform.position);
            if (d < bestDist)
            {
                bestDist = d;
                best = u;
            }
        }
        return best;
    }

    private Unit FindEnemyNear(Vector3 center, float radius)
    {
        Unit best = null;
        float bestDist = radius;

        for (int i = 0; i < Unit.All.Count; i++)
        {
            Unit u = Unit.All[i];
            if (u.Faction != FactionType.Enemy || u.Health.IsDead) continue;

            float d = Unit.FlatDistance(center, u.transform.position);
            if (d <= bestDist)
            {
                bestDist = d;
                best = u;
            }
        }
        return best;
    }

    // Deney düzeneði: eylem durumunu sýfýrlar ve yoldaþý verilen noktaya taþýr
    public void ResetForEpisode(Vector3 position, Quaternion rotation)
    {
        Current = NpcAction.Idle;
        enemyTarget = null;
        targetRoomId = null;
        nextHealTime = 0f;
        nextTick = 0f;

        if (agent.enabled && agent.isOnNavMesh)
        {
            agent.ResetPath();
            agent.Warp(position);
        }
        else
        {
            transform.position = position;
        }

        transform.rotation = rotation;
    }


    private void Finish(string message)
    {
        NpcAction ended = Current;
        string room = targetRoomId;

        Current = NpcAction.Idle;
        enemyTarget = null;
        if (agent.hasPath) agent.ResetPath();
        Report("finished: " + message);

        ActionFinished?.Invoke(ended, room, message);
    }

    private void Report(string message)
    {
        string line = "[" + Time.time.ToString("0.0") + "s] " + message;
        Debug.Log("[NPC] " + line);
        Logged?.Invoke(line);
    }
}