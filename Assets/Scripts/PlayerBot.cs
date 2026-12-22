using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;

[RequireComponent(typeof(CharacterController))]
[RequireComponent(typeof(Health))]
[RequireComponent(typeof(MeleeAttack))]
public class PlayerBot : MonoBehaviour
{
    [Header("Durum")]
    [SerializeField] private bool startActive = false;
    [Tooltip("Editörde F3 ile botu aç/kapat (yalnýzca denemek için).")]
    [SerializeField] private bool allowHotkey = true;

    [Header("Hareket")]
    [SerializeField] private float moveSpeed = 6f;
    [SerializeField] private float engageRange = 9f;
    [SerializeField] private float arriveDistance = 1.5f;
    [SerializeField] private float dwellSeconds = 3f;
    [SerializeField] private float repathInterval = 0.5f;

    [Header("Deneme rotasý (EpisodeManager bunu çalýþma anýnda deðiþtirir)")]
    [SerializeField] private string[] testRoute = { "left_room", "center_room", "right_room" };
    [SerializeField] private bool loopRoute = true;

    private CharacterController controller;
    private Health health;
    private MeleeAttack attack;
    private PlayerController humanMove;
    private PlayerAttackInput humanAttack;

    private bool active;

    private readonly List<string> route = new List<string>();
    private int routeIndex;
    private bool routeLoop;
    private bool routeFinished;
    private float dwellUntil = -1f;

    private NavMeshPath navPath;
    private Vector3[] corners;
    private int cornerIndex;
    private Vector3 pathDest;
    private float lastRepath = -999f;

    // takýlma tespiti
    private Vector3 stuckPos;
    private float stuckCheckAt;
    private int stuckCount;
    private bool intendedMove;

    public bool Active
    {
        get => active;
        set => SetActive(value);
    }

    public bool RouteFinished => routeFinished;
    public int RouteIndex => routeIndex;

    private void Awake()
    {
        navPath = new NavMeshPath();
        controller = GetComponent<CharacterController>();
        health = GetComponent<Health>();
        attack = GetComponent<MeleeAttack>();
        humanMove = GetComponent<PlayerController>();
        humanAttack = GetComponent<PlayerAttackInput>();
    }

    private void Start()
    {
        SetRoute(testRoute, loopRoute);
        if (startActive) SetActive(true);
    }

    private void OnDisable()
    {
        // bileþen kapanýrsa insan kontrolünü geri ver
        if (active) SetActive(false);
    }

    // ---------------------------------------------------------------
    // Dýþarýdan çaðrýlanlar
    // ---------------------------------------------------------------
    public void SetActive(bool value)
    {
        if (active == value) return;
        active = value;

        if (humanMove != null) humanMove.enabled = !value;
        if (humanAttack != null) humanAttack.enabled = !value;

        corners = null;
        stuckCount = 0;
        stuckCheckAt = Time.time + 1f;
        stuckPos = transform.position;
        Debug.Log("[BOT] " + (value ? "aktif" : "pasif"));
    }

    public void SetRoute(IList<string> roomIds, bool loop)
    {
        route.Clear();
        if (roomIds != null)
            for (int i = 0; i < roomIds.Count; i++) route.Add(roomIds[i]);

        routeIndex = 0;
        routeLoop = loop;
        routeFinished = route.Count == 0;
        dwellUntil = -1f;
        corners = null;
    }

    // ---------------------------------------------------------------
    private void Update()
    {
        Keyboard kb = Keyboard.current;
        if (allowHotkey && kb != null && kb.f3Key.wasPressedThisFrame && !AgentChatPanel.IsTyping)
            SetActive(!active);

        if (!active || health.IsDead) return;

        intendedMove = false;

        Unit enemy = Unit.FindNearest(transform.position, FactionType.Enemy, engageRange);
        if (enemy != null) Engage(enemy);
        else Patrol();

        CheckStuck();
    }

    private void Engage(Unit enemy)
    {
        if (attack.InRange(enemy.transform))
        {
            FaceFlat(enemy.transform.position);
            attack.TryAttack(enemy.Health);
            return;
        }

        MoveToward(enemy.transform.position);
    }

    private void Patrol()
    {
        if (routeFinished || route.Count == 0) return;

        RoomZone room = RoomZone.Find(route[routeIndex]);
        if (room == null)
        {
            AdvanceRoute();
            return;
        }

        Vector3 center = room.FlatCenter;

        if (Unit.FlatDistance(transform.position, center) <= arriveDistance)
        {
            // odaya varýldý: kýsa bekle (düþmanlar yaklaþabilsin), sonra sýradakine geç
            if (dwellUntil < 0f) dwellUntil = Time.time + dwellSeconds;
            if (Time.time >= dwellUntil) AdvanceRoute();
            return;
        }

        dwellUntil = -1f;
        MoveToward(center);
    }

    private void AdvanceRoute()
    {
        dwellUntil = -1f;
        corners = null;
        routeIndex++;

        if (routeIndex >= route.Count)
        {
            if (routeLoop) routeIndex = 0;
            else routeFinished = true;
        }
    }

    // ---------------------------------------------------------------
    // Hareket (NavMesh yolu üzerinden, CharacterController ile)
    // ---------------------------------------------------------------
    private void MoveToward(Vector3 dest)
    {
        intendedMove = true;

        bool need = corners == null
                    || Unit.FlatDistance(pathDest, dest) > 0.6f
                    || Time.time - lastRepath > repathInterval;

        if (need && !Repath(dest))
        {
            // yol bulunamazsa düz yürümeyi dene
            StepToward(dest);
            return;
        }

        if (!FollowPath()) StepToward(dest);
    }

    private bool Repath(Vector3 dest)
    {
        lastRepath = Time.time;
        pathDest = dest;

        NavMeshHit a, b;
        if (!NavMesh.SamplePosition(transform.position, out a, 3f, NavMesh.AllAreas)) return false;
        if (!NavMesh.SamplePosition(dest, out b, 3f, NavMesh.AllAreas)) return false;
        if (!NavMesh.CalculatePath(a.position, b.position, NavMesh.AllAreas, navPath)) return false;
        if (navPath.status == NavMeshPathStatus.PathInvalid) return false;

        corners = navPath.corners;
        cornerIndex = corners.Length > 1 ? 1 : 0;
        return corners.Length > 0;
    }

    // true: bir adým atýldý, false: yol bitti
    private bool FollowPath()
    {
        if (corners == null) return false;

        while (cornerIndex < corners.Length &&
               Unit.FlatDistance(transform.position, corners[cornerIndex]) < 0.35f)
            cornerIndex++;

        if (cornerIndex >= corners.Length) return false;

        StepToward(corners[cornerIndex]);
        return true;
    }

    private void StepToward(Vector3 target)
    {
        Vector3 dir = target - transform.position;
        dir.y = 0f;
        if (dir.sqrMagnitude < 0.0001f) return;
        dir.Normalize();

        controller.Move(dir * moveSpeed * Time.deltaTime);
        transform.rotation = Quaternion.LookRotation(dir);
    }

    private void FaceFlat(Vector3 target)
    {
        Vector3 dir = target - transform.position;
        dir.y = 0f;
        if (dir.sqrMagnitude > 0.001f) transform.rotation = Quaternion.LookRotation(dir);
    }

    // Hareket etmek istiyor ama 1 sn'de neredeyse yer deðiþtirmediyse: takýldý
    private void CheckStuck()
    {
        if (Time.time < stuckCheckAt) return;
        stuckCheckAt = Time.time + 1f;

        float moved = Unit.FlatDistance(transform.position, stuckPos);
        stuckPos = transform.position;

        if (intendedMove && moved < 0.3f) stuckCount++;
        else stuckCount = 0;

        if (stuckCount >= 4)
        {
            Debug.LogWarning("[BOT] takýldý, rota noktasý atlanýyor");
            stuckCount = 0;
            corners = null;
            if (!routeFinished && route.Count > 0) AdvanceRoute();
        }
    }
}