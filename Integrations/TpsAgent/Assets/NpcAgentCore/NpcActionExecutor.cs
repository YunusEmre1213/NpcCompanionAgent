using System;
using UnityEngine;
using UnityEngine.AI;

public enum NpcAction { Idle, GoTo, AttackEnemy, FollowPlayer, HealPlayer, AssistPlayer, Hold }

public class ActionResult
{
    public bool Ok;
    public string Message;
    public string Say;      // NPC'nin oyuncuya söyleyeceği kısa Türkçe not (isteğe bağlı)

    public ActionResult(bool ok, string message)
    {
        Ok = ok;
        Message = message;
    }

    public ActionResult(bool ok, string message, string say)
    {
        Ok = ok;
        Message = message;
        Say = say;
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
    [Header("Kurallar (ajan bunları değiştiremez)")]
    [SerializeField] private float healAmount = 25f;
    [SerializeField] private float healCooldown = 10f;
    [SerializeField] private float healRange = 2.2f;
    [SerializeField] private float followDistance = 2.5f;
    [SerializeField] private float assistRadius = 7f;
    [SerializeField] private float arriveDistance = 0.8f;
    [SerializeField] private float unitArriveDistance = 2.5f;
    [SerializeField] private float directionMoveDistance = 8f;
    [SerializeField] private float tickInterval = 0.25f;

    [Header("Zaman aşımı (takılma koruması)")]
    [SerializeField] private float maxGoToSeconds = 30f;
    [SerializeField] private float maxAttackSeconds = 60f;

    // Güvenlik: ajanın çağırabileceği eylemlerin tam listesi (spawn, ışınlama, oyuncuya zarar yok)
    public static readonly string[] AllowedActions =
    {
        "go_to", "attack_enemy", "follow_player", "heal_player", "assist_player", "hold"
    };

    public event Action<string> Logged;
    // Eylem bittiğinde (bitiş nedeniyle) yayılır: (biten eylem, hedef etiketi, sonuç metni)
    public event Action<NpcAction, string, string> ActionFinished;
    public NpcAction Current { get; private set; } = NpcAction.Idle;
    public string TargetLabel => targetLabel;
    public float HealCooldownLeft => Mathf.Max(0f, nextHealTime - Time.time);

    private NavMeshAgent agent;
    private Health health;
    private MeleeAttack attack;
    private Unit self;

    private string targetLabel;
    private Unit enemyTarget;
    private string lastTargetId;
    private bool attackAll;
    private string attackSide = "any";
    private Unit goToUnit;
    private bool goToHasPoint;
    private Vector3 goToPoint;
    private float actionStartTime;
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
    // Dışarıdan (düğmeler, ajan) çağrılan tek giriş noktası
    // ---------------------------------------------------------------
    public ActionResult Execute(string action, string arg)
    {
        string name = (action ?? "").Trim().ToLowerInvariant();
        string a = (arg ?? "").Trim().ToLowerInvariant().Replace(' ', '_');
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
                    result = StartGoTo(a);
                    break;
                case "attack_enemy":
                    result = StartAttack(a);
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
    // Eylem başlatma ve kural kontrolleri (hedefi model değil, kod doğrular)
    // ---------------------------------------------------------------
    // arg biçimi: "who/side" (örn. "nearest/left", "weakest/any") ya da tek sözcük ("boss", "left")
    private ActionResult StartAttack(string a)
    {
        if (a.Length == 0)
            return new ActionResult(false, "missing_target: give who and side", "Kimi hedef alacağımı anlayamadım.");

        if (a == "player" || a == "companion" || a == "npc" || a == "self" || a == "me")
            return new ActionResult(false, "forbidden_target: attack_enemy only accepts enemies", "Bunu yapamam.");

        string who;
        string side;
        Unit byId = null;

        if (!ParseSelector(a, out who, out side, out byId))
            return new ActionResult(false,
                "invalid_selector: '" + a + "'. who: " + string.Join(", ", SpatialResolver.WhoValues) +
                "; side: " + string.Join(", ", Compass.Sides), "Bunu anlayamadım.");

        Unit player = GetPlayer();
        Unit t;
        string say = null;

        if (byId != null)
        {
            t = byId;
        }
        else
        {
            ResolveResult res = SpatialResolver.Resolve(who, side, player, transform.position);
            if (!res.Ok) return new ActionResult(false, res.Error, res.Say);
            t = res.Target;
            say = res.Say;
        }

        BeginTimed(NpcAction.AttackEnemy, a, maxAttackSeconds);
        enemyTarget = t;
        lastTargetId = t.TargetId;
        attackAll = who == "all";
        attackSide = side;
        return new ActionResult(true, "attacking " + t.TargetId + (attackAll ? " (then the others)" : ""), say);
    }

    // Seçiciyi who/side olarak ayrıştırır. Tek sözcük who ya da yön olabilir; eski enemy_N kimlikleri de hâlâ çalışır.
    private bool ParseSelector(string a, out string who, out string side, out Unit byId)
    {
        who = "nearest";
        side = "any";
        byId = null;

        string w;
        string s;

        if (a.Contains("/"))
        {
            string[] p = a.Split('/');
            w = p[0];
            s = p.Length > 1 ? p[1] : "";
        }
        else if (SpatialResolver.NormalizeWho(a) != null && a.Length > 0)
        {
            w = a;
            s = "";
        }
        else if (Compass.NormalizeSide(a) != null)
        {
            w = "";
            s = a;
        }
        else
        {
            byId = FindEnemyById(a);
            return byId != null;
        }

        string nw = SpatialResolver.NormalizeWho(w);
        string ns = Compass.NormalizeSide(s);
        if (nw == null || ns == null) return false;

        who = nw;
        side = ns;
        return true;
    }

    // go_to hedefi: player, nearest_enemy, boss, looked_at ya da bir yön (çapraz dahil)
    private ActionResult StartGoTo(string a)
    {
        if (a.Length == 0)
            return new ActionResult(false, "missing_target: give a destination", "Nereye gideceğimi anlayamadım.");

        Unit player = GetPlayer();

        if (a == "player")
        {
            if (player == null) return new ActionResult(false, "player is dead or missing");
            BeginTimed(NpcAction.GoTo, a, maxGoToSeconds);
            goToUnit = player;
            return new ActionResult(true, "going to player");
        }

        string enemyWho = null;
        if (a == "nearest_enemy") enemyWho = "nearest";
        else if (a == "boss") enemyWho = "boss";
        else if (a == "looked_at") enemyWho = "looked_at";

        if (enemyWho != null)
        {
            ResolveResult res = SpatialResolver.Resolve(enemyWho, "any", player, transform.position);
            if (!res.Ok) return new ActionResult(false, res.Error, res.Say);

            BeginTimed(NpcAction.GoTo, a, maxGoToSeconds);
            goToUnit = res.Target;
            return new ActionResult(true, "going to " + res.Target.TargetId);
        }

        string side = Compass.NormalizeSide(a);
        if (side != null && side != "any" && side != "diagonal")
        {
            if (player == null) return new ActionResult(false, "player is dead or missing");

            Vector3 fwd = Compass.ReferenceForward(player.transform);
            Vector3 dir;
            Compass.TryVector(fwd, side, out dir);
            Vector3 p = player.transform.position + dir * directionMoveDistance;

            NavMeshHit hit;
            if (!NavMesh.SamplePosition(p, out hit, 4f, NavMesh.AllAreas))
                return new ActionResult(false, "cannot_reach: no walkable ground on the " + side + " side",
                    "Oraya yürüyemiyorum.");

            BeginTimed(NpcAction.GoTo, a, maxGoToSeconds);
            goToHasPoint = true;
            goToPoint = hit.position;
            MoveTo(goToPoint);
            return new ActionResult(true, "going " + side + " of the player");
        }

        Unit enemy = FindEnemyById(a);
        if (enemy == null)
            return new ActionResult(false,
                "invalid_destination: '" + a + "'. Allowed: player, nearest_enemy, boss, looked_at, left, right, front, back, front_left, front_right, back_left, back_right",
                "Nereye gideceğimi anlayamadım.");

        BeginTimed(NpcAction.GoTo, a, maxGoToSeconds);
        goToUnit = enemy;
        return new ActionResult(true, "going to " + enemy.TargetId);
    }

    private ActionResult Begin(NpcAction action, string message)
    {
        ClearTargets();
        Current = action;
        targetLabel = null;
        nextTick = 0f;
        return new ActionResult(true, message);
    }

    private void BeginTimed(NpcAction action, string label, float maxSeconds)
    {
        ClearTargets();
        Current = action;
        targetLabel = label;
        actionStartTime = Time.time;
        maxActionSeconds = maxSeconds;
        nextTick = 0f;
    }

    private float maxActionSeconds;

    private void ClearTargets()
    {
        enemyTarget = null;
        goToUnit = null;
        goToHasPoint = false;
        attackAll = false;
        attackSide = "any";
        lastTargetId = null;
    }

    private ActionResult Hold()
    {
        ClearTargets();
        targetLabel = null;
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
    // Her karede çalışan davranışlar (Unity tarafındaki "refleks" katmanı)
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
            case NpcAction.AttackEnemy: UpdateAttack(tick); break;
            case NpcAction.FollowPlayer: UpdateFollow(tick); break;
            case NpcAction.HealPlayer: UpdateHeal(tick); break;
            case NpcAction.AssistPlayer: UpdateAssist(tick); break;
        }
    }

    private void UpdateGoTo(bool tick)
    {
        if (Time.time - actionStartTime > maxActionSeconds) { Finish("timeout: could not arrive in time"); return; }

        if (goToHasPoint)
        {
            float dp = Unit.FlatDistance(transform.position, goToPoint);
            if (!agent.pathPending && dp <= arriveDistance + agent.stoppingDistance)
                Finish("arrived (" + targetLabel + ")");
            return;
        }

        if (goToUnit == null) { Finish("target lost: " + targetLabel); return; }
        if (goToUnit.Faction == FactionType.Enemy && goToUnit.Health.IsDead)
        {
            Finish("target lost: " + targetLabel + " is dead");
            return;
        }

        if (tick) MoveTo(goToUnit.transform.position);

        float d = Unit.FlatDistance(transform.position, goToUnit.transform.position);
        if (!agent.pathPending && d <= unitArriveDistance)
            Finish("arrived near " + targetLabel);
    }

    private void UpdateAttack(bool tick)
    {
        if (Time.time - actionStartTime > maxActionSeconds) { Finish("timeout: could not finish the fight in time"); return; }

        if (enemyTarget != null && !enemyTarget.Health.IsDead)
        {
            ChaseAndAttack(enemyTarget, tick);
            return;
        }

        // Hedef öldü (ya da yok oldu)
        string done = lastTargetId ?? targetLabel;
        enemyTarget = null;

        if (attackAll)
        {
            ResolveResult res = SpatialResolver.Resolve("nearest", attackSide, GetPlayer(), transform.position);
            Unit next = res.Ok ? res.Target : null;
            if (next == null) { Finish("all targeted enemies defeated"); return; }

            enemyTarget = next;
            lastTargetId = next.TargetId;
            Report(done + " defeated, next target: " + next.TargetId);
            return;
        }

        Finish("enemy " + done + " defeated");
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
    // Yardımcılar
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

    private static Unit FindEnemyById(string id)
    {
        for (int i = 0; i < Unit.All.Count; i++)
        {
            Unit u = Unit.All[i];
            if (u == null || u.Faction != FactionType.Enemy || u.Health.IsDead) continue;
            if (u.TargetId == id) return u;
        }
        return null;
    }

    private static string EnemyIdList()
    {
        string s = "";
        for (int i = 0; i < Unit.All.Count; i++)
        {
            Unit u = Unit.All[i];
            if (u == null || u.Faction != FactionType.Enemy || u.Health.IsDead) continue;
            s += (s.Length > 0 ? ", " : "") + u.TargetId;
        }
        return s.Length > 0 ? s : "none";
    }

    private Unit FindEnemyNear(Vector3 center, float radius)
    {
        Unit best = null;
        float bestDist = radius;

        for (int i = 0; i < Unit.All.Count; i++)
        {
            Unit u = Unit.All[i];
            if (u == null || u.Faction != FactionType.Enemy || u.Health.IsDead) continue;

            float d = Unit.FlatDistance(center, u.transform.position);
            if (d <= bestDist)
            {
                bestDist = d;
                best = u;
            }
        }
        return best;
    }

    // Deney düzeneği: eylem durumunu sıfırlar ve yoldaşı verilen noktaya taşır
    public void ResetForEpisode(Vector3 position, Quaternion rotation)
    {
        Current = NpcAction.Idle;
        ClearTargets();
        targetLabel = null;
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
        string label = targetLabel;

        Current = NpcAction.Idle;
        ClearTargets();
        targetLabel = null;
        if (agent.hasPath) agent.ResetPath();
        Report("finished: " + message);

        ActionFinished?.Invoke(ended, label, message);
    }

    private void Report(string message)
    {
        string line = "[" + Time.time.ToString("0.0") + "s] " + message;
        Debug.Log("[NPC] " + line);
        Logged?.Invoke(line);
    }
}
