using System;
using System.Collections.Generic;
using UnityEngine;

[Serializable]
public class UnitStateDto
{
    public string id;
    public string type;
    public float hp;
    public float max_hp;
    public float x;
    public float z;
}

[Serializable]
public class EnemyStateDto : UnitStateDto
{
    public string direction;       // oyuncunun ekranına göre, 8 yön: front, front_right, right, back_right, back, back_left, left, front_left
    public float dist_to_player;
    public float dist_to_npc;
    public string targeting;       // player, npc ya da none
    public string threat;          // kodun hesapladığı özet: low, medium, high
    public bool on_screen;         // oyuncunun kamerasında görünüyor mu
    public bool looked_at;         // kameranın tam ortasındaki (oyuncunun baktığı) düşman mı
}

[Serializable]
public class NpcStateDto : UnitStateDto
{
    public string action;
    public string action_target;
    public string action_source;
    public bool heal_ready;
    public float heal_cooldown_left;
}

[Serializable]
public class WorldState
{
    public float time;
    public UnitStateDto player;
    public NpcStateDto npc;
    public List<EnemyStateDto> enemies = new List<EnemyStateDto>();
    public int enemies_targeting_player;
    public int enemies_near_player;
    public float seconds_since_player_hit;
}

// Yön hesabı: "sol / sağ / ön / arka" ve çaprazlar oyuncunun gördüğü ekrana (kameraya) göre belirlenir.
// Sabit oda ya da bölge tanımı gerekmez; her haritada çalışır.
public static class Compass
{
    public static readonly string[] Sides =
    {
        "any", "left", "right", "front", "back",
        "front_left", "front_right", "back_left", "back_right", "diagonal"
    };

    public static Vector3 ReferenceForward(Transform player)
    {
        Vector3 f = Vector3.forward;
        Camera cam = Camera.main;
        if (cam != null) f = cam.transform.forward;
        f.y = 0f;

        if (f.sqrMagnitude < 0.0001f && player != null)
        {
            f = player.forward;
            f.y = 0f;
        }

        if (f.sqrMagnitude < 0.0001f) return Vector3.forward;
        return f.normalized;
    }

    // Açıların ölçüleceği nokta: oyuncunun baktığı kameranın kendisi.
    // Böylece ekranın solunda görünen düşman, uzakta olsa bile "solda" sayılır.
    public static Vector3 Origin(Unit player, Vector3 fallback)
    {
        Camera cam = Camera.main;
        if (cam != null) return cam.transform.position;
        return player != null ? player.transform.position : fallback;
    }

    // from noktasından to noktasına bakışın, ekranın ileri yönüne göre işaretli açısı (sağ = pozitif)
    public static float SignedAngle(Vector3 forward, Vector3 from, Vector3 to)
    {
        Vector3 d = to - from;
        d.y = 0f;
        if (d.sqrMagnitude < 0.01f) return 0f;
        return Vector3.SignedAngle(forward, d, Vector3.up);
    }

    // Açıyı 8 yönden birine çevirir (durum bilgisinde gösterilen etiket)
    public static string LabelOf(float a)
    {
        float abs = Mathf.Abs(a);
        if (abs <= 12f) return "front";
        if (abs >= 165f) return "back";

        bool right = a > 0f;
        if (abs < 60f) return right ? "front_right" : "front_left";
        if (abs <= 120f) return right ? "right" : "left";
        return right ? "back_right" : "back_left";
    }

    // Filtre aralıkları geniş ve birbirine taşar. Ekranın merkezinin biraz soluna düşen
    // düşman "solda", biraz sağına düşen "sağda" sayılır; kamera görüş alanı dar olduğu için
    // ekrandaki her şey ön yönün birkaç on derecesi içinde kalır.
    public static bool MatchesSide(float a, string side)
    {
        float abs = Mathf.Abs(a);
        switch (side)
        {
            case "any": return true;
            case "front": return abs <= 20f;
            case "back": return abs >= 120f;
            case "right": return a >= 12f && a <= 135f;
            case "left": return a <= -12f && a >= -135f;
            case "front_right": return a >= 12f && a <= 75f;
            case "front_left": return a <= -12f && a >= -75f;
            case "back_right": return a >= 105f && a <= 170f;
            case "back_left": return a <= -105f && a >= -170f;
            case "diagonal":
                return (abs >= 12f && abs <= 75f) || (abs >= 105f && abs <= 170f);
        }
        return false;
    }

    // Model bazen eş anlamlı yazabilir; geçerli yön değilse null döner. Boş metin "any" demektir.
    public static string NormalizeSide(string s)
    {
        string t = (s ?? "").Trim().ToLowerInvariant().Replace('-', '_').Replace(' ', '_');
        switch (t)
        {
            case "":
            case "any":
            case "none":
            case "anywhere": return "any";
            case "left": return "left";
            case "right": return "right";
            case "front":
            case "forward":
            case "ahead": return "front";
            case "back":
            case "behind":
            case "rear": return "back";
            case "front_left":
            case "left_front":
            case "forward_left": return "front_left";
            case "front_right":
            case "right_front":
            case "forward_right": return "front_right";
            case "back_left":
            case "left_back":
            case "rear_left": return "back_left";
            case "back_right":
            case "right_back":
            case "rear_right": return "back_right";
            case "diagonal":
            case "diagonally": return "diagonal";
            default: return null;
        }
    }

    // Tek bir yönün dünya uzayındaki birim vektörü (çapraz dahil). "any" ve "diagonal" için geçerli değil.
    public static bool TryVector(Vector3 forward, string side, out Vector3 v)
    {
        float yaw;
        switch (side)
        {
            case "front": yaw = 0f; break;
            case "front_right": yaw = 45f; break;
            case "right": yaw = 90f; break;
            case "back_right": yaw = 135f; break;
            case "back": yaw = 180f; break;
            case "back_left": yaw = -135f; break;
            case "left": yaw = -90f; break;
            case "front_left": yaw = -45f; break;
            default: v = forward; return false;
        }

        v = Quaternion.Euler(0f, yaw, 0f) * forward;
        return true;
    }

    // Oyuncuya söylenecek Türkçe yer ifadesi
    public static string SideTr(string side)
    {
        switch (side)
        {
            case "left": return "solda";
            case "right": return "sağda";
            case "front": return "önde";
            case "back": return "arkada";
            case "front_left": return "sol önde";
            case "front_right": return "sağ önde";
            case "back_left": return "sol arkada";
            case "back_right": return "sağ arkada";
            case "diagonal": return "çaprazda";
            default: return "";
        }
    }
}

public static class WorldStateBuilder
{
    private const float NearPlayerRadius = 7f;

    public static string ToJson(NpcActionExecutor npc, bool pretty = false)
    {
        return JsonUtility.ToJson(Build(npc), pretty);
    }

    public static WorldState Build(NpcActionExecutor npcExec)
    {
        WorldState s = new WorldState();
        s.time = R(Time.time);

        Unit playerUnit = null;
        for (int i = 0; i < Unit.All.Count; i++)
        {
            if (Unit.All[i].Faction == FactionType.Player)
            {
                playerUnit = Unit.All[i];
                break;
            }
        }

        Unit npcUnit = npcExec.GetComponent<Unit>();

        s.player = new UnitStateDto();
        if (playerUnit != null) Fill(s.player, playerUnit, "player", "player");

        NpcStateDto n = new NpcStateDto();
        Fill(n, npcUnit, "companion", "companion");
        n.action = npcExec.Current.ToString();
        n.action_target = npcExec.TargetLabel ?? "";
        n.heal_ready = npcExec.HealCooldownLeft <= 0f;
        n.heal_cooldown_left = R(npcExec.HealCooldownLeft);
        s.npc = n;

        s.seconds_since_player_hit = playerUnit != null
            ? R(Mathf.Min(999f, Time.time - playerUnit.Health.LastDamagedTime))
            : 999f;

        Vector3 fwd = Compass.ReferenceForward(playerUnit != null ? playerUnit.transform : null);
        Vector3 origin = Compass.Origin(playerUnit, npcUnit.transform.position);
        Unit gaze = SpatialResolver.LookedAtEnemy();
        Camera cam = Camera.main;

        for (int i = 0; i < Unit.All.Count; i++)
        {
            Unit u = Unit.All[i];
            if (u.Faction != FactionType.Enemy || u.Health.IsDead) continue;

            EnemyStateDto e = new EnemyStateDto();
            Fill(e, u, u.TargetId, u.Kind);

            e.dist_to_npc = R(Unit.FlatDistance(u.transform.position, npcUnit.transform.position));
            e.dist_to_player = playerUnit != null
                ? R(Unit.FlatDistance(u.transform.position, playerUnit.transform.position))
                : -1f;
            e.direction = playerUnit != null
                ? Compass.LabelOf(Compass.SignedAngle(fwd, origin, u.transform.position))
                : "front";

            EnemyAI ai = u.GetComponent<EnemyAI>();
            Unit t = ai != null ? ai.CurrentTarget : null;
            if (t == null || t.Health.IsDead) e.targeting = "none";
            else e.targeting = t.Faction == FactionType.Player ? "player" : "npc";

            e.on_screen = IsOnScreen(cam, u.transform.position + Vector3.up);
            e.looked_at = gaze != null && gaze == u;
            e.threat = ThreatOf(e, u.Kind);

            if (e.targeting == "player") s.enemies_targeting_player++;
            if (e.dist_to_player >= 0f && e.dist_to_player <= NearPlayerRadius) s.enemies_near_player++;

            s.enemies.Add(e);
        }

        return s;
    }

    // Kodun hesapladığı özet tehdit düzeyi: küçük modelin sayıları kendisi yorumlamasına gerek kalmaz
    private static string ThreatOf(EnemyStateDto e, string kind)
    {
        bool onPlayer = e.targeting == "player";
        if (onPlayer && (e.dist_to_player <= 6f || kind == "boss")) return "high";
        if (onPlayer || (e.dist_to_player >= 0f && e.dist_to_player <= 8f)) return "medium";
        return "low";
    }

    private static bool IsOnScreen(Camera cam, Vector3 world)
    {
        if (cam == null) return false;
        Vector3 v = cam.WorldToViewportPoint(world);
        return v.z > 0f && v.x >= 0f && v.x <= 1f && v.y >= 0f && v.y <= 1f;
    }

    private static void Fill(UnitStateDto d, Unit u, string id, string type)
    {
        d.id = id;
        d.type = type;
        d.hp = R(u.Health.Current);
        d.max_hp = R(u.Health.Max);
        d.x = R(u.transform.position.x);
        d.z = R(u.transform.position.z);
    }

    private static float R(float v)
    {
        return Mathf.Round(v * 10f) / 10f;
    }
}
