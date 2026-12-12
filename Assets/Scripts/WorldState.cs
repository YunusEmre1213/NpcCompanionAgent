using System;
using System.Collections.Generic;
using UnityEngine;

[Serializable]
public class UnitStateDto
{
    public int id;
    public string type;
    public float hp;
    public float max_hp;
    public string room;
    public float x;
    public float z;
}

[Serializable]
public class EnemyStateDto : UnitStateDto
{
    public float dist_to_player;
    public float dist_to_npc;
    public string targeting;
}

[Serializable]
public class NpcStateDto : UnitStateDto
{
    public string action;
    public string action_room;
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
    public string[] rooms;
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
        s.rooms = RoomZone.AllIds();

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
        if (playerUnit != null) Fill(s.player, playerUnit, "player");

        NpcStateDto n = new NpcStateDto();
        Fill(n, npcUnit, "companion");
        n.action = npcExec.Current.ToString();
        n.action_room = npcExec.TargetRoom ?? "";
        n.heal_ready = npcExec.HealCooldownLeft <= 0f;
        n.heal_cooldown_left = R(npcExec.HealCooldownLeft);
        s.npc = n;

        s.seconds_since_player_hit = playerUnit != null
            ? R(Mathf.Min(999f, Time.time - playerUnit.Health.LastDamagedTime))
            : 999f;

        for (int i = 0; i < Unit.All.Count; i++)
        {
            Unit u = Unit.All[i];
            if (u.Faction != FactionType.Enemy || u.Health.IsDead) continue;

            EnemyStateDto e = new EnemyStateDto();
            Fill(e, u, "grunt");

            e.dist_to_npc = R(Unit.FlatDistance(u.transform.position, npcUnit.transform.position));
            e.dist_to_player = playerUnit != null
                ? R(Unit.FlatDistance(u.transform.position, playerUnit.transform.position))
                : -1f;

            EnemyAI ai = u.GetComponent<EnemyAI>();
            Unit t = ai != null ? ai.CurrentTarget : null;
            if (t == null || t.Health.IsDead) e.targeting = "none";
            else e.targeting = t.Faction == FactionType.Player ? "player" : "npc";

            if (e.targeting == "player") s.enemies_targeting_player++;
            if (e.dist_to_player >= 0f && e.dist_to_player <= NearPlayerRadius) s.enemies_near_player++;

            s.enemies.Add(e);
        }

        return s;
    }

    private static void Fill(UnitStateDto d, Unit u, string type)
    {
        d.id = u.GetInstanceID();
        d.type = type;
        d.hp = R(u.Health.Current);
        d.max_hp = R(u.Health.Max);
        d.room = RoomZone.GetRoomIdAt(u.transform.position);
        d.x = R(u.transform.position.x);
        d.z = R(u.transform.position.z);
    }

    private static float R(float v)
    {
        return Mathf.Round(v * 10f) / 10f;
    }
}